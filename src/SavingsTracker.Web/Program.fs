module SavingsTracker.Web.Program

open System
open System.IO
open Microsoft.AspNetCore.Builder
open Microsoft.AspNetCore.Hosting
open Microsoft.AspNetCore.RateLimiting
open Microsoft.Extensions.DependencyInjection
open Giraffe
open Giraffe.ViewEngine
open SavingsTracker.Broker
open SavingsTracker.InMemoryBus
open SavingsTracker.Persistence
open SavingsTracker.Shared

/// The antiforgery token a page renders, taken from the items Csrf.generateCsrfToken fills.
let private csrfToken (ctx: Microsoft.AspNetCore.Http.HttpContext) =
    match ctx.Items.TryGetValue "CsrfToken" with
    | true, (:? string as token) -> token
    | _ -> ""

/// Renders a broker's overview, with an optional banner above it.
let private renderPage (ctx: Microsoft.AspNetCore.Http.HttpContext) (target: AccountId) (banner: XmlNode option) (fieldErrors: (string * string) list) =
    let database = ctx.GetService<AppDatabase>()
    let overview = Overview.read (Connection.readDatabase database.Connection) target
    let entryForm = Api.ManualEntry.form target (csrfToken ctx) fieldErrors
    Views.Broker.brokerPage (csrfToken ctx) overview banner entryForm

/// Imports the uploaded export for one broker and renders its page with the outcome.
let importHandler: string -> HttpHandler =
    fun rawName ->
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        task {
            match AccountId.parse rawName with
            | Error _ -> return! RequestErrors.NOT_FOUND "Broker not found" next ctx
            | Ok target ->
                let database = ctx.GetService<AppDatabase>()
                let! form = ctx.Request.ReadFormAsync()

                let outcome =
                    match Api.Import.readFile form with
                    | Error errors -> Error errors
                    | Ok text -> SavingsTracker.Avanza.Import.Import.parse database.Bus database.Connection target text

                let brokerExists =
                    Overview.list (Connection.readDatabase database.Connection)
                    |> List.exists (fun broker -> broker.Broker = target)

                return! htmlView (renderPage ctx target (Some(Views.Banner.importOutcome brokerExists outcome)) []) next ctx
        }

/// Shows one broker's overview. A name that cannot be parsed is a missing page, not a new broker.
let brokerPageHandler: string -> HttpHandler =
    fun rawName ->
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        match AccountId.parse rawName with
        | Error _ -> RequestErrors.NOT_FOUND "Broker not found" next ctx
        | Ok opened -> htmlView (renderPage ctx opened None []) next ctx

/// Lists every broker that has activity.
let brokersHandler: HttpHandler =
    fun next ctx ->
        let database = ctx.GetService<AppDatabase>()
        let brokers = Overview.list (Connection.readDatabase database.Connection)
        htmlView (Views.Brokers.brokersPage brokers None) next ctx

/// Opens the broker named in the query string, or explains why the name cannot be opened.
let newBrokerHandler: HttpHandler =
    fun next ctx ->
        let requested = ctx.TryGetQueryStringValue "new" |> Option.defaultValue ""

        match AccountId.parse requested with
        | Ok opened -> redirectTo false (sprintf "/brokers/%s" (Uri.EscapeDataString(AccountId.value opened))) next ctx
        | Error _ ->
            let database = ctx.GetService<AppDatabase>()
            let brokers = Overview.list (Connection.readDatabase database.Connection)
            htmlView (Views.Brokers.brokersPage brokers (Some "Enter a broker name.")) next ctx

/// The route that addresses one broker by the name in its single path segment.
let private brokerRoute: PrintfFormat<string -> HttpHandler, unit, string, HttpHandler, string> = "/brokers/%s"

/// The route that addresses one broker's transaction log.
let private transactionsRoute: PrintfFormat<string -> HttpHandler, unit, string, HttpHandler, string> = "/brokers/%s/transactions"

/// Records a manual transaction for one broker and re-renders its page with the outcome.
let manualEntryHandler (rawName: string) : HttpHandler =
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        task {
            match AccountId.parse rawName with
            | Error _ -> return! RequestErrors.NOT_FOUND "Broker not found" next ctx
            | Ok target ->
                let database = ctx.GetService<AppDatabase>()

                match! ctx.TryBindFormAsync<Api.TransactionForm>() with
                | Error reason ->
                    return! htmlView (renderPage ctx target (Some(Views.Banner.success reason)) [ "kind", reason ]) next ctx
                | Ok posted ->
                    match Api.TransactionForm.toTransaction posted with
                    | Error fieldErrors ->
                        return! htmlView (renderPage ctx target None fieldErrors) next ctx
                    | Ok transaction ->
                        match Api.ManualEntry.store database target transaction with
                        | Ok _ ->
                            return! htmlView (renderPage ctx target (Some(Views.Banner.success "Transaction added.")) []) next ctx
                        | Error message ->
                            return! htmlView (renderPage ctx target (Some(Views.Banner.success message)) []) next ctx
        }

/// Shows a broker's transaction log. The log route is matched before the broker route, because a
/// broker name cannot contain a slash but the log path has one.
let transactionsHandler (rawName: string) : HttpHandler =
    fun (next: HttpFunc) (ctx: Microsoft.AspNetCore.Http.HttpContext) ->
        match AccountId.parse rawName with
        | Error _ -> RequestErrors.NOT_FOUND "Broker not found" next ctx
        | Ok target ->
            let database = ctx.GetService<AppDatabase>()
            let version, transactions = SavingsTracker.Broker.Transactions.read (Connection.readDatabase database.Connection) target
            htmlView (Views.Transactions.transactionsPage target version transactions) next ctx

/// The route that imports an export into one broker.
let private importRoute: PrintfFormat<string -> HttpHandler, unit, string, HttpHandler, string> = "/brokers/%s/import"

/// The application's Giraffe pipeline. Public so the test project can host it in process.
let webApp: HttpHandler =
    choose [
        route "/" >=> brokersHandler
        GET >=> route "/brokers" >=> newBrokerHandler
        GET >=> routef transactionsRoute transactionsHandler
        GET >=> routef brokerRoute (fun (rawName: string) -> Csrf.generateCsrfToken >=> brokerPageHandler rawName)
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

    if isPost && System.Text.RegularExpressions.Regex.IsMatch(path, "^/brokers/[^/]+/import$") then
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
    elif isPost && System.Text.RegularExpressions.Regex.IsMatch(path, "^/brokers/[^/]+/transactions$") then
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

/// Registers the services the request pipeline reads.
let configureServices (services: IServiceCollection) (database: AppDatabase) =
    services.AddSingleton database |> ignore

    services.AddRateLimiter(fun options ->
        options.RejectionStatusCode <- Microsoft.AspNetCore.Http.StatusCodes.Status429TooManyRequests

        options.GlobalLimiter <-
            System.Threading.RateLimiting.PartitionedRateLimiter.Create<Microsoft.AspNetCore.Http.HttpContext, string>(fun ctx ->
                limiterFor ctx))
    |> ignore

/// Configures the ASP.NET Core pipeline around webApp.
let configureApp (app: IApplicationBuilder) =
    app.UseStaticFiles().UseRateLimiter().UseGiraffe webApp |> ignore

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
        Overview.update database written.AccountId written.Transactions)

    let work = connection.beginTransaction ()
    work.Database.execute (Transactions.schemaScript, []) |> ignore
    work.Database.execute (Overview.schemaScript, []) |> ignore
    work.commit ()

    AppDatabase(connection, bus)

[<EntryPoint>]
let main args =
    let builder = WebApplication.CreateBuilder args
    let database = openDatabase (databasePath builder)

    configureServices builder.Services database
    builder.Services.AddAntiforgery() |> ignore

    let app = builder.Build()

    configureApp app

    app.Run()

    0
