module SavingsTracker.Web.Program

open System
open System.IO
open Microsoft.AspNetCore.Builder
open Microsoft.AspNetCore.Hosting
open Microsoft.AspNetCore.HttpOverrides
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
open SavingsTracker.InMemoryBus
open SavingsTracker.Persistence
open SavingsTracker.Shared

/// The antiforgery token a page renders, taken from the items Csrf.generateCsrfToken fills.
let private csrfToken (ctx: Microsoft.AspNetCore.Http.HttpContext) =
    match ctx.Items.TryGetValue "CsrfToken" with
    | true, (:? string as token) -> token
    | _ -> ""

/// A plain 404 that writes no body. Giraffe's RequestErrors.NOT_FOUND negotiates a response,
/// which needs AddGiraffe and so fails in a host that only registers the services this app uses.
let private notFound: HttpHandler =
    fun (_: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        ctx.Response.StatusCode <- 404
        System.Threading.Tasks.Task.FromResult(Some ctx)

/// The logger a handler reports its failures to.
let private loggerOf (ctx: Microsoft.AspNetCore.Http.HttpContext) : ILogger =
    ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger "SavingsTracker.Web"

/// Whether the account has ever been created, which every write path requires.
let private accountExists (database: AppDatabase) (accountId: AccountId) =
    Overview.list (Connection.readDatabase database.Connection)
    |> List.exists (fun account ->
        let name =
            match account with
            | Account.Current current -> current.AccountId
            | Account.Savings savings -> savings.AccountId

        name = accountId)

/// Renders an account's overview, with an optional banner above it. A failed POST passes what it
/// posted, so the form keeps the input and the fields that kind uses stay visible.
let private renderPage (ctx: Microsoft.AspNetCore.Http.HttpContext) (target: AccountId) (banner: XmlNode option) (fieldErrors: (string * string) list) (posted: Api.TransactionForm option) =
    let database = ctx.GetService<AppDatabase>()
    let overview =
        Overview.read (Connection.readDatabase database.Connection) target
        |> Option.defaultWith (fun () -> invalidOp "An account page is rendered only for a created account.")

    let entryForm = Api.ManualEntry.form target (csrfToken ctx) fieldErrors posted
    Views.Account.accountPage (csrfToken ctx) overview banner entryForm

/// Imports the uploaded export for one account and renders its page with the outcome.
let importHandler: string -> HttpHandler =
    fun rawName ->
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        task {
            match AccountId.parse rawName with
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
                                (loggerOf ctx).LogError(error, "Importing into {Account} failed.", AccountId.value target)
                                Error [ SavingsTracker.Avanza.Import.ImportError.Storage "The import could not be saved." ]

                        match parsed with
                        | Ok inserted -> None, Ok inserted
                        | Error errors -> Some(Api.Import.failureOf errors), Error errors

                failure |> Option.iter (fun failure -> ctx.Response.StatusCode <- FailureClass.status failure)
                return! htmlView (renderPage ctx target (Some(Views.Banner.importOutcome true outcome)) [] None) next ctx
        }

/// Shows one account's overview. A name that cannot be parsed is a missing page.
let accountPageHandler: string -> HttpHandler =
    fun rawName ->
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        match AccountId.parse rawName with
        | Error _ -> notFound next ctx
        | Ok opened ->
            let database = ctx.GetService<AppDatabase>()

            if accountExists database opened then
                htmlView (renderPage ctx opened None [] None) next ctx
            else
                notFound next ctx

/// The kind a creation form posts, chosen by the route it submits to.
type private AccountKind =
    | SavingsAccount
    | CurrentAccountKind

/// Creates an account from the posted name and currency, then renders its page or the list.
let private createAccountHandler (kind: AccountKind) : HttpHandler =
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        task {
            let database = ctx.GetService<AppDatabase>()
            let! form = ctx.Request.ReadFormAsync()

            let text (name: string) =
                match form.TryGetValue name with
                | true, values when values.Count > 0 -> string values.[0]
                | _ -> ""

            let listed (failure: FailureClass) (error: string) =
                ctx.Response.StatusCode <- FailureClass.status failure
                let query = Connection.readDatabase database.Connection
                let accounts = Overview.list query
                htmlView (Views.Accounts.accountsPage (csrfToken ctx) accounts (Allocations.read query) None (Some error)) next ctx

            match AccountId.parse (text "name") with
            | Error reason -> return! listed InvalidInput reason
            | Ok accountId ->
                match Currency.parse (text "currency") with
                | Error reason -> return! listed InvalidInput reason
                | Ok currency ->
                    let outcome =
                        UnitOfWorkGuard.run (loggerOf ctx) (sprintf "Creating the account %s" (AccountId.value accountId)) database.Connection (fun work ->
                            let send message = database.Bus.send work.Database message

                            match kind with
                            | SavingsAccount ->
                                match Transactions.create send work.Database accountId currency with
                                | Ok() -> Ok()
                                | Error(SavingsTracker.Savings.CreateError.AlreadyExists _) -> Error Conflict
                                | Error(SavingsTracker.Savings.CreateError.BusFailed _) -> Error Failed
                            | CurrentAccountKind ->
                                match Current.create send work.Database accountId currency with
                                | Ok() -> Ok()
                                | Error(SavingsTracker.Accounts.CreateError.AlreadyExists _) -> Error Conflict
                                | Error(SavingsTracker.Accounts.CreateError.BusFailed _) -> Error Failed)

                    match outcome with
                    | Committed() ->
                        let overview =
                            Overview.read (Connection.readDatabase database.Connection) accountId
                            |> Option.defaultWith (fun () -> invalidOp "A created account must be readable.")

                        let entryForm = Api.ManualEntry.form accountId (csrfToken ctx) [] None
                        return! htmlView (Views.Account.accountPage (csrfToken ctx) overview None entryForm) next ctx
                    | Refused Conflict -> return! listed Conflict "An account with that name already exists."
                    | Refused failure -> return! listed failure "The account could not be created."
                    | Threw -> return! listed Failed "The account could not be created."
        }

/// Renders the accounts list, with an optional banner above it.
let private renderAccounts (ctx: Microsoft.AspNetCore.Http.HttpContext) (banner: XmlNode option) : XmlNode =
    let database = ctx.GetService<AppDatabase>()
    let query = Connection.readDatabase database.Connection
    Views.Accounts.accountsPage (csrfToken ctx) (Overview.list query) (Allocations.read query) banner None

/// Lists every account that has activity.
let accountsHandler: HttpHandler =
    fun next ctx -> htmlView (renderAccounts ctx None) next ctx

/// Refreshes the price of every security some savings account still holds shares of, as of the
/// clock's local date.
let private refreshHeldPrices (sources: SecuritySources) (clock: TimeProvider) (database: AppDatabase) : RefreshReport =
    let held =
        Overview.list (Connection.readDatabase database.Connection)
        |> List.collect (function
            | Account.Savings savings -> savings.Securities
            | Account.Current _ -> [])
        |> List.filter (fun security -> Quantity.value security.Owned > 0)
        |> List.map (fun security -> security.Isin)

    let today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime)
    Securities.refreshPrices sources database.Bus database.Connection today held

/// The failure class of a price refresh, or none when every security was refreshed or had nothing
/// due. A new price that cannot be converted for want of an exchange rate is a conflict with the
/// stored rates; any other failure, and a run the quote service throttled, is a failed refresh.
let private refreshFailureClass (report: RefreshReport) : FailureClass option =
    let classOf (error: SecurityError) : FailureClass =
        match error with
        | SecurityError.BusFailed(_, SavingsTracker.Messaging.HandlerError reported) ->
            match reported with
            | :? OverviewError as overview ->
                match overview with
                | OverviewError.ExchangeRate _ -> Conflict
                | _ -> Failed
            | _ -> Failed
        | _ -> Failed

    let unattempted = if List.isEmpty report.NotAttempted then [] else [ Failed ]
    let failures = (report.Failed |> List.map classOf) @ unattempted

    if List.isEmpty failures then None else Some(FailureClass.worst failures)

/// Refreshes the held securities' prices and re-renders the accounts list with the outcome. Each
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
            refreshFailureClass report
            |> Option.iter (fun failure -> ctx.Response.StatusCode <- FailureClass.status failure)

            htmlView (renderAccounts ctx (Some(Views.Accounts.refreshOutcome report))) next ctx
        | Error() ->
            ctx.Response.StatusCode <- FailureClass.status Failed
            htmlView (renderAccounts ctx (Some(Views.Banner.failure "The prices could not be refreshed."))) next ctx

/// Renders the rates page from the stored snapshot, with an optional banner above the table.
let private renderRates (ctx: Microsoft.AspNetCore.Http.HttpContext) (banner: XmlNode option) : XmlNode =
    let database = ctx.GetService<AppDatabase>()
    let query = Connection.readDatabase database.Connection
    let rates = Rates.exchangeRates query EUR |> Result.toOption
    Views.Rates.ratesPage rates (csrfToken ctx) banner

/// Shows the stored exchange rates and the refresh form.
let ratesHandler: HttpHandler =
    fun next ctx -> htmlView (renderRates ctx None) next ctx

/// The number of the refresh the page reports as a failure, if any.
let private refreshFailure (outcome: Result<ExchangeRates, RefreshError>) : XmlNode option =
    match outcome with
    | Ok _ -> None
    | Error(FetchFailed reason) -> Some(Views.Rates.refreshFailed (sprintf "The rates could not be fetched: %s" reason))
    | Error(ParseFailed reason) -> Some(Views.Rates.refreshFailed (sprintf "The rates could not be read: %s" reason))
    | Error(StorageFailed reason) -> Some(Views.Rates.refreshFailed (sprintf "The rates could not be stored: %s" reason))

/// Refreshes the rates in one unit of work and re-renders the page with the outcome. A snapshot
/// that was already the day's reports "Already up to date." rather than a second fetch.
let ratesRefreshHandler: HttpHandler =
    fun next (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        let database = ctx.GetService<AppDatabase>()
        let url = ctx.RequestServices.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>().["Rates:Url"]

        let url =
            url |> Option.ofObj |> Option.defaultValue "https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml"

        let today = DateOnly.FromDateTime DateTime.Today

        let outcome =
            UnitOfWorkGuard.run (loggerOf ctx) "Refreshing the exchange rates" database.Connection (fun work ->
                Rates.refreshExchangeRates url (fun rates -> database.Bus.send work.Database rates) work.Database)

        let banner =
            match outcome with
            | Committed rates -> if rates.OnDate = today then Some Views.Rates.alreadyUpToDate else None
            | Refused error ->
                ctx.Response.StatusCode <- FailureClass.status Failed
                refreshFailure (Error error)
            | Threw ->
                ctx.Response.StatusCode <- FailureClass.status Failed
                Some(Views.Rates.refreshFailed "The rates could not be stored.")

        htmlView (renderRates ctx banner) next ctx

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
                        Securities.categorise (fun message -> database.Bus.send work.Database message) work.Database isin category)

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

/// The route that addresses one account by the name in its single path segment.
let private accountRoute: PrintfFormat<string -> HttpHandler, unit, string, HttpHandler, string> = "/accounts/%s"

/// The route that addresses one account's transaction log.
let private transactionsRoute: PrintfFormat<string -> HttpHandler, unit, string, HttpHandler, string> = "/accounts/%s/transactions"

/// Records a manual transaction for one account and re-renders its page with the outcome.
let manualEntryHandler (rawName: string) : HttpHandler =
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        task {
            match AccountId.parse rawName with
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
                            return! htmlView (renderPage ctx target (Some(Views.Banner.success "Transaction added.")) [] None) next ctx
                        | Error(UnknownTarget, _) -> return! notFound next ctx
                        | Error(failure, message) ->
                            ctx.Response.StatusCode <- FailureClass.status failure
                            return! htmlView (renderPage ctx target (Some(Views.Banner.failure message)) [] (Some posted)) next ctx
        }

/// Shows an account's transaction log. The log route is matched before the account route,
/// because an account name cannot contain a slash but the log path has one.
let transactionsHandler (rawName: string) : HttpHandler =
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        match AccountId.parse rawName with
        | Error _ -> notFound next ctx
        | Ok target ->
            let database = ctx.GetService<AppDatabase>()

            if accountExists database target then
                let version, transactions = SavingsTracker.Savings.Transactions.read (Connection.readDatabase database.Connection) target
                htmlView (Views.Transactions.transactionsPage target version transactions) next ctx
            else
                notFound next ctx

/// The route that sets one current account's cash.
let private cashRoute: PrintfFormat<string -> HttpHandler, unit, string, HttpHandler, string> = "/accounts/%s/cash"

/// Sets one current account's cash in one unit of work and re-renders its page.
let cashHandler (rawName: string) : HttpHandler =
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        task {
            match AccountId.parse rawName with
            | Error _ -> return! notFound next ctx
            | Ok target ->
                let database = ctx.GetService<AppDatabase>()

                if not (accountExists database target) then
                    return! notFound next ctx
                else

                let! form = ctx.Request.ReadFormAsync()

                let posted =
                    match form.TryGetValue "amount" with
                    | true, values when values.Count > 0 -> string values.[0]
                    | _ -> ""

                let failed (failure: FailureClass) (message: string) (fieldErrors: (string * string) list) =
                    ctx.Response.StatusCode <- FailureClass.status failure
                    htmlView (renderPage ctx target (Some(Views.Banner.failure message)) fieldErrors None) next ctx

                match Decimal.TryParse(posted, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture) with
                | false, _ -> return! failed InvalidInput "Enter an amount." [ "amount", "Enter an amount." ]
                | true, amount ->
                    let outcome =
                        UnitOfWorkGuard.run (loggerOf ctx) (sprintf "Setting the cash of %s" (AccountId.value target)) database.Connection (fun work ->
                            Current.updateCashAccount (fun message -> database.Bus.send work.Database message) work.Database target amount)

                    match outcome with
                    | Committed() -> return! htmlView (renderPage ctx target (Some(Views.Banner.success "Cash updated.")) [] None) next ctx
                    | Refused(CashError.UnknownAccount _) -> return! notFound next ctx
                    | Refused(CashError.BusFailed _)
                    | Threw -> return! failed Failed "The cash could not be saved." []
        }

/// The route that imports an export into one account.
let private importRoute: PrintfFormat<string -> HttpHandler, unit, string, HttpHandler, string> = "/accounts/%s/import"

/// The application's Giraffe pipeline. Public so the test project can host it in process.
let webApp: HttpHandler =
    choose [
        route "/" >=> Csrf.generateCsrfToken >=> accountsHandler

        POST >=> route "/current" >=> Csrf.validateCsrfToken >=> Csrf.generateCsrfToken >=> createAccountHandler CurrentAccountKind
        POST >=> route "/savings" >=> Csrf.validateCsrfToken >=> Csrf.generateCsrfToken >=> createAccountHandler SavingsAccount
        POST >=> route "/prices/refresh" >=> Csrf.validateCsrfToken >=> Csrf.generateCsrfToken >=> pricesRefreshHandler
        POST >=> routef cashRoute (fun (rawName: string) -> Csrf.validateCsrfToken >=> Csrf.generateCsrfToken >=> cashHandler rawName)

        GET >=> route "/securities" >=> Csrf.generateCsrfToken >=> securitiesHandler
        POST >=> routef categoryRoute (fun (rawIsin: string) -> Csrf.validateCsrfToken >=> Csrf.generateCsrfToken >=> categoryHandler rawIsin)
        GET >=> route "/rates" >=> Csrf.generateCsrfToken >=> ratesHandler
        POST >=> route "/rates/refresh" >=> Csrf.validateCsrfToken >=> Csrf.generateCsrfToken >=> ratesRefreshHandler
        GET >=> routef transactionsRoute transactionsHandler
        GET >=> routef accountRoute (fun (rawName: string) -> Csrf.generateCsrfToken >=> accountPageHandler rawName)
        POST >=> routef transactionsRoute (fun (rawName: string) -> Csrf.validateCsrfToken >=> Csrf.generateCsrfToken >=> manualEntryHandler rawName)
        POST >=> routef importRoute (fun (rawName: string) -> Csrf.validateCsrfToken >=> Csrf.generateCsrfToken >=> importHandler rawName)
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

    if isPost && System.Text.RegularExpressions.Regex.IsMatch(path, "^/accounts/[^/]+/import$") then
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
    elif isPost && System.Text.RegularExpressions.Regex.IsMatch(path, "^/accounts/[^/]+/transactions$") then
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

/// The services securities are looked up in, from the Securities section, defaulting to the public
/// OpenFIGI and Yahoo addresses.
let private securitySources (configuration: Microsoft.Extensions.Configuration.IConfiguration) : SecuritySources =
    let setting (key: string) (fallback: string) =
        configuration.[key] |> Option.ofObj |> Option.defaultValue fallback

    {
        OpenFigiUrl = setting "Securities:OpenFigiUrl" "https://api.openfigi.com"
        YahooUrl = setting "Securities:YahooUrl" "https://query1.finance.yahoo.com"
    }

/// Registers the services the request pipeline reads.
let configureServices (services: IServiceCollection) (database: AppDatabase) =
    services.AddSingleton database |> ignore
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

/// Configures the ASP.NET Core pipeline around webApp. The forwarded headers come first, so that
/// everything after them sees the client's address and scheme rather than the reverse proxy's. They
/// are trusted only from a loopback address, which is the middleware's default.
let configureApp (app: IApplicationBuilder) =
    let forwardedHeaders =
        ForwardedHeadersOptions(ForwardedHeaders = (ForwardedHeaders.XForwardedFor ||| ForwardedHeaders.XForwardedProto))

    app.UseForwardedHeaders(forwardedHeaders).UseStaticFiles().UseRateLimiter().UseGiraffe webApp
    |> ignore

/// The path the SQLite file lives at, defaulting to data/savingstracker.db under the content
/// root. Creates the directory if it is absent.
let private databasePath (builder: WebApplicationBuilder) =
    let configured =
        builder.Configuration.["Storage:DatabasePath"] |> Option.ofObj |> Option.defaultValue "data/savingstracker.db"

    let path = Path.Combine(builder.Environment.ContentRootPath, configured)

    match Path.GetDirectoryName path |> Option.ofObj with
    | Some directory when not (String.IsNullOrEmpty directory) -> Directory.CreateDirectory directory |> ignore
    | _ -> ()

    path

/// Opens the database, applies the schema in one unit of work, and subscribes the overview
/// update so every written transaction moves the position inside the same unit of work.
let private openDatabase (path: string) =
    let connection = Persistence.openConnection (ConnectionString path)
    let bus = InMemoryBus.create ()

    bus.subscribe<TransactionsWritten, OverviewError> (fun database written ->
        Overview.updateSavings database written.AccountId written.Transactions)

    bus.subscribe<SavingsAccountCreated, OverviewError> (fun database created ->
        Overview.registerSavingsAccount database created.AccountId created.Currency)

    bus.subscribe<CurrentAccountCreated, OverviewError> (fun database created ->
        Overview.registerCurrentAccount database created.AccountId created.Currency)

    bus.subscribe<CashUpdate, OverviewError> (fun database update ->
        Overview.updateCurrent database update)

    bus.subscribe<PriceUpdated, OverviewError> (fun database update -> Overview.updatePrice database update)

    bus.subscribe<ExchangeRatesRefreshed, OverviewError> (fun database rates -> Overview.updateRates database rates)

    bus.subscribe<TransactionsWritten, AllocationError> (fun database written ->
        Allocations.updateSavings database written)

    bus.subscribe<CashUpdate, AllocationError> (fun database update -> Allocations.updateCurrent database update)

    bus.subscribe<PriceUpdated, AllocationError> (fun database update -> Allocations.updatePrice database update)

    bus.subscribe<SecurityCategorised, AllocationError> (fun database categorised ->
        Allocations.updateCategory database categorised)

    bus.subscribe<ExchangeRatesRefreshed, AllocationError> (fun database rates ->
        Allocations.updateRates database rates)

    let work = connection.beginTransaction ()
    work.Database.execute (Transactions.schemaScript, []) |> ignore
    work.Database.execute (Overview.schemaScript, []) |> ignore
    work.Database.execute (Rates.schemaScript, []) |> ignore
    work.Database.execute (Securities.schemaScript, []) |> ignore
    work.Database.execute (Current.schemaScript, []) |> ignore
    work.Database.execute (Allocations.schemaScript, []) |> ignore
    work.commit ()

    AppDatabase(connection, bus)

/// Refreshes the exchange rates once per day in its own unit of work, logging any failure and
/// waiting 24 hours before the next attempt. Registered only by main, so an in-process host used
/// by tests never starts it.
type RatesRefreshService(database: AppDatabase, configuration: Microsoft.Extensions.Configuration.IConfiguration, logger: Microsoft.Extensions.Logging.ILogger<RatesRefreshService>) =
    inherit Microsoft.Extensions.Hosting.BackgroundService()

    let url =
        configuration.["Rates:Url"]
        |> Option.ofObj
        |> Option.defaultValue "https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml"

    let refreshOnce () =
        let work = database.Connection.beginTransaction ()

        try
            match Rates.refreshExchangeRates url (fun rates -> database.Bus.send work.Database rates) work.Database with
            | Ok rates ->
                work.commit ()
                logger.LogInformation("Refreshed exchange rates into {BaseCurrency}.", Currency.code rates.BaseCurrency)
            | Error error ->
                work.rollback ()
                logger.LogWarning("Exchange rates could not be refreshed: {Reason}", sprintf "%A" error)
        with error ->
            work.rollback ()
            logger.LogWarning(error, "Exchange rates could not be refreshed.")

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

[<EntryPoint>]
let main args =
    let builder = WebApplication.CreateBuilder args
    let database = openDatabase (databasePath builder)

    configureServices builder.Services database
    builder.Services.AddAntiforgery() |> ignore
    builder.Services.AddHostedService<RatesRefreshService>() |> ignore
    builder.Services.AddHostedService<PricesRefreshService>() |> ignore

    let app = builder.Build()

    configureApp app

    app.Run()

    0
