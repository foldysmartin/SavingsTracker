module SavingsTracker.Web.Program

open System
open System.IO
open Microsoft.AspNetCore.Builder
open Microsoft.AspNetCore.Hosting
open Microsoft.Extensions.DependencyInjection
open Giraffe
open Giraffe.ViewEngine
open SavingsTracker.Broker
open SavingsTracker.InMemoryBus
open SavingsTracker.Persistence
open SavingsTracker.Shared

/// The broker the single-broker home page shows, until the page is broker-scoped.
let brokerId =
    BrokerId.parse "Avanza" |> Result.defaultWith (fun reason -> failwith reason)

/// The antiforgery token a page renders, taken from the items Csrf.generateCsrfToken fills.
let private csrfToken (ctx: Microsoft.AspNetCore.Http.HttpContext) =
    match ctx.Items.TryGetValue "CsrfToken" with
    | true, (:? string as token) -> token
    | _ -> ""

/// Renders the stored overview for that broker, with an optional banner above the form.
let private renderPage (ctx: Microsoft.AspNetCore.Http.HttpContext) (banner: XmlNode option) =
    let database = ctx.GetService<AppDatabase>()
    let overview = Overview.read (Connection.readDatabase database.Connection) brokerId
    Views.Home.homePage (csrfToken ctx) banner overview

/// Shows the overview and the import form.
let homeHandler: HttpHandler =
    fun next ctx ->
        htmlView (renderPage ctx None) next ctx

/// Imports the uploaded export and renders the page with the outcome.
let importHandler: HttpHandler =
    fun next ctx ->
        task {
            let database = ctx.GetService<AppDatabase>()
            let! form = ctx.Request.ReadFormAsync()

            let outcome =
                match Api.Import.readFile form with
                | Error errors -> Error errors
                | Ok text -> SavingsTracker.Avanza.Import.Import.parse database.Bus database.Connection brokerId text

            return! htmlView (renderPage ctx (Some(Views.Banner.importOutcome outcome))) next ctx
        }

/// The application's Giraffe pipeline. Public so the test project can host it in process.
let webApp: HttpHandler =
    choose [
        route "/" >=> Csrf.generateCsrfToken >=> homeHandler
        POST >=> route "/import" >=> Csrf.validateCsrfToken >=> Csrf.generateCsrfToken >=> importHandler
    ]

/// Registers the services the request pipeline reads.
let configureServices (services: IServiceCollection) (database: AppDatabase) =
    services.AddSingleton database |> ignore

/// Configures the ASP.NET Core pipeline around webApp.
let configureApp (app: IApplicationBuilder) =
    app.UseStaticFiles().UseGiraffe webApp |> ignore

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
        Overview.update database written.BrokerId written.Transactions)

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
