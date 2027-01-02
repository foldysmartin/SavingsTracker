module SavingsTracker.Web.Program

open System
open System.IO
open System.Threading.Tasks
open Microsoft.AspNetCore.Builder
open Microsoft.AspNetCore.Hosting
open Microsoft.AspNetCore.RateLimiting
open Microsoft.Extensions.DependencyInjection
open Microsoft.Extensions.Hosting
open Microsoft.Extensions.Logging
open Giraffe
open Giraffe.ViewEngine
open SavingsTracker.Savings
open SavingsTracker.Accounts
open SavingsTracker.Overview
open SavingsTracker.Securities
open SavingsTracker.Rates
open SavingsTracker.SqliteBus
open SavingsTracker.Persistence
open SavingsTracker.Shared
open SavingsTracker.Users
open SavingsTracker.EmergencyCash
open SavingsTracker.TargetAllocation
open SavingsTracker.Web.RequestContext

/// A plain 404 that writes no body. Giraffe's RequestErrors.NOT_FOUND negotiates a response,
/// which needs AddGiraffe and so fails in a host that only registers the services this app uses.
let private notFound: HttpHandler =
    fun (_: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        ctx.Response.StatusCode <- 404
        System.Threading.Tasks.Task.FromResult(Some ctx)

/// Whether the account has ever been created, which every write path requires.
let private accountExists (database: AppDatabase) (accountId: AccountId) =
    Overview.read (Connection.readDatabase database.Connection) accountId |> Option.isSome

/// Renders an account's overview, with an optional banner above it. A failed POST passes what it
/// posted, so the form keeps the input and the fields that kind uses stay visible.
let private renderPage (ctx: Microsoft.AspNetCore.Http.HttpContext) (target: AccountId) (banner: XmlNode option) (fieldErrors: (string * string) list) (posted: Api.TransactionForm option) =
    let database = ctx.GetService<AppDatabase>()
    let overview =
        Overview.read (Connection.readDatabase database.Connection) target
        |> Option.defaultWith (fun () -> invalidOp "An account page is rendered only for a created account.")

    let entryForm = Api.ManualEntry.form target (csrfToken ctx) fieldErrors posted
    Views.Account.accountPage (csrfToken ctx) overview banner entryForm

/// Waits until the overview has the version a save gave the account, and logs when it does not in time.
let private followSave (ctx: Microsoft.AspNetCore.Http.HttpContext) (accountId: AccountId) (savedVersion: int) : Task<Followed> =
    let query = Connection.readDatabase (ctx.GetService<AppDatabase>()).Connection

    let overviewVersion () =
        Overview.read query accountId
        |> Option.map (function
            | Account.Current current -> current.Version
            | Account.Savings savings -> savings.Version)

    task {
        let! followed = OverviewWait.untilVersion overviewVersion savedVersion

        match followed with
        | Reached -> ()
        | Behind version ->
            (loggerOf ctx)
                .LogError(
                    "The overview of {User} – {Account} did not reach version {SavedVersion} in time; its version is {OverviewVersion}.",
                    NormalizedName.value accountId.User,
                    NormalizedName.value accountId.Account,
                    savedVersion,
                    version |> Option.map string |> Option.defaultValue "none"
                )

        return followed
    }

/// Renders an account's page after a save, with the banner once the overview has followed the save, or
/// else with the notice that it has not.
let private renderSaved (ctx: Microsoft.AspNetCore.Http.HttpContext) (accountId: AccountId) (savedVersion: int) (banner: XmlNode) : Task<XmlNode> =
    task {
        let! followed = followSave ctx accountId savedVersion

        let shown =
            match followed with
            | Reached -> banner
            | Behind _ -> Views.Banner.stillUpdating

        return renderPage ctx accountId (Some shown) [] None
    }

/// The version a savings account has after a save.
let private storedVersion (database: AppDatabase) (accountId: AccountId) : int =
    Transactions.read (Connection.readDatabase database.Connection) accountId |> fst

/// Imports the uploaded export for one account and renders its page with the outcome.
let importHandler: string * string -> HttpHandler =
    fun (rawUser, rawAccount) ->
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        task {
            match AccountAddress.parse rawUser rawAccount with
            | Error _ -> return! notFound next ctx
            | Ok target ->
                let database = ctx.GetService<AppDatabase>()

                if not (accountExists database target) then
                    return! notFound next ctx
                else

                let! form = ctx.Request.ReadFormAsync()

                let failure, outcome =
                    match Api.Import.readFile form with
                    | Error errors -> Some InvalidInput, Error errors
                    | Ok text ->
                        let sources = ctx.GetService<SecuritySources>()

                        let parsed =
                            try
                                SavingsTracker.Avanza.Import.Import.parse sources database.Bus database.Connection target text
                            with error ->
                                (loggerOf ctx)
                                    .LogError(
                                        error,
                                        "Importing into {User} – {Account} failed.",
                                        NormalizedName.value target.User,
                                        NormalizedName.value target.Account
                                    )

                                Error [ SavingsTracker.Avanza.Import.ImportError.Storage "The import could not be saved." ]

                        match parsed with
                        | Ok inserted -> None, Ok inserted
                        | Error errors -> Some(Api.Import.failureOf errors), Error errors

                failure |> Option.iter (fun failure -> ctx.Response.StatusCode <- FailureClass.status failure)
                let banner = Views.Banner.importOutcome true outcome

                match outcome with
                | Ok inserted when inserted > 0 ->
                    let! page = renderSaved ctx target (storedVersion database target) banner
                    return! htmlView page next ctx
                // Nothing was written, so there is no message the overview could still be waiting for.
                | _ -> return! htmlView (renderPage ctx target (Some banner) [] None) next ctx
        }

/// Shows one account's overview. A blank user or account name is a missing page.
let accountPageHandler: string * string -> HttpHandler =
    fun (rawUser, rawAccount) ->
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        match AccountAddress.parse rawUser rawAccount with
        | Error _ -> notFound next ctx
        | Ok opened ->
            let database = ctx.GetService<AppDatabase>()

            if accountExists database opened then
                htmlView (renderPage ctx opened None [] None) next ctx
            else
                notFound next ctx

/// The user that a route names together with their accounts. None for a blank user or one without
/// accounts, who has no page.
let private userWithAccounts (ctx: Microsoft.AspNetCore.Http.HttpContext) (rawUser: string) : (NormalizedName * Account list) option =
    let query = Connection.readDatabase (ctx.GetService<AppDatabase>()).Connection

    match NormalizedName.parse rawUser with
    | Error _ -> None
    | Ok user ->
        match Overview.list query user with
        | [] -> None
        | accounts -> Some(user, accounts)

/// Renders a user's page with their allocation without the emergency cash, its distance from the target,
/// and an optional banner. The form shows the stored amount, or the text a refused form posted.
let private renderUserPage
    (ctx: Microsoft.AspNetCore.Http.HttpContext)
    (user: NormalizedName, accounts: Account list)
    (banner: XmlNode option)
    (postedAmount: string option)
    : XmlNode =
    let query = Connection.readDatabase (ctx.GetService<AppDatabase>()).Connection
    let allocation = Allocations.read query user |> EmergencyCash.adjust query user
    let target = TargetAllocation.read query

    let compared: Views.UserAccounts.ComparedAllocation =
        {
            Allocation = allocation
            Target = target
            Distance = TargetAllocation.distance target allocation
        }

    let amountText =
        postedAmount
        |> Option.defaultWith (fun () -> EmergencyCash.read query user |> Views.UserAccounts.amountFieldText)

    Views.UserAccounts.userPage (csrfToken ctx) user banner amountText compared accounts

/// Shows one user's emergency cash, allocation and accounts. A blank user, or one without accounts, is a
/// missing page.
let userPageHandler (rawUser: string) : HttpHandler =
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        match userWithAccounts ctx rawUser with
        | None -> notFound next ctx
        | Some shown -> htmlView (renderUserPage ctx shown None None) next ctx

/// The route that sets one user's emergency cash.
let private emergencyCashRoute: PrintfFormat<string -> HttpHandler, unit, string, HttpHandler, string> = "/accounts/%s/emergency-cash"

/// The posted emergency cash, or the reason it cannot be read.
let private parseEmergencyCash (posted: string) : Result<Money, string> =
    if String.IsNullOrWhiteSpace posted then
        Error "Enter an amount."
    else
        Money.parse SEK posted |> Result.mapError (sprintf "The amount is not valid: %s")

/// Sets one user's emergency cash in one unit of work and re-renders their page with the outcome. A
/// failed save keeps the posted text in the form.
let emergencyCashHandler (rawUser: string) : HttpHandler =
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        task {
            match userWithAccounts ctx rawUser with
            | None -> return! notFound next ctx
            | Some((user, _) as shown) ->
                let! form = ctx.Request.ReadFormAsync()

                let posted =
                    match form.TryGetValue "amount" with
                    | true, values when values.Count > 0 -> string values.[0]
                    | _ -> ""

                let failed (failure: FailureClass) (message: string) =
                    ctx.Response.StatusCode <- FailureClass.status failure
                    htmlView (renderUserPage ctx shown (Some(Views.Banner.failure message)) (Some posted)) next ctx

                match parseEmergencyCash posted with
                | Error reason -> return! failed InvalidInput reason
                | Ok amount ->
                    let database = ctx.GetService<AppDatabase>()

                    let outcome =
                        UnitOfWorkGuard.run
                            (loggerOf ctx)
                            (sprintf "Setting the emergency cash of %s" (NormalizedName.value user))
                            database.Connection
                            (fun work -> EmergencyCash.save work.Database user amount)

                    match outcome with
                    | Committed() ->
                        let banner = Views.Banner.success "Emergency cash updated."
                        return! htmlView (renderUserPage ctx shown (Some banner) None) next ctx
                    | Refused(NegativeAmount _) -> return! failed InvalidInput "Emergency cash cannot be less than zero."
                    | Refused(EmergencyCashError.UnsupportedCurrency _)
                    | Threw -> return! failed Failed "The emergency cash could not be saved."
        }

/// Renders the home page, with an optional banner and the reason a form on it was refused, if any.
let private renderHome (ctx: Microsoft.AspNetCore.Http.HttpContext) (banner: XmlNode option) (error: string option) : XmlNode =
    let database = ctx.GetService<AppDatabase>()
    let query = Connection.readDatabase database.Connection
    Views.Home.homePage (csrfToken ctx) (Users.list query) banner error

/// The version every account has when it is created.
let private createdVersion = 1

/// The kind a creation form posts, chosen by the route it submits to.
type private AccountKind =
    | SavingsAccount
    | CurrentAccountKind

/// Creates an account from the posted user, name and currency, then renders its page or the home page.
let private createAccountHandler (kind: AccountKind) : HttpHandler =
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        task {
            let database = ctx.GetService<AppDatabase>()
            let! form = ctx.Request.ReadFormAsync()

            let text (name: string) =
                match form.TryGetValue name with
                | true, values when values.Count > 0 -> string values.[0]
                | _ -> ""

            let refused (failure: FailureClass) (error: string) =
                ctx.Response.StatusCode <- FailureClass.status failure
                htmlView (renderHome ctx None (Some error)) next ctx

            match AccountAddress.parse (text "user") (text "name") with
            | Error reason -> return! refused InvalidInput reason
            | Ok accountId ->
                match Currency.parse (text "currency") with
                | Error reason -> return! refused InvalidInput reason
                | Ok currency ->
                    let outcome =
                        UnitOfWorkGuard.run (loggerOf ctx) (sprintf "Creating the account %s" (AccountAddress.title accountId)) database.Connection (fun work ->
                            match kind with
                            | SavingsAccount ->
                                match Transactions.create database.Bus.send work.Database accountId currency with
                                | Ok() -> Ok()
                                | Error(SavingsTracker.Savings.CreateError.AlreadyExists _) -> Error Conflict
                                | Error(SavingsTracker.Savings.CreateError.MessageNotStored _) -> Error Failed
                            | CurrentAccountKind ->
                                match Current.create database.Bus.send work.Database accountId currency with
                                | Ok() -> Ok()
                                | Error(SavingsTracker.Accounts.CreateError.AlreadyExists _) -> Error Conflict
                                | Error(SavingsTracker.Accounts.CreateError.MessageNotStored _) -> Error Failed)

                    match outcome with
                    | Committed() ->
                        match! followSave ctx accountId createdVersion with
                        | Reached -> return! htmlView (renderPage ctx accountId None [] None) next ctx
                        // The account's own page cannot be rendered before the overview knows the account.
                        | Behind _ -> return! htmlView (renderHome ctx (Some Views.Banner.stillUpdating) None) next ctx
                    | Refused Conflict -> return! refused Conflict "That user already has an account with that name."
                    | Refused failure -> return! refused failure "The account could not be created."
                    | Threw -> return! refused Failed "The account could not be created."
        }

/// Shows the home page.
let homeHandler: HttpHandler =
    fun next ctx -> htmlView (renderHome ctx None None) next ctx

/// Refreshes the price of every security some user's savings account still holds shares of, as of
/// the clock's local date.
let private refreshHeldPrices (sources: SecuritySources) (clock: TimeProvider) (database: AppDatabase) : RefreshReport =
    let query = Connection.readDatabase database.Connection

    let held =
        Users.list query
        |> List.collect (Overview.list query)
        |> List.collect (function
            | Account.Savings savings -> savings.Securities
            | Account.Current _ -> [])
        |> List.filter (fun security -> Quantity.value security.Owned > 0)
        |> List.map (fun security -> security.Isin)

    let today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime)
    Securities.refreshPrices sources database.Bus database.Connection today held

/// Refreshes the held securities' prices and re-renders the home page with the outcome. Each
/// security commits in a unit of work of its own, so a failure never loses what was refreshed.
let pricesRefreshHandler: HttpHandler =
    fun next (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        let database = ctx.GetService<AppDatabase>()

        let outcome =
            try
                Ok(refreshHeldPrices (ctx.GetService<SecuritySources>()) (ctx.GetService<TimeProvider>()) database)
            with error ->
                (loggerOf ctx).LogError(error, "Refreshing the security prices failed.")
                Error()

        match outcome with
        | Ok report ->
            if not (List.isEmpty report.Failed && List.isEmpty report.NotAttempted) then
                ctx.Response.StatusCode <- FailureClass.status Failed

            htmlView (renderHome ctx (Some(Views.Home.refreshOutcome report)) None) next ctx
        | Error() ->
            ctx.Response.StatusCode <- FailureClass.status Failed
            htmlView (renderHome ctx (Some(Views.Banner.failure "The prices could not be refreshed.")) None) next ctx

/// Renders the rates page from the latest rates, with an optional banner above the table.
let private renderRates (ctx: Microsoft.AspNetCore.Http.HttpContext) (banner: XmlNode option) : XmlNode =
    let database = ctx.GetService<AppDatabase>()
    let query = Connection.readDatabase database.Connection

    Views.Rates.ratesPage (Rates.exchangeRates query EUR) (csrfToken ctx) banner

/// Shows the stored exchange rates and the refresh form.
let ratesHandler: HttpHandler =
    fun next ctx -> htmlView (renderRates ctx None) next ctx

/// The banner for a failed refresh. A storage failure is also logged, because the user cannot fix it.
let private refreshFailure (logger: ILogger) (error: RefreshError) : XmlNode =
    match error with
    | FetchFailed reason -> Views.Rates.refreshFailed (sprintf "The rates could not be fetched: %s" reason)
    | ParseFailed reason -> Views.Rates.refreshFailed (sprintf "The rates could not be read: %s" reason)
    | StorageFailed reason ->
        logger.LogError("The exchange rates could not be stored: {Reason}", reason)
        Views.Rates.refreshFailed (sprintf "The rates could not be stored: %s" reason)

/// How long the download of the exchange rates may take.
let private ratesDownloadTimeout = TimeSpan.FromSeconds 15.0

/// Refreshes the rates and re-renders the page with the outcome. It reports "Already up to date."
/// only when the day's rates were stored before the refresh.
let ratesRefreshHandler: HttpHandler =
    fun next (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        let database = ctx.GetService<AppDatabase>()
        let url = ctx.RequestServices.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>().["Rates:Url"]

        let url =
            url |> Option.ofObj |> Option.defaultValue "https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml"

        let storedBefore = Rates.exchangeRates (Connection.readDatabase database.Connection) EUR
        let outcome = Rates.refreshExchangeRates url ratesDownloadTimeout database.Bus.send database.Connection

        let banner =
            match outcome with
            | Ok rates when rates.OnDate = storedBefore.OnDate -> Views.Rates.alreadyUpToDate
            | Ok _ -> Views.Rates.refreshed
            | Error error ->
                ctx.Response.StatusCode <- FailureClass.status Failed
                refreshFailure (loggerOf ctx) error

        htmlView (renderRates ctx (Some banner)) next ctx

/// Renders the securities page from the stored securities, with an optional banner above the table.
let private renderSecurities (ctx: Microsoft.AspNetCore.Http.HttpContext) (banner: XmlNode option) : XmlNode =
    let database = ctx.GetService<AppDatabase>()
    let securities = Securities.list (Connection.readDatabase database.Connection)
    Views.Securities.securitiesPage (csrfToken ctx) securities banner

/// Lists every stored security with its category.
let securitiesHandler: HttpHandler =
    fun next ctx -> htmlView (renderSecurities ctx None) next ctx

/// The route that sets one security's category.
let private categoryRoute: PrintfFormat<string -> HttpHandler, unit, string, HttpHandler, string> = "/securities/%s/category"

/// Sets one security's category in one unit of work and re-renders the securities page with the
/// outcome. A posted ISIN or category that cannot be parsed writes nothing.
let categoryHandler (rawIsin: string) : HttpHandler =
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        task {
            let database = ctx.GetService<AppDatabase>()
            let! form = ctx.Request.ReadFormAsync()

            let posted =
                match form.TryGetValue "category" with
                | true, values when values.Count > 0 -> string values.[0]
                | _ -> ""

            let page (status: int) (banner: XmlNode) =
                ctx.Response.StatusCode <- status
                htmlView (renderSecurities ctx (Some banner)) next ctx

            match Isin.parse rawIsin, Views.Securities.parseCategory posted with
            | Error _, _ -> return! page 400 (Views.Banner.failure (sprintf "%s is not a valid ISIN." rawIsin))
            | _, None ->
                let reason = if posted = "" then "Choose a category." else sprintf "%s is not a category." posted
                return! page 400 (Views.Banner.failure reason)
            | Ok isin, Some category ->
                let outcome =
                    UnitOfWorkGuard.run (loggerOf ctx) (sprintf "Saving the category of %s" (Isin.value isin)) database.Connection (fun work ->
                        Securities.categorise database.Bus.send work.Database isin category)

                match outcome with
                | Committed() ->
                    let name =
                        Securities.read (Connection.readDatabase database.Connection) isin
                        |> Option.map (fun security -> security.Name)
                        |> Option.defaultValue (Isin.value isin)

                    return! page 200 (Views.Banner.success (sprintf "Saved %s: %s" name (Views.Securities.categoryLabel category)))
                | Refused(CategoryError.UnknownSecurity _) ->
                    return! page 404 (Views.Banner.failure (sprintf "Unknown security %s" (Isin.value isin)))
                | Refused _
                | Threw ->
                    return! page 500 (Views.Banner.failure (sprintf "The category of %s could not be saved." (Isin.value isin)))
        }

/// Renders the target allocation page, with an optional banner. The form shows the stored target, or the
/// texts a refused form posted.
let private renderTargetAllocation
    (ctx: Microsoft.AspNetCore.Http.HttpContext)
    (banner: XmlNode option)
    (postedTexts: CategoryTable<string> option)
    : XmlNode =
    let storedTexts () =
        let target = TargetAllocation.read (Connection.readDatabase (ctx.GetService<AppDatabase>()).Connection)

        CategoryTable.init (fun category ->
            CategoryTable.get category target |> NonNegative.value |> Views.TargetAllocation.percentText)

    postedTexts
    |> Option.defaultWith storedTexts
    |> Views.TargetAllocation.targetAllocationPage (csrfToken ctx) banner

/// Shows the target allocation that all users share.
let targetAllocationHandler: HttpHandler =
    fun next ctx -> htmlView (renderTargetAllocation ctx None None) next ctx

/// Saves the posted target allocation in one unit of work and re-renders its page with the outcome. A
/// failed save keeps the posted texts in the form.
let saveTargetAllocationHandler: HttpHandler =
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        task {
            let! form = ctx.Request.ReadFormAsync()
            let posted = Api.TargetAllocationForm.postedTexts form

            let failed (failure: FailureClass) (message: string) =
                ctx.Response.StatusCode <- FailureClass.status failure
                htmlView (renderTargetAllocation ctx (Some(Views.Banner.failure message)) (Some posted)) next ctx

            match Api.TargetAllocationForm.parse posted with
            | Error reason -> return! failed InvalidInput reason
            | Ok target ->
                let outcome =
                    UnitOfWorkGuard.run
                        (loggerOf ctx)
                        "Saving the target allocation"
                        (ctx.GetService<AppDatabase>()).Connection
                        (fun work -> TargetAllocation.save work.Database target)

                match outcome with
                | Committed() ->
                    let banner = Views.Banner.success "Target allocation updated."
                    return! htmlView (renderTargetAllocation ctx (Some banner) None) next ctx
                | Refused(SumNotWhole sum) ->
                    let sumText = Views.TargetAllocation.percentText sum
                    return! failed InvalidInput (sprintf "The targets add up to %s %%, not 100 %%." sumText)
                | Threw -> return! failed Failed "The target allocation could not be saved."
        }

/// A route that addresses one account by its user and its name, in a path segment each.
type private AccountRoute = PrintfFormat<string -> string -> HttpHandler, unit, string, HttpHandler, string * string>

/// The route of the page with one user's accounts.
let private userRoute: PrintfFormat<string -> HttpHandler, unit, string, HttpHandler, string> = "/accounts/%s"

/// The route of one account's page.
let private accountRoute: AccountRoute = "/accounts/%s/%s"

/// The route that addresses one account's transaction log.
let private transactionsRoute: AccountRoute = "/accounts/%s/%s/transactions"

/// Records a manual transaction for one account and re-renders its page with the outcome.
let manualEntryHandler (rawUser: string, rawAccount: string) : HttpHandler =
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        task {
            match AccountAddress.parse rawUser rawAccount with
            | Error _ -> return! notFound next ctx
            | Ok target ->
                let database = ctx.GetService<AppDatabase>()

                if not (accountExists database target) then
                    return! notFound next ctx
                else

                let invalid (banner: XmlNode option) (fieldErrors: (string * string) list) (posted: Api.TransactionForm option) =
                    ctx.Response.StatusCode <- FailureClass.status InvalidInput
                    htmlView (renderPage ctx target banner fieldErrors posted) next ctx

                match! ctx.TryBindFormAsync<Api.TransactionForm>() with
                | Error reason -> return! invalid (Some(Views.Banner.failure reason)) [ "kind", reason ] None
                | Ok posted ->
                    match Api.TransactionForm.toTransaction posted with
                    | Error fieldErrors -> return! invalid None fieldErrors (Some posted)
                    | Ok transaction ->
                        let sources = ctx.GetService<SecuritySources>()

                        match Api.ManualEntry.store (loggerOf ctx) sources database target transaction with
                        | Ok _ ->
                            let! page = renderSaved ctx target (storedVersion database target) (Views.Banner.success "Transaction added.")
                            return! htmlView page next ctx
                        | Error(UnknownTarget, _) -> return! notFound next ctx
                        | Error(failure, message) ->
                            ctx.Response.StatusCode <- FailureClass.status failure
                            return! htmlView (renderPage ctx target (Some(Views.Banner.failure message)) [] (Some posted)) next ctx
        }

/// Shows an account's transaction log.
let transactionsHandler (rawUser: string, rawAccount: string) : HttpHandler =
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        match AccountAddress.parse rawUser rawAccount with
        | Error _ -> notFound next ctx
        | Ok target ->
            let database = ctx.GetService<AppDatabase>()

            if accountExists database target then
                let version, transactions = SavingsTracker.Savings.Transactions.read (Connection.readDatabase database.Connection) target
                htmlView (Views.Transactions.transactionsPage target version transactions) next ctx
            else
                notFound next ctx

/// The route that sets one current account's cash.
let private cashRoute: AccountRoute = "/accounts/%s/%s/cash"

/// Sets one current account's cash in one unit of work and re-renders its page. The form posts the
/// account version its page showed, so a page that is out of date changes nothing.
let cashHandler (rawUser: string, rawAccount: string) : HttpHandler =
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        task {
            match AccountAddress.parse rawUser rawAccount with
            | Error _ -> return! notFound next ctx
            | Ok target ->
                let database = ctx.GetService<AppDatabase>()

                if not (accountExists database target) then
                    return! notFound next ctx
                else

                let! form = ctx.Request.ReadFormAsync()

                let posted (name: string) =
                    match form.TryGetValue name with
                    | true, values when values.Count > 0 -> string values.[0]
                    | _ -> ""

                let failed (failure: FailureClass) (message: string) (fieldErrors: (string * string) list) =
                    ctx.Response.StatusCode <- FailureClass.status failure
                    htmlView (renderPage ctx target (Some(Views.Banner.failure message)) fieldErrors None) next ctx

                let invariant = System.Globalization.CultureInfo.InvariantCulture

                match
                    Int32.TryParse(posted "version", System.Globalization.NumberStyles.None, invariant),
                    Decimal.TryParse(posted "amount", System.Globalization.NumberStyles.Number, invariant)
                with
                | (false, _), _ -> return! failed InvalidInput "The form has no valid account version; try again." []
                | _, (false, _) -> return! failed InvalidInput "Enter an amount." [ "amount", "Enter an amount." ]
                | (true, expectedVersion), (true, amount) ->
                    let outcome =
                        UnitOfWorkGuard.run (loggerOf ctx) (sprintf "Setting the cash of %s" (AccountAddress.title target)) database.Connection (fun work ->
                            Current.updateCashAccount database.Bus.send work.Database target expectedVersion amount)

                    match outcome with
                    | Committed() ->
                        let! page = renderSaved ctx target (expectedVersion + 1) (Views.Banner.success "Cash updated.")
                        return! htmlView page next ctx
                    | Refused(CashError.UnknownAccount _) -> return! notFound next ctx
                    | Refused(CashError.VersionConflict _) -> return! failed Conflict "The account changed while saving; try again." []
                    | Refused(CashError.MessageNotStored _)
                    | Threw -> return! failed Failed "The cash could not be saved." []
        }

/// The route that imports an export into one account.
let private importRoute: AccountRoute = "/accounts/%s/%s/import"

/// The application's Giraffe pipeline. Every route except the login page sits behind the sign-in
/// requirement, so a new route is protected by default. Public so the test project can host it in process.
let webApp: HttpHandler =
    choose [
        GET >=> route "/login" >=> Csrf.generateCsrfToken >=> Api.Login.loginPageHandler
        POST >=> route "/login" >=> validateCsrfToken >=> Csrf.generateCsrfToken >=> Api.Login.signInHandler

        Api.Login.requireSignIn
        >=> choose [
            GET >=> route "/logout" >=> Csrf.generateCsrfToken >=> Api.Login.logoutPageHandler
            POST >=> route "/logout" >=> validateCsrfToken >=> Api.Login.signOutHandler

            route "/" >=> Csrf.generateCsrfToken >=> homeHandler

            POST >=> route "/current" >=> validateCsrfToken >=> Csrf.generateCsrfToken >=> createAccountHandler CurrentAccountKind
            POST >=> route "/savings" >=> validateCsrfToken >=> Csrf.generateCsrfToken >=> createAccountHandler SavingsAccount
            POST >=> route "/prices/refresh" >=> validateCsrfToken >=> Csrf.generateCsrfToken >=> pricesRefreshHandler
            POST >=> routef cashRoute (fun account -> validateCsrfToken >=> Csrf.generateCsrfToken >=> cashHandler account)

            GET >=> route "/securities" >=> Csrf.generateCsrfToken >=> securitiesHandler
            POST >=> routef categoryRoute (fun (rawIsin: string) -> validateCsrfToken >=> Csrf.generateCsrfToken >=> categoryHandler rawIsin)
            GET >=> route "/target-allocation" >=> Csrf.generateCsrfToken >=> targetAllocationHandler
            POST >=> route "/target-allocation" >=> validateCsrfToken >=> Csrf.generateCsrfToken >=> saveTargetAllocationHandler
            GET >=> route "/rates" >=> Csrf.generateCsrfToken >=> ratesHandler
            POST >=> route "/rates/refresh" >=> validateCsrfToken >=> Csrf.generateCsrfToken >=> ratesRefreshHandler
            GET >=> routef transactionsRoute transactionsHandler
            GET >=> routef userRoute (fun (rawUser: string) -> Csrf.generateCsrfToken >=> userPageHandler rawUser)
            POST >=> routef emergencyCashRoute (fun (rawUser: string) -> validateCsrfToken >=> Csrf.generateCsrfToken >=> emergencyCashHandler rawUser)
            GET >=> routef accountRoute (fun account -> Csrf.generateCsrfToken >=> accountPageHandler account)
            POST >=> routef transactionsRoute (fun account -> validateCsrfToken >=> Csrf.generateCsrfToken >=> manualEntryHandler account)
            POST >=> routef importRoute (fun account -> validateCsrfToken >=> Csrf.generateCsrfToken >=> importHandler account)
        ]
    ]

/// The limiter for one client on one endpoint, or none for a path that is not rate limited.
/// Giraffe's routing exposes no endpoint metadata, so the limiter reads the request path itself.
let private limiterFor (ctx: Microsoft.AspNetCore.Http.HttpContext) =
    let client =
        match ctx.Connection.RemoteIpAddress with
        | null -> "local"
        | address -> string address

    let path = ctx.Request.Path.Value |> Option.ofObj |> Option.defaultValue ""
    let isPost = Microsoft.AspNetCore.Http.HttpMethods.IsPost ctx.Request.Method

    if isPost && System.Text.RegularExpressions.Regex.IsMatch(path, "^/accounts/[^/]+/[^/]+/import$") then
        let key = "import:" + path + ":" + client

        System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            key,
            fun _ ->
                System.Threading.RateLimiting.FixedWindowRateLimiterOptions(
                    PermitLimit = 1,
                    Window = TimeSpan.FromSeconds 5.0,
                    QueueLimit = 0
                )
        )
    elif isPost && System.Text.RegularExpressions.Regex.IsMatch(path, "^/accounts/[^/]+/[^/]+/transactions$") then
        let key = "manual:" + path + ":" + client

        System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            key,
            fun _ ->
                System.Threading.RateLimiting.FixedWindowRateLimiterOptions(
                    PermitLimit = 5,
                    Window = TimeSpan.FromMinutes 1.0,
                    QueueLimit = 0
                )
        )
    else
        System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("unlimited:" + client)

/// How long one request to the listing service or the quote service may take.
let private securitiesRequestTimeout = TimeSpan.FromSeconds 15.0

/// The services securities are looked up in, from the Securities section, defaulting to the public
/// OpenFIGI and Yahoo addresses.
let private securitySources (configuration: Microsoft.Extensions.Configuration.IConfiguration) : SecuritySources =
    let setting (key: string) (fallback: string) =
        configuration.[key] |> Option.ofObj |> Option.defaultValue fallback

    {
        OpenFigiUrl = setting "Securities:OpenFigiUrl" "https://api.openfigi.com"
        YahooUrl = setting "Securities:YahooUrl" "https://query1.finance.yahoo.com"
        Timeout = securitiesRequestTimeout
    }

/// Registers the services the request pipeline reads, and the delivery of the messages it sends.
let configureServices (services: IServiceCollection) (connection: Connection) (bus: SqliteBus) (login: Api.LoginSettings) =
    Api.Login.configureServices services login

    services.AddSingleton<AppDatabase>(
        Func<IServiceProvider, AppDatabase>(fun provider ->
            let logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger "SavingsTracker.Web"
            AppDatabase(connection, LoggedBus.create logger bus))
    )
    |> ignore

    services.AddHostedService(fun provider ->
        new MessageDeliveryService(bus, provider.GetRequiredService<ILogger<MessageDeliveryService>>()))
    |> ignore

    services.AddSingleton<TimeProvider>(TimeProvider.System) |> ignore

    services.AddSingleton<SecuritySources>(
        Func<IServiceProvider, SecuritySources>(fun provider ->
            securitySources (provider.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()))
    )
    |> ignore

    services.AddRateLimiter(fun options ->
        options.RejectionStatusCode <- Microsoft.AspNetCore.Http.StatusCodes.Status429TooManyRequests

        options.GlobalLimiter <-
            System.Threading.RateLimiting.PartitionedRateLimiter.Create<Microsoft.AspNetCore.Http.HttpContext, string>(fun ctx ->
                limiterFor ctx))
    |> ignore

/// Configures the ASP.NET Core pipeline around webApp. Static files are served before the login is
/// read, so they stay public.
let configureApp (app: IApplicationBuilder) =
    Api.Login.warnWhenNoCodeIsNeeded app.ApplicationServices
    app.UseStaticFiles().UseRateLimiter().UseAuthentication().UseGiraffe webApp |> ignore

/// Opens the database, applies every module's schema, and subscribes the read models to a bus on it.
let private openDatabase (path: string) : Connection * SqliteBus =
    let connection = Persistence.openConnection (ConnectionString path)
    let bus = SqliteBus.create connection

    Subscriptions.register bus
    DatabaseSetup.applySchemas connection

    connection, bus

/// Refreshes the exchange rates once per day, logging any failure and
/// waiting 24 hours before the next attempt. Registered only by main, so an in-process host used
/// by tests never starts it.
type RatesRefreshService(database: AppDatabase, configuration: Microsoft.Extensions.Configuration.IConfiguration, logger: Microsoft.Extensions.Logging.ILogger<RatesRefreshService>) =
    inherit Microsoft.Extensions.Hosting.BackgroundService()

    let url =
        configuration.["Rates:Url"]
        |> Option.ofObj
        |> Option.defaultValue "https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml"

    let refreshOnce () =
        match Rates.refreshExchangeRates url ratesDownloadTimeout database.Bus.send database.Connection with
        | Ok rates ->
            logger.LogInformation("Refreshed exchange rates into {BaseCurrency}.", Currency.code rates.BaseCurrency)
        | Error error -> logger.LogWarning("Exchange rates could not be refreshed: {Reason}", sprintf "%A" error)

    override _.ExecuteAsync(stoppingToken: System.Threading.CancellationToken) =
        task {
            // Wait a full day before the first refresh, then keep a daily cadence; the on-demand
            // button covers the first fetch.
            while not stoppingToken.IsCancellationRequested do
                try
                    do! System.Threading.Tasks.Task.Delay(TimeSpan.FromHours 24.0, stoppingToken)
                with :? System.OperationCanceledException ->
                    ()

                if not stoppingToken.IsCancellationRequested then
                    refreshOnce ()
        }

/// Refreshes the held securities' prices once per day, logging the report and any securities left
/// unrefreshed, and waiting 24 hours before the next attempt. Registered only by main, so an
/// in-process host used by tests never starts it.
type PricesRefreshService(database: AppDatabase, clock: TimeProvider, sources: SecuritySources, logger: Microsoft.Extensions.Logging.ILogger<PricesRefreshService>) =
    inherit Microsoft.Extensions.Hosting.BackgroundService()

    let refreshOnce () =
        try
            let report = refreshHeldPrices sources clock database
            logger.LogInformation("Refreshed security prices: {Report}", sprintf "%A" report)

            if not (List.isEmpty report.Failed && List.isEmpty report.NotAttempted) then
                logger.LogWarning("Some security prices could not be refreshed: {Report}", sprintf "%A" report)
        with error ->
            logger.LogWarning(error, "Security prices could not be refreshed.")

    override _.ExecuteAsync(stoppingToken: System.Threading.CancellationToken) =
        task {
            // The same cadence as the exchange rates; the on-demand button covers the time before
            // the first refresh.
            while not stoppingToken.IsCancellationRequested do
                try
                    do! System.Threading.Tasks.Task.Delay(TimeSpan.FromHours 24.0, stoppingToken)
                with :? System.OperationCanceledException ->
                    ()

                if not stoppingToken.IsCancellationRequested then
                    refreshOnce ()
        }

/// Opens the database and serves the app until it is stopped.
let private run (builder: WebApplicationBuilder) (login: Api.LoginSettings) =
    Directory.CreateDirectory(DatabaseFile.folder builder.Configuration builder.Environment) |> ignore
    let connection, bus = openDatabase (DatabaseFile.path builder.Configuration builder.Environment)

    configureServices builder.Services connection bus login
    builder.Services.AddAntiforgery() |> ignore
    builder.Services.AddHostedService<RatesRefreshService>() |> ignore
    builder.Services.AddHostedService<PricesRefreshService>() |> ignore

    let app = builder.Build()

    configureApp app

    app.Run()

[<EntryPoint>]
let main args =
    let builder = WebApplication.CreateBuilder args

    match Api.Login.loadSettings builder.Configuration builder.Environment with
    | Ok login ->
        run builder login
        0
    | Error problems ->
        problems |> List.iter (eprintfn "%s")
        1
