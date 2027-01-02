namespace SavingsTracker.Tests

open System
open System.Globalization
open System.Net
open System.Net.Http
open System.Security.Cryptography
open System.Text.RegularExpressions
open System.Threading
open System.Threading.Tasks
open global.Xunit
open Microsoft.AspNetCore.Authentication.Cookies
open Microsoft.AspNetCore.Builder
open Microsoft.AspNetCore.Hosting
open Microsoft.AspNetCore.TestHost
open Microsoft.Extensions.Configuration
open Microsoft.Extensions.DependencyInjection
open Microsoft.Extensions.Logging
open TickSpec
open WireMock.Server
open WireMock.RequestBuilders
open WireMock.ResponseBuilders
open SavingsTracker.Persistence
open SavingsTracker.Savings
open SavingsTracker.Accounts
open SavingsTracker.Shared
open SavingsTracker.Web

/// Forwards cookies between requests. TestServer keeps no cookie jar, so without this the
/// antiforgery cookie would be lost between a GET and the POST that follows it.
type private CookieHandler(inner: HttpMessageHandler, startingCookies: CookieContainer) =
    inherit DelegatingHandler(inner)

    let mutable jar = startingCookies

    member _.Cookies = jar

    /// Drops every cookie, as a browser does when its site data is cleared.
    member _.Forget() = jar <- CookieContainer()

    override this.SendAsync(request: HttpRequestMessage, cancellationToken: CancellationToken) =
        let uri = request.RequestUri

        let header =
            match uri with
            | null -> ""
            | address -> jar.GetCookieHeader address

        if not (String.IsNullOrEmpty header) then
            request.Headers.TryAddWithoutValidation("Cookie", header) |> ignore

        let sending = base.SendAsync(request, cancellationToken)

        sending.ContinueWith(
            fun (finished: Task<HttpResponseMessage>) ->
                let response = finished.Result

                match uri with
                | null -> ()
                | address ->
                    match response.Headers.TryGetValues "Set-Cookie" with
                    | true, values ->
                        for value in values do
                            jar.SetCookies(address, value)
                    | false, _ -> ()

                response
        )

/// The ECB daily feed the test host answers with. It carries one supported quote the tracker does
/// not read and the four it does, so a stub can prove unsupported codes are ignored.
module private Feed =
    let eurofxref: string =
        """<?xml version="1.0" encoding="UTF-8"?>
<gesmes:Envelope xmlns:gesmes="http://www.gesmes.org/xml/2002-08-01" xmlns="http://www.ecb.int/vocabulary/2002-08-01/eurofxref">
  <gesmes:subject>Reference rates</gesmes:subject>
  <gesmes:Sender>
    <gesmes:name>European Central Bank</gesmes:name>
  </gesmes:Sender>
  <Cube>
    <Cube time="2026-11-27">
      <Cube currency="USD" rate="1.0850"/>
      <Cube currency="SEK" rate="11.5000"/>
      <Cube currency="GBP" rate="0.8500"/>
      <Cube currency="EUR" rate="1.0"/>
      <Cube currency="JPY" rate="160.00"/>
    </Cube>
  </Cube>
</gesmes:Envelope>"""

/// One entry the application logged: its level, its message, the values the message was filled with and
/// the exception it carried, if any.
type LogEntry =
    {
        Level: LogLevel
        Message: string
        Properties: Map<string, string>
        Error: exn option
    }

/// Writes every entry it receives into a shared queue.
type private CapturingLogger(entries: Collections.Concurrent.ConcurrentQueue<LogEntry>) =
    interface ILogger with
        member _.BeginScope<'state when 'state: not null>(_: 'state) : IDisposable | null = null

        member _.IsEnabled(_: LogLevel) = true

        member _.Log<'state>(level: LogLevel, _: EventId, state: 'state, error: exn | null, formatter: Func<'state, exn | null, string>) =
            let properties =
                match box state with
                | :? seq<Collections.Generic.KeyValuePair<string, obj>> as values ->
                    values |> Seq.map (fun value -> value.Key, string value.Value) |> Map.ofSeq
                | _ -> Map.empty

            entries.Enqueue
                {
                    Level = level
                    Message = formatter.Invoke(state, error)
                    Properties = properties
                    Error = Option.ofObj error
                }

/// Keeps what the application logs, so a scenario can check that a failure was reported.
type private CapturingLoggerProvider() =
    let entries = Collections.Concurrent.ConcurrentQueue<LogEntry>()

    member _.Entries = List.ofSeq entries

    interface ILoggerProvider with
        member _.CreateLogger(_: string) = CapturingLogger entries :> ILogger

        member _.Dispose() = ()

/// The system clock moved ahead by the days a scenario has let pass.
type private ShiftedClock() =
    inherit TimeProvider()

    let mutable days = 0
    let mutable broken = false

    member _.Advance(count: int) = days <- days + count

    /// Makes every later read of the time throw.
    member _.Break() = broken <- true

    override _.GetUtcNow() =
        if broken then
            failwith "The clock failed."

        TimeProvider.System.GetUtcNow().AddDays(float days)

/// The made-up credentials the test host is configured with.
module TestCredentials =
    let username = "test-saver"
    let password = "correct horse battery"

    /// The password's hash, precomputed with the script in README.md.
    let passwordHash = "AQAAAAIAAYagAAAAEJLPqQZpp61vWChOklZsaJ0y8Nn1qj7/RV6Ur/xZk3YXkDwDd9sbr5Po2aSluuo8sg=="

    let private authenticatorKey = "savings-test-key-001"

    /// The authenticator key in Base32.
    let authenticatorSecret = "ONQXM2LOM5ZS25DFON2C223FPEWTAMBR"

    /// The code an authenticator app shows the given number of 30-second steps after a time (RFC 6238).
    let codeAt (time: DateTimeOffset) (stepsLater: int64) : string =
        let step = time.ToUnixTimeSeconds() / 30L + stepsLater
        let counter = BitConverter.GetBytes(IPAddress.HostToNetworkOrder step)
        let hash = HMACSHA1.HashData(Text.Encoding.ASCII.GetBytes authenticatorKey, counter)
        let offset = int hash[19] &&& 0xF
        let number = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(hash, offset)) &&& Int32.MaxValue
        (number % 1_000_000).ToString "D6"

/// How a fixture's visitor starts out.
type StartingSession =
    /// Signed in through the login form. The login reads the system clock instead of the scenario's,
    /// so that a scenario whose clock fails still reaches the page it tests.
    | SignedIn
    /// Without a login. The login reads the scenario's clock, as every other part of the app does.
    | SignedOut

/// Builds the web application in process over the given database. ``dataFolder`` is where the app keeps the
/// files it stores beside its database. ``changedSettings`` replace or add to the fixture's own settings,
/// and ``startingCookies`` are what the visitor's browser holds.
type WebFixture
    private
    (
        session: StartingSession,
        tracker: TrackerDatabase,
        dataFolder: string,
        changedSettings: (string * string) list,
        startingCookies: CookieContainer
    ) =
    do IO.Directory.CreateDirectory dataFolder |> ignore

    /// A stub the app fetches the ECB feed from. It answers GET any path with the canned feed, so
    /// no scenario reaches the real network.
    let stub = WireMockServer.Start()

    do
        stub.Given(Request.Create().UsingGet()).RespondWith(Response.Create().WithStatusCode(200).WithBody(Feed.eurofxref: string))
        |> ignore

    let securities = SecuritiesStub()

    /// The clock the app reads, which a scenario can move ahead.
    let clock = ShiftedClock()

    let logs = new CapturingLoggerProvider()

    let application =
        let builder =
            WebApplication.CreateBuilder(
                WebApplicationOptions(
                    EnvironmentName = "Development",
                    WebRootPath = IO.Path.Combine(__SOURCE_DIRECTORY__, "../../../src/SavingsTracker.Web/wwwroot")
                )
            )

        builder.Logging.AddProvider logs |> ignore

        let settings = Collections.Generic.Dictionary<string, string>()

        settings.["Rates:Url"] <-
            stub.Url |> Option.ofObj |> Option.defaultWith (fun () -> failwith "The rate-feed stub has no URL.")

        settings.["Securities:OpenFigiUrl"] <- securities.Url
        settings.["Securities:YahooUrl"] <- securities.Url
        // The database is already open, so this only sets the folder of the files beside it.
        settings.["Storage:DatabasePath"] <- IO.Path.Combine(dataFolder, "savingstracker.db")
        settings.["Authentication:Username"] <- TestCredentials.username
        settings.["Authentication:PasswordHash"] <- TestCredentials.passwordHash

        for key, value in changedSettings do
            settings.[key] <- value

        builder.Configuration.AddInMemoryCollection(settings) |> ignore

        builder.WebHost.UseTestServer() |> ignore

        let login =
            Api.Login.loadSettings builder.Configuration builder.Environment
            |> Result.defaultWith (fun problems -> failwithf "The login settings are unusable: %A" problems)

        Program.configureServices builder.Services tracker.Connection tracker.Bus login
        builder.Services.AddSingleton<TimeProvider>(clock) |> ignore

        match session with
        | SignedIn ->
            builder.Services.Configure<CookieAuthenticationOptions>(
                CookieAuthenticationDefaults.AuthenticationScheme,
                fun (options: CookieAuthenticationOptions) -> options.TimeProvider <- TimeProvider.System
            )
            |> ignore
        | SignedOut -> ()

        builder.Services.AddAntiforgery() |> ignore

        let app = builder.Build()
        Program.configureApp app
        app.StartAsync().GetAwaiter().GetResult() |> ignore
        app

    /// Stops the app, which delivers messages while it runs. Later calls do nothing.
    let stopped =
        lazy
            (application.StopAsync().GetAwaiter().GetResult()
             application.DisposeAsync().AsTask().GetAwaiter().GetResult())

    let cookieHandler = new CookieHandler(application.GetTestServer().CreateHandler(), startingCookies)

    let client =
        let client = new HttpClient(cookieHandler)
        client.BaseAddress <- Uri "http://localhost/"
        client.Timeout <- TimeSpan.FromSeconds 30.0
        client

    let tokenOf (html: string) =
        let matched = Regex.Match(html, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")

        if matched.Success then
            matched.Groups.[1].Value
        else
            failwithf "The page carries no antiforgery token. It rendered: %s" (html.Substring(0, min 400 html.Length))

    let postForm (path: string) (fields: (string * string) list) : Task<HttpResponseMessage> =
        task {
            use content = new FormUrlEncodedContent(fields |> List.map (fun (name, value) -> Collections.Generic.KeyValuePair(name, value)))
            return! client.PostAsync(path, content)
        }

    let postFile (path: string) (fieldName: string) (fileName: string) (text: string) (fields: (string * string) list) : Task<HttpResponseMessage> =
        task {
            use content = new MultipartFormDataContent()

            for (name, value) in fields do
                content.Add(new StringContent(value), name)

            content.Add(new StringContent(text), fieldName, fileName)
            return! client.PostAsync(path, content)
        }

    /// Submits the login form with the configured credentials.
    let signIn () =
        task {
            let! page = client.GetStringAsync "/login"

            let! response =
                postForm "/login" [
                    "__RequestVerificationToken", tokenOf page
                    "username", TestCredentials.username
                    "password", TestCredentials.password
                ]

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode)
        }
        |> _.GetAwaiter().GetResult()

    do
        match session with
        | SignedIn -> signIn ()
        | SignedOut -> ()

    let mutable lastPage = ""
    let mutable lastStatus = 0

    /// The path of the last page when it was opened, or None when it came back from a form.
    let mutable openedPath: string option = None

    let openPage (path: string) =
        let response = client.GetAsync(path).Result
        lastStatus <- int response.StatusCode
        lastPage <- response.Content.ReadAsStringAsync().Result
        openedPath <- Some path

    /// Uses a data folder of its own, so the login's files are not shared with other scenarios.
    new(session: StartingSession, tracker: TrackerDatabase) =
        let dataFolder =
            IO.Path.Combine(IO.Path.GetTempPath(), sprintf "savingstracker-web-%s" (Guid.NewGuid().ToString "N"))

        new WebFixture(session, tracker, dataFolder, [], CookieContainer())

    /// The app stopped and started again over the same database and data folder, visited by the same browser.
    /// It keeps its settings except the changed ones.
    member _.Restarted(newlyChangedSettings: (string * string) list) =
        stopped.Force()
        new WebFixture(SignedOut, tracker, dataFolder, changedSettings @ newlyChangedSettings, cookieHandler.Cookies)

    /// The folder that holds the files the app keeps beside its database.
    member _.DataFolder = dataFolder

    /// Signs in through the login form with the configured credentials.
    member _.SignIn() = signIn ()

    /// Drops the visitor's cookies, which ends the login in that browser.
    member _.ForgetCookies() = cookieHandler.Forget()

    member _.Connection = tracker.Connection

    member _.Bus = tracker.Bus

    /// The read surface scenarios read the stored state through.
    member _.ReadDatabase: Query = Connection.readDatabase tracker.Connection

    /// What the application has logged so far.
    member _.Logged = logs.Entries

    /// The number of requests the rate-feed stub has received, so a scenario can prove a refresh
    /// did not reach the network.
    member _.StubRequestCount = stub.LogEntries.Count

    /// Replaces the stub's response with a 500, so a scenario can drive the fetch-failure path.
    member _.StubFailure() =
        stub.ResetMappings()
        stub.Given(Request.Create().UsingGet()).RespondWith(Response.Create().WithStatusCode(500))
        |> ignore

    /// Replaces the stub's response with a body no rate can be read from.
    member _.StubGarbage() =
        stub.ResetMappings()
        stub.Given(Request.Create().UsingGet()).RespondWith(Response.Create().WithStatusCode(200).WithBody("not a feed"))
        |> ignore

    /// Replaces the stub's response with the canned feed quoting the currency at the given rate.
    member _.StubRate(currency: string, rate: string) =
        let feed =
            Regex.Replace(Feed.eurofxref, sprintf "currency=\"%s\" rate=\"[^\"]*\"" currency, sprintf "currency=\"%s\" rate=\"%s\"" currency rate)

        stub.ResetMappings()
        stub.Given(Request.Create().UsingGet()).RespondWith(Response.Create().WithStatusCode(200).WithBody(feed))
        |> ignore

    /// Makes the app's clock throw whenever it is read.
    member _.BreakClock() = clock.Break()

    /// The time the app's clock shows.
    member _.Now = clock.GetUtcNow()

    /// Moves the app's clock ahead.
    member _.AdvanceDays(count: int) = clock.Advance count

    /// The stand-in for the services securities are looked up in.
    member _.Securities = securities

    /// Stores the security, which a transaction naming it depends on.
    member _.Resolve(isin: Isin) =
        let sources = SecurityServices.sourcesAt securities.Url

        match SavingsTracker.Securities.Securities.resolve sources tracker.Bus tracker.Connection isin with
        | Ok _ -> ()
        | Error error -> failwithf "The security could not be resolved: %A" error

    /// The page the visitor sees. A page set here came back from a form.
    member _.LastPage
        with get () = lastPage
        and set value =
            lastPage <- value
            openedPath <- None

    member _.LastStatus
        with get () = lastStatus
        and set value = lastStatus <- value

    /// Opens a page as the visitor does, so it becomes the last page.
    member _.Open(path: string) = openPage path

    /// Checks the last page. The overview and the allocations may follow a save later than the page was
    /// rendered, so a page the visitor opened is reloaded until the check passes. A form's response is
    /// checked as it came back.
    member _.CheckPage(check: string -> unit) =
        match openedPath with
        | None -> check lastPage
        | Some path ->
            Waiting.eventually (fun () ->
                try
                    check lastPage
                with _ ->
                    openPage path
                    reraise ())

    /// Fetches a path without following redirects and returns the whole response.
    member _.GetForResponse(path: string) : Task<HttpResponseMessage> = client.GetAsync path

    /// Posts a form and returns the whole response.
    member _.PostForResponse(path: string, fields: (string * string) list) : Task<HttpResponseMessage> = postForm path fields

    /// Posts a multipart form carrying one file and returns the whole response.
    member _.PostFileForResponse(path: string, fieldName: string, fileName: string, text: string, fields: (string * string) list) : Task<HttpResponseMessage> =
        postFile path fieldName fileName text fields

    /// Fetches a path and returns the status and body.
    member _.Get(path: string) =
        task {
            let! response = client.GetAsync path
            let! html = response.Content.ReadAsStringAsync()
            return int response.StatusCode, html
        }

    /// Posts a form and returns the status and body. Redirects are not followed, so the caller
    /// sees the POST's own response.
    member _.PostForm(path: string, fields: (string * string) list) =
        task {
            let! response = postForm path fields
            let! html = response.Content.ReadAsStringAsync()
            return int response.StatusCode, html
        }

    /// Posts a multipart form carrying one file and returns the status and body.
    member _.PostFile(path: string, fieldName: string, fileName: string, text: string, fields: (string * string) list) =
        task {
            let! response = postFile path fieldName fileName text fields
            let! html = response.Content.ReadAsStringAsync()
            return int response.StatusCode, html
        }

    /// The account version the cash form on the given page posts, as a field to post. Empty for a page
    /// without that form.
    member _.VersionField(html: string) : (string * string) list =
        let matched = Regex.Match(html, "name=\"version\" value=\"([^\"]*)\"")
        if matched.Success then [ "version", matched.Groups.[1].Value ] else []

    /// The antiforgery token the given page carries, or a failure when it has none.
    member _.TokenOf(html: string) = tokenOf html

    interface IDisposable with
        member _.Dispose() = stopped.Force()

/// Steps for the web features. TickSpec builds this once per scenario, so each scenario gets a
/// fresh application. It runs on the shared database unless the scenario starts by asking for its own.
type TestHostSteps(scenario: ScenarioDatabase) =
    let names = AccountNames()

    /// The app, started by the first step that needs it, so an earlier step can choose the database.
    let web = lazy (scenario.StoppingAtEnd(new WebFixture(SignedIn, scenario.Tracker)))

    /// The app, for a step that would change the results of other tests on the shared database.
    let isolatedWeb () =
        scenario.RequireOwn()
        web.Value

    let mutable accountId = names.AccountOf "Account Steps"

    /// The path of an account's page, or of a page below it. A blank name gives a path without a name.
    let accountPath (name: string) = AccountPages.addressFor (names.Typed name)

    let openPage (path: string) =
        web.Value.Open path
        Assert.Equal(200, web.Value.LastStatus)

    let money (text: string) =
        Money.parse SEK text |> Result.defaultWith (fun reason -> failwith reason)

    let dateOf (text: string) =
        DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture)

    let categoryOf (text: string) =
        match text with
        | "Cash" -> SavingsTracker.Securities.Category.Cash
        | "Bonds" -> SavingsTracker.Securities.Category.Bonds
        | "Stocks" -> SavingsTracker.Securities.Category.Stocks
        | "Gold" -> SavingsTracker.Securities.Category.Gold
        | "Cta" -> SavingsTracker.Securities.Category.Cta
        | other -> failwithf "Unknown category %s" other

    let mutable accountCreated = false

    /// The text of every part of the HTML the pattern's first group captures.
    let textsOf (pattern: string) (html: string) : string list =
        [
            for matched in Regex.Matches(html, pattern, RegexOptions.Singleline) ->
                WebUtility.HtmlDecode(Regex.Replace(matched.Groups.[1].Value, "<[^>]+>", ""))
        ]

    /// The text of each cell in each row of the table.
    let rowsOf (table: string) : string list list =
        [ for matched in Regex.Matches(table, "<tr[^>]*>(.*?)</tr>", RegexOptions.Singleline) -> matched.Groups.[1].Value ]
        |> List.map (textsOf "<td[^>]*>(.*?)</td>")

    /// The page's table with this id.
    let tableOf (id: string) (page: string) : string =
        let table = Regex.Match(page, sprintf "<table[^>]*id=\"%s\"[^>]*>.*?</table>" id, RegexOptions.Singleline)
        Assert.True(table.Success, sprintf "The page has no table %s: %s" id page)
        table.Value

    /// Posts an export to an account, which stores the securities it names.
    let importFile (address: string) (export: string) (token: string) : int * string =
        (web.Value.PostFile(address + "/import", "file", "export.csv", export, [ "__RequestVerificationToken", token ])).Result

    /// Compares on the text the browser shows, so HTML-encoded characters still match.
    let assertPageContains (text: string) =
        web.Value.CheckPage(fun page -> Assert.Contains(names.InText text, WebUtility.HtmlDecode page))

    /// The target allocation form's fields for a target such as "60 / 20 / 10 / 0 / blank".
    let targetFields (target: string) : (string * string) list =
        target.Split " / "
        |> List.ofArray
        |> List.map (fun text -> if text = "blank" then "" else text)
        |> List.zip [ "stocks"; "bonds"; "gold"; "cta"; "cash" ]

    /// An account page opened earlier in the scenario, which later changes do not reach.
    let mutable pageLeftOpen = ""

    let ensureAccount () =
        if not accountCreated then
            let work = web.Value.Connection.beginTransaction ()
            match Transactions.create web.Value.Bus.send work.Database accountId SEK with
            | Ok() ->
                work.commit ()
                accountCreated <- true
                OverviewReading.waitFor web.Value.ReadDatabase accountId
            | Error error ->
                work.rollback ()
                failwithf "The account could not be created: %A" error

    let apply (transactions: Transaction list) =
        ensureAccount ()

        for transaction in transactions do
            match transaction with
            | Buy(isin, _, _, _, _, _)
            | Sell(isin, _, _, _, _, _)
            | Dividend(isin, _, _, _, _, _) -> web.Value.Resolve isin
            | _ -> ()

        let work = web.Value.Connection.beginTransaction ()

        match Transactions.apply web.Value.Bus.send work.Database accountId transactions with
        | Ok _ ->
            work.commit ()
            OverviewReading.waitFor web.Value.ReadDatabase accountId
        | Error error ->
            work.rollback ()
            failwithf "The transactions could not be applied: %A" error

    /// Posts the home page's create form to path and returns the response status.
    [<When("I create a savings account named \"([^\"]+)\"")>]
    member this.WhenICreateASavingsAccount(name: string) = this.CreateAccountAt("/savings", name, "SEK")

    [<When("I create a (savings|current) account named \"([^\"]*)\" for the user \"(.*)\"")>]
    member this.WhenICreateAnAccountForTheUser(kind: string, name: string, user: string) =
        this.CreateAccountAt("/" + kind, sprintf "%s / %s" user name, "SEK")

    member private this.CreateAccountAt(path: string, name: string, currency: string) =
        let _, page = (web.Value.Get "/").Result
        let token = web.Value.TokenOf page
        let user, account = names.Typed name
        let fields = [ "__RequestVerificationToken", token; "user", user; "name", account; "currency", currency ]
        let status, html = (web.Value.PostForm(path, fields)).Result
        web.Value.LastStatus <- status
        web.Value.LastPage <- html

    [<When("I create a current account named \"([^\"]+)\"")>]
    member this.WhenICreateACurrentAccount(name: string) = this.CreateAccountAt("/current", name, "SEK")

    [<When("I create a savings account in the currency \"([^\"]+)\" named \"([^\"]+)\"")>]
    member this.WhenICreateASavingsAccountIn(currency: string, name: string) =
        this.CreateAccountAt("/savings", name, currency)

    [<When("I create a current account in the currency \"([^\"]+)\" named \"([^\"]+)\"")>]
    member this.WhenICreateACurrentAccountIn(currency: string, name: string) =
        this.CreateAccountAt("/current", name, currency)

    /// Adds a subscriber that fails after the ones the app has. Messages sent earlier are delivered first,
    /// so that only later ones fail.
    member private _.AddFailingSubscriber<'message>() =
        MessageQueue.waitUntilHandled (isolatedWeb().Connection)
        web.Value.Bus.subscribe<'message, string> (fun _ _ -> Error "The subscriber failed.")

    [<Given("a subscriber of (.+) fails")>]
    member this.GivenASubscriberFails(messages: string) =
        match messages with
        | "created savings accounts" -> this.AddFailingSubscriber<SavingsAccountCreated>()
        | "created current accounts" -> this.AddFailingSubscriber<CurrentAccountCreated>()
        | "written transactions" -> this.AddFailingSubscriber<TransactionsWritten>()
        | "cash updates" -> this.AddFailingSubscriber<CashUpdate>()
        | "price updates" -> this.AddFailingSubscriber<SavingsTracker.Securities.PriceUpdated>()
        | "security categories" -> this.AddFailingSubscriber<SavingsTracker.Securities.SecurityCategorised>()
        | "refreshed exchange rates" -> this.AddFailingSubscriber<SavingsTracker.Rates.ExchangeRatesRefreshed>()
        | other -> failwithf "Unknown messages %s" other

    [<Then("only the (\\w+) message is set aside")>]
    member _.ThenTheMessageIsSetAside(messageType: string) =
        let connection = isolatedWeb().Connection
        MessageQueue.waitUntilHandled connection
        Assert.Equal<string list>([ messageType ], MessageQueue.typesSetAside connection)
        Assert.Contains("The subscriber failed.", Assert.Single(MessageQueue.errors connection))

    [<Given("no (\\w+) message can be stored")>]
    member _.GivenNoMessageCanBeStored(messageType: string) =
        StorageFault.refuseMessages (isolatedWeb().Connection) messageType

    [<Given("the database cannot write (.+)")>]
    member _.GivenTheDatabaseCannotWrite(records: string) =
        let statement =
            match records with
            | "current accounts" -> "insert on ca_cash"
            | "cash" -> "update on ca_cash"
            | "emergency cash" -> "insert on ec_emergency_cash"
            | "target allocation" -> "insert on ta_target"
            | "savings accounts"
            | "transactions" -> "insert on tx_transaction"
            | "prices" -> "insert on se_price"
            | "categories" -> "update on se_security"
            | "exchange rates" -> "insert on er_snapshot"
            | other -> failwithf "Unknown records %s" other

        StorageFault.breakWrites (isolatedWeb().Connection) statement

    [<Given("the database cannot commit")>]
    member _.GivenTheDatabaseCannotCommit() = StorageFault.breakCommits (isolatedWeb().Connection)

    [<When("the exchange rates are lost")>]
    member _.WhenTheExchangeRatesAreLost() =
        let work = isolatedWeb().Connection.beginTransaction ()
        work.Database.execute ("drop table er_snapshot", []) |> ignore
        work.commit ()

    [<When("the database works again")>]
    member _.WhenTheDatabaseWorksAgain() = StorageFault.repair (isolatedWeb().Connection)

    /// Commits a deposit together with the loss of the message table, so that the delivery stops with an
    /// error before it can deliver the deposit. The table is restored once that error is logged.
    [<When("the delivery of messages breaks down after a deposit of ([\\d.]+) and is repaired")>]
    member _.WhenTheDeliveryBreaksDown(amount: string) =
        let connection = isolatedWeb().Connection
        let work = connection.beginTransaction ()

        match Transactions.apply web.Value.Bus.send work.Database accountId [ Deposit(DateOnly(2025, 9, 1), money amount) ] with
        | Ok _ -> work.Database.execute ("alter table mq_message rename to mq_lost", []) |> ignore
        | Error error -> failwithf "The deposit could not be applied: %A" error

        work.commit ()

        Waiting.until "the failed delivery is logged" (fun () ->
            web.Value.Logged
            |> List.exists (fun entry -> entry.Level = LogLevel.Error && entry.Message.Contains "The delivery of messages stopped."))

        let repair = connection.beginTransaction ()
        repair.Database.execute ("alter table mq_lost rename to mq_message", []) |> ignore
        repair.commit ()
        // The delivery starts again after a second, which is longer than a step usually waits.
        MessageQueue.waitUntilHandled connection

    /// The overview kept no versions once, and still has none for accounts not changed since.
    [<Given("the overview holds no version of \"([^\"]+)\"")>]
    member _.GivenTheOverviewHoldsNoVersion(name: string) =
        let account = names.AccountOf name
        OverviewReading.waitFor web.Value.ReadDatabase account
        let work = web.Value.Connection.beginTransaction ()
        work.Database.execute ("delete from ov_version where user_name = @user and account_name = @account", TestAccount.parameters account) |> ignore
        work.commit ()

    /// Reads without waiting: a refused creation commits nothing, so there is no version to wait for.
    [<Then("the account \"([^\"]+)\" is not stored")>]
    member _.ThenTheAccountIsNotStored(name: string) =
        Assert.Equal(None, OverviewReading.storedVersion web.Value.ReadDatabase (names.AccountOf name))

    [<Then("the account \"([^\"]+)\" is stored")>]
    member _.ThenTheAccountIsStored(name: string) =
        Assert.Equal(Some 1, OverviewReading.storedVersion web.Value.ReadDatabase (names.AccountOf name))

    /// The version the module that owns the account has stored.
    [<Then("the web account \"([^\"]+)\" has the version (\\d+)")>]
    member _.ThenTheWebAccountHasTheVersion(name: string, version: int) =
        Assert.Equal(Some version, OverviewReading.storedVersion web.Value.ReadDatabase (names.AccountOf name))

    /// The cash as the current accounts store it, which the overview may not have followed.
    [<Then("the stored cash of \"([^\"]+)\" is ([\\d.]+)")>]
    member _.ThenTheStoredCashIs(name: string, amount: string) =
        let stored =
            web.Value.ReadDatabase.querySingle (
                "select amount from ca_cash where user_name = @user and account_name = @account",
                TestAccount.parameters (names.AccountOf name)
            )
            |> Option.map (fun row -> decimal (unbox<int64> row.["amount"]) / 100m)

        Assert.Equal(Some(Decimal.Parse(amount, CultureInfo.InvariantCulture)), stored)

    [<Given("a current account named \"([^\"]+)\"")>]
    member this.GivenACurrentAccountNamed(name: string) =
        accountId <- names.AccountOf name
        this.CreateAccountAt("/current", name, "SEK")

    /// The account's page as it is now; empty for an account that was never created.
    member private _.AccountPage(name: string) : string =
        OverviewReading.waitFor web.Value.ReadDatabase (names.AccountOf name)
        web.Value.Get(accountPath name).Result |> snd

    member private _.PostCash(name: string, amount: string, version: (string * string) list) =
        let _, page = (web.Value.Get "/").Result
        let fields = [ "__RequestVerificationToken", web.Value.TokenOf page; "amount", amount ] @ version
        let status, html = (web.Value.PostForm(accountPath name + "/cash", fields)).Result
        web.Value.LastStatus <- status
        web.Value.LastPage <- html

    [<When("I set the cash of \"([^\"]+)\" to ([\\d.]+)")>]
    member this.WhenISetTheCashOf(name: string, amount: string) =
        this.PostCash(name, amount, web.Value.VersionField(this.AccountPage name))

    [<When("I set the cash of \"([^\"]+)\" to the text \"([^\"]*)\"")>]
    member this.WhenISetTheCashToText(name: string, amount: string) =
        this.PostCash(name, amount, web.Value.VersionField(this.AccountPage name))

    [<Given("the page of \"([^\"]+)\" is left open")>]
    member this.GivenThePageIsLeftOpen(name: string) = pageLeftOpen <- this.AccountPage name

    [<When("I set the cash of \"([^\"]+)\" to ([\\d.]+) on the page left open")>]
    member this.WhenISetTheCashOnThePageLeftOpen(name: string, amount: string) =
        this.PostCash(name, amount, web.Value.VersionField pageLeftOpen)

    [<When("I set the cash of \"([^\"]+)\" to ([\\d.]+) on the page that came back")>]
    member this.WhenISetTheCashOnThePageThatCameBack(name: string, amount: string) =
        this.PostCash(name, amount, web.Value.VersionField web.Value.LastPage)

    [<When("I set the cash of \"([^\"]+)\" to ([\\d.]+) without a version")>]
    member this.WhenISetTheCashWithoutAVersion(name: string, amount: string) = this.PostCash(name, amount, [])

    [<When("I set the cash of \"([^\"]+)\" to ([\\d.]+) with the version \"([^\"]*)\"")>]
    member this.WhenISetTheCashWithTheVersion(name: string, amount: string, version: string) =
        this.PostCash(name, amount, [ "version", version ])

    [<Given("I set the cash of \"([^\"]+)\" to ([\\d.]+)")>]
    member this.GivenISetTheCashOf(name: string, amount: string) = this.WhenISetTheCashOf(name, amount)

    [<Given("a savings account named \"([^\"]+)\"")>]
    member _.GivenASavingsAccountNamed(name: string) =
        accountId <- names.AccountOf name
        accountCreated <- false
        ensureAccount ()

    [<When("I post the CSV file to \"([^\"]+)\"")>]
    member this.WhenIPostTheCsvFileTo(name: string, text: string) =
        accountId <- names.AccountOf name
        let address = AccountPages.addressOf accountId
        let _, page = (web.Value.Get "/").Result
        let token = web.Value.TokenOf page
        let postStatus, _ = importFile address text token
        web.Value.LastStatus <- postStatus

    [<When("I post an empty file to \"([^\"]+)\"")>]
    member this.WhenIPostAnEmptyFileTo(name: string) =
        accountId <- names.AccountOf name
        let address = AccountPages.addressOf accountId
        let _, page = (web.Value.Get "/").Result
        let token = web.Value.TokenOf page
        let csv = "Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN\n"
        let postStatus, _ = (web.Value.PostFile(address + "/import", "file", "export.csv", csv, [ "__RequestVerificationToken", token ])).Result
        web.Value.LastStatus <- postStatus

    [<When("I post no file to \"([^\"]+)\"")>]
    member this.WhenIPostNoFileTo(name: string) =
        accountId <- names.AccountOf name
        let address = AccountPages.addressOf accountId
        let _, page = (web.Value.Get "/").Result
        let status, html = (web.Value.PostForm(address + "/import", [ "__RequestVerificationToken", web.Value.TokenOf page ])).Result
        web.Value.LastStatus <- status
        web.Value.LastPage <- html

    [<When("I add a transaction to the uncreated account \"([^\"]+)\"")>]
    member this.WhenIAddATransactionToTheUncreatedAccount(name: string, table: TickSpec.Table) =
        accountId <- names.AccountOf name
        let address = AccountPages.addressOf accountId
        let _, page = (web.Value.Get "/").Result
        let token = web.Value.TokenOf page

        let supplied =
            match table.Rows with
            | [| row |] -> Array.zip table.Header row |> List.ofArray
            | _ -> failwith "The transaction table must hold exactly one row of values."

        let known = [ "__RequestVerificationToken"; "kind"; "isin"; "date"; "quantity"; "price"; "amount"; "fee"; "tax"; "adrFee"; "currency" ]

        let valueOf key =
            if key = "__RequestVerificationToken" then
                token
            else
                supplied
                |> List.tryFind (fun (fieldName, _) -> System.String.Equals(fieldName, key, StringComparison.OrdinalIgnoreCase))
                |> Option.map snd
                |> Option.defaultValue ""

        let fields = known |> List.map (fun key -> key, valueOf key)
        let postStatus, _ = (web.Value.PostForm(address + "/transactions", fields)).Result
        web.Value.LastStatus <- postStatus

    [<Given("a web account named \"([^\"]+)\"")>]
    member _.GivenAWebAccount(name: string) =
        accountId <- names.AccountOf name
        accountCreated <- false
        ensureAccount ()

    [<Given("the web account has a deposit of ([\\d.]+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.GivenTheWebAccountHasADeposit(amount: string, date: string) =
        apply [ Deposit(dateOf date, money amount) ]

    [<Given("the web account has a buy of ISIN (\\S+) on (\\d{4}-\\d{2}-\\d{2}) for cost ([\\d.]+)")>]
    member _.GivenTheWebAccountHasABuy(isin: string, date: string, cost: string) =
        let parsedIsin = Isin.parse isin |> Result.defaultWith (fun reason -> failwith reason)

        apply [
            Buy(
                parsedIsin,
                dateOf date,
                Price.parse "1" |> Result.defaultWith (fun reason -> failwith reason),
                money cost,
                None,
                Quantity.parse "1" |> Result.defaultWith (fun reason -> failwith reason)
            )
        ]

    [<Then("the row for \"([^\"]+)\" shows (\\d+) securities")>]
    member _.ThenTheRowShows(name: string, count: int) =
        // The row is the one carrying the account's link; its last cell holds the security count.
        let pattern =
            sprintf
                "<a[^>]*href=\"%s\"[^>]*>%s</a>.*?<td[^>]*>(\\d+)</td>"
                (Regex.Escape(AccountPages.addressOf (names.AccountOf name)))
                (Regex.Escape(NormalizedName.value (names.AccountOf name).Account))

        web.Value.CheckPage(fun page ->
            let matched = Regex.Match(page, pattern, RegexOptions.Singleline)
            Assert.True(matched.Success, sprintf "No row for %s in the list of accounts: %s" name page)
            Assert.Equal(count, Int32.Parse(matched.Groups.[1].Value, CultureInfo.InvariantCulture)))

    [<Given("the account has a deposit of ([\\d.]+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.GivenTheAccountHasADeposit(amount: string, date: string) =
        let money =
            Money.parse SEK amount |> Result.defaultWith (fun reason -> failwith reason)

        apply [ Deposit(DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture), money) ]

    [<Given("the account has a buy of ISIN (\\S+) on (\\d{4}-\\d{2}-\\d{2}) for cost ([\\d.]+)")>]
    member _.GivenTheAccountHasABuy(isin: string, date: string, cost: string) =
        let parsed isin =
            Isin.parse isin |> Result.defaultWith (fun reason -> failwith reason)

        let money =
            Money.parse SEK cost |> Result.defaultWith (fun reason -> failwith reason)

        apply [
            Buy(
                parsed isin,
                DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                Price.parse "1" |> Result.defaultWith (fun reason -> failwith reason),
                money,
                None,
                Quantity.parse "1" |> Result.defaultWith (fun reason -> failwith reason)
            )
        ]

    [<Then("the page shows cash \"([^\"]+)\"")>]
    member _.ThenThePageShowsCash(amount: string) =
        assertPageContains amount

    [<Then("the page shows a security row for \"([^\"]+)\"")>]
    member _.ThenThePageShowsASecurityRow(isin: string) =
        web.Value.CheckPage(fun page -> Assert.Contains(sprintf ">%s<" isin, page))

    [<Given("the home page has been opened")>]
    member _.GivenTheHomePageHasBeenOpened() =
        openPage "/"

    [<Given("a web account named \"([^\"]+)\" exists and its page has been opened")>]
    member _.GivenAnAccountPageHasBeenOpened(name: string) =
        accountId <- names.AccountOf name
        accountCreated <- false
        ensureAccount ()
        openPage (accountPath name)

    [<When("I post the CSV file")>]
    member _.WhenIPostTheCsvFile(text: string) =
        let token = web.Value.TokenOf web.Value.LastPage
        let status, html = importFile (AccountPages.addressOf accountId) text token
        web.Value.LastStatus <- status
        web.Value.LastPage <- html

    [<Then("the page reports \"([^\"]+)\"")>]
    member _.ThenThePageReports(text: string) =
        assertPageContains text

    [<Then("the page does not report \"([^\"]+)\"")>]
    member _.ThenThePageDoesNotReport(text: string) =
        Assert.DoesNotContain(names.InText text, WebUtility.HtmlDecode web.Value.LastPage)

    [<When("I open the account page for \"([^\"]*)\"")>]
    member _.WhenIOpenTheAccountPage(name: string) =
        web.Value.Open(accountPath name)

    [<Then("the response status is (\\d+)")>]
    member _.ThenTheResponseStatusIs(status: int) = Assert.Equal(status, web.Value.LastStatus)

    [<Then("the response is 404")>]
    member _.ThenTheResponseIs404() = Assert.Equal(404, web.Value.LastStatus)

    [<Then("the response is 403")>]
    member _.ThenTheResponseIs403() = Assert.Equal(403, web.Value.LastStatus)

    [<When("I open the home page")>]
    member _.WhenIOpenTheHomePage() =
        openPage "/"

    [<Then("the page is titled \"([^\"]+)\"")>]
    member _.ThenThePageIsTitled(pageTitle: string) =
        Assert.Contains(sprintf "<title>%s</title>" (names.InText pageTitle), WebUtility.HtmlDecode web.Value.LastPage)

    /// Opens the address the last page's link with this text leads to.
    [<When("I follow the link \"([^\"]+)\"")>]
    member _.WhenIFollowTheLink(text: string) =
        let address =
            [
                for link in Regex.Matches(web.Value.LastPage, "<a [^>]*href=\"([^\"]*)\"[^>]*>([^<]*)</a>") do
                    if WebUtility.HtmlDecode link.Groups.[2].Value = names.InText text then
                        yield WebUtility.HtmlDecode link.Groups.[1].Value
            ]
            |> List.tryHead
            |> Option.defaultWith (fun () -> failwithf "The page has no link %s: %s" text web.Value.LastPage)

        web.Value.Open address

    /// Follows the links a visitor does: from the home page to the user's page, and on to the account.
    [<When("I open \"([^\"]+)\" from its user's page")>]
    member this.WhenIOpenFromItsUsersPage(name: string) =
        let user, account = TestAccount.parts name
        openPage "/"
        this.WhenIFollowTheLink user
        this.WhenIFollowTheLink account

    [<When("I open the page of the user \"([^\"]*)\"")>]
    member _.WhenIOpenThePageOfTheUser(user: string) =
        web.Value.Open(AccountPages.addressForUser (names.TypedUser user))

    [<Then("the page has the heading \"([^\"]+)\"")>]
    member _.ThenThePageHasTheHeading(heading: string) =
        Assert.Equal<string list>([ names.InText heading ], textsOf "<h1[^>]*>(.*?)</h1>" web.Value.LastPage)

    [<Then("the page lists the accounts (.+)")>]
    member _.ThenThePageListsTheAccounts(accounts: string) =
        let listed = rowsOf (tableOf "accounts" web.Value.LastPage) |> List.filter (List.isEmpty >> not) |> List.map List.head
        Assert.Equal(accounts, String.concat ", " listed)

    [<Then("the accounts have the columns (.+)")>]
    member _.ThenTheAccountsHaveTheColumns(columns: string) =
        Assert.Equal(columns, textsOf "<th(?:\\s[^>]*)?>(.*?)</th>" (tableOf "accounts" web.Value.LastPage) |> String.concat ", ")

    /// The shared database also holds the users of other scenarios, so only the named ones are compared.
    [<Then("the home page lists the users (.+)")>]
    member _.ThenTheHomePageListsTheUsers(users: string) =
        let expected = users.Split ", " |> Array.map (names.UserOf >> NormalizedName.value) |> List.ofArray
        let list = Regex.Match(web.Value.LastPage, "<ul[^>]*id=\"users\"[^>]*>.*?</ul>", RegexOptions.Singleline)
        Assert.True(list.Success, sprintf "The page has no list of users: %s" web.Value.LastPage)
        let listed = textsOf "<a[^>]*>(.*?)</a>" list.Value |> List.filter (fun user -> List.contains user expected)
        Assert.Equal<string list>(expected, listed)

    [<When("I open the transactions page for \"([^\"]+)\"")>]
    member _.WhenIOpenTheTransactionsPage(name: string) =
        web.Value.Open(accountPath name + "/transactions")

    /// Opens the account's page, so the scenario has a token, then posts the CSV to that account.
    member private _.ImportInto(name: string, text: string) =
        accountId <- names.AccountOf name
        let address = AccountPages.addressOf accountId
        let status, page = (web.Value.Get address).Result
        Assert.Equal(200, status)
        web.Value.LastPage <- page
        let token = web.Value.TokenOf page
        let postStatus, html = importFile address text token
        web.Value.LastStatus <- postStatus
        web.Value.LastPage <- html

    [<When("I import the CSV into \"([^\"]+)\"")>]
    member this.WhenIImportTheCsvInto(name: string, text: string) = this.ImportInto(name, text)

    [<When("I import the CSV with a byte order mark into \"([^\"]+)\"")>]
    member this.WhenIImportTheCsvWithAByteOrderMarkInto(name: string, text: string) = this.ImportInto(name, "\uFEFF" + text)

    [<When("I import an empty file into \"([^\"]+)\"")>]
    member this.WhenIImportAnEmptyFileInto(name: string) =
        this.ImportInto(name, "Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN\n")

    [<Then("the web account \"([^\"]+)\" has cash ([-\\d.]+)")>]
    member _.ThenTheWebAccountHasCash(name: string, cash: string) =
        let expected = Decimal.Parse(cash, NumberStyles.Number, CultureInfo.InvariantCulture)

        let cash =
            match OverviewReading.caughtUp web.Value.ReadDatabase (names.AccountOf name) with
            | Account.Current current -> current.Cash
            | Account.Savings savings -> savings.Cash

        Assert.Equal(expected, Money.value cash)

    /// Posts the table's fields as a manual transaction, filling every field the table omits with
    /// an empty string. Binding is strict about missing fields, and the form always sends them all.
    /// Returns the posted form's response, so a caller can inspect the page it rendered.
    member private _.PostTransactionInto(name: string, table: TickSpec.Table) : string =
        accountId <- names.AccountOf name
        ensureAccount ()
        let address = AccountPages.addressOf accountId
        let status, page = (web.Value.Get address).Result
        Assert.Equal(200, status)
        web.Value.LastPage <- page
        let token = web.Value.TokenOf page
        let known = [ "__RequestVerificationToken"; "kind"; "isin"; "date"; "quantity"; "price"; "amount"; "fee"; "tax"; "adrFee"; "currency" ]

        // The table names its fields across the header and gives their values in the first row.
        let fields =
            match table.Rows with
            | [| row |] -> Array.zip table.Header row |> List.ofArray
            | _ -> failwith "The transaction table must hold exactly one row of values."

        // The table's header spelling is the scenario's, so fields are matched ignoring case.
        // The scenario's own values come first, so a table entry overrides a default.
        let supplied =
            [
                yield! fields
                yield "currency", "SEK"
                yield "__RequestVerificationToken", token
            ]

        let valueOf key =
            supplied
            |> List.tryFind (fun (fieldName, _) -> System.String.Equals(fieldName, key, StringComparison.OrdinalIgnoreCase))
            |> Option.map snd
            |> Option.defaultValue ""

        let complete = known |> List.map (fun key -> key, valueOf key)

        let postStatus, html =
            (web.Value.PostForm(address + "/transactions", complete)).Result

        web.Value.LastStatus <- postStatus
        web.Value.LastPage <- html
        html

    [<When("I add a transaction to \"([^\"]+)\"")>]
    member this.WhenIAddATransactionTo(name: string, table: TickSpec.Table) =
        this.PostTransactionInto(name, table) |> ignore

    [<When("I post a manual transaction without its fields to \"([^\"]+)\"")>]
    member this.WhenIPostWithoutFields(name: string) =
        accountId <- names.AccountOf name
        ensureAccount ()
        let address = AccountPages.addressOf accountId
        let _, page = (web.Value.Get address).Result
        let status, html = (web.Value.PostForm(address + "/transactions", [ "__RequestVerificationToken", web.Value.TokenOf page ])).Result
        web.Value.LastStatus <- status
        web.Value.LastPage <- html

    [<When("I post an invalid manual transaction to \"([^\"]+)\"")>]
    member this.WhenIPostAnInvalidManualTransactionTo(name: string, table: TickSpec.Table) =
        // The scenario's table is invalid on purpose, so a rendered field error is the expected
        // response and the page that comes back is the form with the posted kind selected.
        this.PostTransactionInto(name, table) |> ignore

    /// The names of the manual-entry form's inputs split by whether they sit in a container
    /// carrying `hidden`.
    member private _.FormFields() : Set<string> * Set<string> =
        // The page also renders the import form, whose file input is not a transaction field, so
        // inspection stays inside the form that posts to the account's transaction route.
        let opened = Regex.Match(web.Value.LastPage, "<form\\b[^>]*/transactions\"[^>]*>")

        Assert.True(opened.Success, "The page rendered no manual-entry form.")

        let start = opened.Index + opened.Length
        let closing = web.Value.LastPage.IndexOf("</form>", start)

        Assert.True(closing > start, "The manual-entry form is not closed.")

        let page = web.Value.LastPage.Substring(start, closing - start)

        // The containers still open before an input determine its visibility: `hidden` on any
        // one of them hides the input too, as a browser does.
        let enclosingHidden (inputStart: int) =
            let before = page.Substring(0, inputStart)
            let openerPattern = "<(?:div|label|span|fieldset)\\b[^>]*>"
            let closerPattern = "</(?:div|label|span|fieldset)>"

            // Walk the containers in order, keeping the ones whose closing tag has not passed.
            let unclosed =
                Regex.Matches(before, openerPattern + "|" + closerPattern)
                |> Seq.cast<Match>
                |> Seq.fold
                    (fun (stack: string list) node ->
                        if node.Value.StartsWith "</" then
                            match stack with
                            | _ :: rest -> rest
                            | [] -> []
                        else
                            node.Value :: stack)
                    []

            unclosed |> List.exists (fun tag -> tag.Contains(" hidden"))

        let inputs =
            Regex.Matches(page, "<input\\b[^>]*>")
            |> Seq.cast<Match>
            |> Seq.filter (fun node -> node.Value.Contains("name=\""))
            |> List.ofSeq

        let fieldName (node: Match) =
            (Regex.Match(node.Value, "name=\"([^\"]+)\"")).Groups.[1].Value

        let visible, hidden =
            inputs |> List.partition (fun node -> not (enclosingHidden node.Index))

        let namesOf nodes =
            nodes
            |> List.map fieldName
            |> List.filter (fun name -> not (name.StartsWith "__"))
            |> Set.ofList

        namesOf visible, namesOf hidden

    /// The fields a scenario names, read from its comma-separated list.
    member private _.NamedFields(names: string) : Set<string> =
        names.Split(',')
        |> Array.map (fun name -> name.Trim())
        |> Array.filter (fun name -> not (System.String.IsNullOrEmpty name))
        |> Set.ofArray

    [<Then("the form selects the kind \"([^\"]+)\"")>]
    member _.ThenTheFormSelectsTheKind(kind: string) =
        let selected = Regex.Match(web.Value.LastPage, "<option value=\"([^\"]+)\" selected>")

        Assert.True(selected.Success, sprintf "The form selected no kind. It rendered: %s" web.Value.LastPage)
        Assert.Equal(kind, selected.Groups.[1].Value)

    [<Then("the visible form fields are \"([^\"]*)\"")>]
    member this.ThenTheVisibleFormFieldsAre(names: string) =
        let visible, _ = this.FormFields()
        Assert.Equal<Set<string>>(this.NamedFields names, visible)

    [<Then("the hidden form fields are \"([^\"]*)\"")>]
    member this.ThenTheHiddenFormFieldsAre(names: string) =
        let _, hidden = this.FormFields()
        Assert.Equal<Set<string>>(this.NamedFields names, hidden)

    [<When("I post a manual transaction to \"([^\"]+)\" without a token")>]
    member this.WhenIPostWithoutAToken(name: string) =
        accountId <- names.AccountOf name
        let address = AccountPages.addressOf accountId
        (web.Value.Get address).Result |> ignore
        let fields = [ "kind", "Deposit"; "date", "2025-09-01"; "amount", "1.00"; "currency", "SEK" ]
        let status, _ = (web.Value.PostForm(address + "/transactions", fields)).Result
        web.Value.LastStatus <- status

    [<When("I post six manual transactions to \"([^\"]+)\"")>]
    member this.WhenIPostSixManualTransactions(name: string) =
        accountId <- names.AccountOf name
        let address = AccountPages.addressOf accountId
        let _, page = (web.Value.Get address).Result
        let token = web.Value.TokenOf page
        let fields = [ "__RequestVerificationToken", token; "kind", "Deposit"; "date", "2025-09-01"; "amount", "1.00"; "currency", "SEK" ]

        let statuses =
            [ for _ in 1 .. 6 -> (web.Value.PostForm(address + "/transactions", fields)).Result |> fst ]

        web.Value.LastStatus <- List.last statuses

    [<When("I post two imports to \"([^\"]+)\"")>]
    member this.WhenIPostTwoImports(name: string) =
        accountId <- names.AccountOf name
        let address = AccountPages.addressOf accountId
        let _, page = (web.Value.Get "/").Result
        let token = web.Value.TokenOf page
        let csv = "Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN\n"

        let statuses =
            [
                for _ in 1 .. 2 ->
                    (web.Value.PostFile(address + "/import", "file", "export.csv", csv, [ "__RequestVerificationToken", token ])).Result
                    |> fst
            ]

        web.Value.LastStatus <- List.last statuses

    /// Asks for the account's page and its log, and posts each of its forms with a valid token.
    [<Then("every page and form below \"([^\"]+)\" is missing")>]
    member _.ThenEveryPageAndFormIsMissing(address: string) =
        let address = names.InText address
        let token = "__RequestVerificationToken", web.Value.TokenOf web.Value.LastPage
        let deposit = [ token; "kind", "Deposit"; "date", "2025-09-01"; "amount", "1.00"; "currency", "SEK" ]

        let answers =
            [
                "page", web.Value.Get(address).Result |> fst
                "log", web.Value.Get(address + "/transactions").Result |> fst
                "transaction", web.Value.PostForm(address + "/transactions", deposit).Result |> fst
                "cash", web.Value.PostForm(address + "/cash", [ token; "version", "1"; "amount", "1.00" ]).Result |> fst
                "import", web.Value.PostFile(address + "/import", "file", "export.csv", "", [ token ]).Result |> fst
            ]

        Assert.Equal<(string * int) list>(answers |> List.map (fun (request, _) -> request, 404), answers)

    [<Then("the new account form posts the fields \"([^\"]+)\"")>]
    member _.ThenTheNewAccountFormPosts(expected: string) =
        let form = Regex.Match(web.Value.LastPage, "<form[^>]*action=\"/current\".*?</form>", RegexOptions.Singleline)
        Assert.True(form.Success, "The page has no form for a new account.")

        let posted =
            [ for field in Regex.Matches(form.Value, "<(?:input|select)[^>]*name=\"([^\"]+)\"") -> field.Groups.[1].Value ]
            |> List.filter (fun field -> field <> "__RequestVerificationToken")

        Assert.Equal(expected, String.concat ", " posted)

    /// The users the page suggests for the user field of the form for a new account.
    member private _.SuggestedUsers() : string list =
        let page = web.Value.LastPage
        let field = Regex.Match(page, "<input[^>]*name=\"user\"[^>]*>")
        Assert.True(field.Success, sprintf "The page has no user field: %s" page)
        let source = Regex.Match(field.Value, "list=\"([^\"]+)\"")
        Assert.True(source.Success, sprintf "The user field has no suggestions: %s" field.Value)

        let suggestions =
            Regex.Match(page, sprintf "<datalist[^>]*id=\"%s\"[^>]*>(.*?)</datalist>" source.Groups.[1].Value, RegexOptions.Singleline)

        Assert.True(suggestions.Success, sprintf "The page has no list of suggestions: %s" page)

        [
            for suggestion in Regex.Matches(suggestions.Groups.[1].Value, "<option[^>]*value=\"([^\"]*)\"") ->
                WebUtility.HtmlDecode suggestion.Groups.[1].Value
        ]

    [<Then("the new account form suggests the user \"(.+)\" once")>]
    member this.ThenTheFormSuggestsTheUserOnce(user: string) =
        let expected = NormalizedName.value (names.UserOf user)
        Assert.Single(this.SuggestedUsers(), (fun suggested -> suggested = expected)) |> ignore

    [<Then("the new account form does not suggest the user \"(.+)\"")>]
    member this.ThenTheFormDoesNotSuggestTheUser(user: string) =
        Assert.DoesNotContain(NormalizedName.value (names.UserOf user), this.SuggestedUsers())

    [<Then("the page holds the user \"(.+)\" only encoded")>]
    member _.ThenThePageHoldsTheUserOnlyEncoded(user: string) =
        let name = NormalizedName.value (names.UserOf user)
        Assert.Contains(name, WebUtility.HtmlDecode web.Value.LastPage)
        Assert.DoesNotContain(name, web.Value.LastPage)

    [<Then("the last manual response is 429")>]
    member _.ThenTheLastManualResponseIs429() = Assert.Equal(429, web.Value.LastStatus)

    [<Then("the last import response is 429")>]
    member _.ThenTheLastImportResponseIs429() = Assert.Equal(429, web.Value.LastStatus)

    [<Given("the rate feed fails")>]
    member _.GivenTheRateFeedFails() = web.Value.StubFailure()

    [<Given("the rate feed answers with something that is not a feed")>]
    member _.GivenTheRateFeedAnswersGarbage() = web.Value.StubGarbage()

    [<Given("the rate feed quotes (\\w+) at (\\S+)")>]
    member _.GivenTheRateFeedQuotes(currency: string, rate: string) = web.Value.StubRate(currency, rate)

    [<Given("the security (\\S+) cannot be found")>]
    member _.GivenTheSecurityCannotBeFound(isin: string) = web.Value.Securities.CannotFind isin

    [<Given("the securities services answer (\\d+)")>]
    member _.GivenTheSecuritiesServicesAnswer(status: int) = web.Value.Securities.Fail status

    member private _.StoredSecurity(isin: string) =
        let parsed = Isin.parse isin |> Result.defaultWith (fun reason -> failwith reason)
        SavingsTracker.Securities.Securities.read web.Value.ReadDatabase parsed

    [<Then("the web application has stored the security (\\S+)")>]
    member this.ThenTheSecurityHasBeenStored(isin: string) =
        Assert.True((this.StoredSecurity isin).IsSome, sprintf "The security %s is not stored." isin)

    [<Then("the web application has not stored the security (\\S+)")>]
    member this.ThenTheSecurityHasNotBeenStored(isin: string) =
        Assert.True((this.StoredSecurity isin).IsNone, sprintf "The security %s is stored." isin)

    [<Then("the web account \"([^\"]+)\" has no transactions")>]
    member _.ThenTheWebAccountHasNoTransactions(name: string) =
        let _, transactions = Transactions.read web.Value.ReadDatabase (names.AccountOf name)
        Assert.Empty transactions

    [<Then("the web account \"([^\"]+)\" has (\\d+) stored transactions?")>]
    member _.ThenTheWebAccountHasStoredTransactions(name: string, count: int) =
        let _, transactions = Transactions.read web.Value.ReadDatabase (names.AccountOf name)
        Assert.Equal(count, transactions.Length)

    [<Then("the form keeps the (\\w+) \"([^\"]*)\"")>]
    member _.ThenTheFormKeeps(field: string, value: string) =
        let input = Regex.Match(web.Value.LastPage, sprintf "<input\\b[^>]*name=\"%s\"[^>]*>" field)

        Assert.True(input.Success, sprintf "The form has no %s input." field)
        Assert.Contains(sprintf "value=\"%s\"" value, input.Value)

    [<When("I open the rates page")>]
    member _.WhenIOpenTheRatesPage() =
        openPage "/rates"

    /// Posts the refresh with the token of the given page and keeps the response.
    member private _.RefreshRatesFrom(page: string) =
        let token = web.Value.TokenOf page
        let status, html = (web.Value.PostForm("/rates/refresh", [ "__RequestVerificationToken", token ])).Result
        web.Value.LastStatus <- status
        web.Value.LastPage <- html

    /// Opens the rates page to obtain a token, then refreshes from it.
    member private this.RefreshRates() =
        let _, page = (isolatedWeb().Get "/rates").Result
        this.RefreshRatesFrom page

    [<When("I refresh the rates from the open page")>]
    member this.WhenIRefreshTheRatesFromTheOpenPage() = this.RefreshRatesFrom(isolatedWeb().LastPage)

    [<When("I refresh the rates")>]
    member this.WhenIRefreshTheRates() = this.RefreshRates()

    [<Then("the page shows today's refresh date")>]
    member _.ThenThePageReportsTodayRefresh() =
        let today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        let rendered = System.Net.WebUtility.HtmlDecode web.Value.LastPage
        Assert.Contains(sprintf "Last refreshed: %s" today, rendered)

    [<Then("the rate feed was fetched once")>]
    member _.ThenTheRateFeedWasFetchedOnce() = Assert.Equal(1, web.Value.StubRequestCount)

    [<Given("the quote for (\\S+) changes to ([\\d.]+)")>]
    member _.GivenTheQuoteChanges(isin: string, price: string) = isolatedWeb().Securities.Quotes(isin, price)

    [<Given("the quoted market price of (\\w+) is still (\\S+)")>]
    member _.GivenTheMarketPriceIsStill(isin: string, price: string) =
        isolatedWeb().Securities.ReportsMarketPrice(isin, price)

    /// A security is fetched at most once a day, and resolving it counted as that day's fetch.
    [<Given("a day has passed")>]
    member _.GivenADayHasPassed() = isolatedWeb().AdvanceDays 1

    [<Given("the clock fails")>]
    member _.GivenTheClockFails() = isolatedWeb().BreakClock()

    [<When("I refresh the prices")>]
    member _.WhenIRefreshThePrices() =
        let _, page = (isolatedWeb().Get "/").Result
        let token = web.Value.TokenOf page
        let status, html = (web.Value.PostForm("/prices/refresh", [ "__RequestVerificationToken", token ])).Result
        web.Value.LastStatus <- status
        web.Value.LastPage <- html

    [<When("I post a price refresh without a token")>]
    member _.WhenIPostAPriceRefreshWithoutAToken() =
        (web.Value.Get "/").Result |> ignore
        let status, _ = (web.Value.PostForm("/prices/refresh", [])).Result
        web.Value.LastStatus <- status

    [<Given("the web account has a sell of ISIN (\\S+) on (\\d{4}-\\d{2}-\\d{2}) for proceeds ([\\d.]+)")>]
    member _.GivenTheWebAccountHasASell(isin: string, date: string, proceeds: string) =
        let parsedIsin = Isin.parse isin |> Result.defaultWith (fun reason -> failwith reason)

        apply [
            Sell(
                parsedIsin,
                dateOf date,
                Price.parse "1" |> Result.defaultWith (fun reason -> failwith reason),
                money proceeds,
                None,
                Quantity.parse "1" |> Result.defaultWith (fun reason -> failwith reason)
            )
        ]

    [<Given("the security (\\S+) is quoted in (SEK|USD|EUR|GBP)")>]
    member _.GivenTheSecurityIsQuotedIn(isin: string, currency: string) = isolatedWeb().Securities.QuotesIn(isin, currency)

    [<Given("the web quote service has no price for (\\S+)")>]
    member _.GivenTheWebQuoteServiceHasNoPrice(isin: string) = isolatedWeb().Securities.WithoutQuote isin

    [<Given("the quote for (\\S+) answers (\\d+)")>]
    member _.GivenTheQuoteAnswers(isin: string, status: int) = isolatedWeb().Securities.QuoteFails(isin, status)

    [<Given("the web rates have been refreshed")>]
    member this.GivenTheRatesHaveBeenRefreshed() = this.RefreshRates()

    /// Reads one cell of the page's table: the row is the one with a cell reading ``key``, and the
    /// column the one headed ``column``.
    [<Then("the row \"([^\"]+)\" shows \"([^\"]*)\" under \"([^\"]+)\"")>]
    member _.ThenTheRowShowsUnder(key: string, expected: string, column: string) =
        let isRow (cells: string list) = List.contains key cells

        web.Value.CheckPage(fun page ->
            // The row is looked up table by table, so the headings are those of the table holding it.
            let table =
                [ for matched in Regex.Matches(page, "<table[^>]*>.*?</table>", RegexOptions.Singleline) -> matched.Value ]
                |> List.tryFind (fun table -> rowsOf table |> List.exists isRow)
                |> Option.defaultWith (fun () -> failwithf "No row for %s: %s" key page)

            let headings = textsOf "<th(?:\\s[^>]*)?>(.*?)</th>" table

            let index =
                headings
                |> List.tryFindIndex ((=) column)
                |> Option.defaultWith (fun () -> failwithf "No column %s among %A" column headings)

            let row = rowsOf table |> List.find isRow
            Assert.Equal(expected, row.[index]))

    /// The text of each cell in each row of the page's allocation table.
    member private _.AllocationRows(page: string) =
        rowsOf (tableOf "allocation" page) |> List.filter (List.isEmpty >> not)

    [<Then("the allocation lists the rows (.+)")>]
    member this.ThenTheAllocationListsTheRows(names: string) =
        let expected = names.Split(',') |> Array.map (fun name -> name.Trim()) |> List.ofArray

        web.Value.CheckPage(fun page ->
            Assert.Equal<string list>(expected, this.AllocationRows page |> List.map List.head))

    [<Then("the allocation comes before the accounts")>]
    member _.ThenTheAllocationComesBeforeTheAccounts() =
        let page = web.Value.LastPage
        Assert.True(page.IndexOf(tableOf "allocation" page) < page.IndexOf(tableOf "accounts" page))

    [<Then("the Cash value of the allocation is more than ([\\d.]+)")>]
    member this.ThenTheCashValueIsMoreThan(amount: string) =
        web.Value.CheckPage(fun page ->
            let cash = this.AllocationRows page |> List.find (fun row -> List.head row = "Cash")
            let value = Decimal.Parse(cash.[1], NumberStyles.Number, CultureInfo.InvariantCulture)
            Assert.True(value > Decimal.Parse(amount, CultureInfo.InvariantCulture), sprintf "The Cash value was %s." cash.[1]))

    /// The page's emergency cash form, from its opening tag to its closing one.
    member private _.EmergencyCashForm() : string =
        let form = Regex.Match(web.Value.LastPage, "<form[^>]*action=\"[^\"]*/emergency-cash\".*?</form>", RegexOptions.Singleline)
        Assert.True(form.Success, sprintf "The page has no emergency cash form: %s" web.Value.LastPage)
        form.Value

    /// The text the emergency cash field shows, as the browser reads it.
    member private this.EmergencyCashAmount() : string =
        let amount = Regex.Match(this.EmergencyCashForm(), "<input[^>]*name=\"amount\"[^>]*value=\"([^\"]*)\"")
        Assert.True(amount.Success, "The emergency cash form has no filled-in amount.")
        WebUtility.HtmlDecode amount.Groups.[1].Value

    member private _.PostEmergencyCash(address: string, fields: (string * string) list) =
        let status, html = web.Value.PostForm(address, fields).Result
        web.Value.LastStatus <- status
        web.Value.LastPage <- html

    /// Posts the form's fields for a user, who may have no page to take the form from.
    member private this.SaveEmergencyCash(user: string, fields: (string * string) list) =
        let _, page = (web.Value.Get "/").Result
        let address = AccountPages.addressForUser (names.TypedUser user) + "/emergency-cash"
        this.PostEmergencyCash(address, ("__RequestVerificationToken", web.Value.TokenOf page) :: fields)

    [<When("I save \"(.*)\" as the emergency cash of \"([^\"]*)\"")>]
    member this.WhenISaveEmergencyCash(amount: string, user: string) = this.SaveEmergencyCash(user, [ "amount", amount ])

    [<When("I save no emergency cash for \"([^\"]+)\"")>]
    member this.WhenISaveNoEmergencyCash(user: string) = this.SaveEmergencyCash(user, [])

    [<When("I save \"([^\"]+)\" as the emergency cash of \"([^\"]+)\" without a token")>]
    member this.WhenISaveEmergencyCashWithoutAToken(amount: string, user: string) =
        this.PostEmergencyCash(AccountPages.addressForUser (names.TypedUser user) + "/emergency-cash", [ "amount", amount ])

    /// Posts the form the last page shows to its own address, as pressing its button does.
    [<When("I submit the emergency cash form as it came back")>]
    member this.WhenISubmitTheEmergencyCashForm() =
        let form = this.EmergencyCashForm()
        let address = WebUtility.HtmlDecode(Regex.Match(form, "action=\"([^\"]*)\"").Groups.[1].Value)

        this.PostEmergencyCash(
            address,
            [ "__RequestVerificationToken", web.Value.TokenOf form; "amount", this.EmergencyCashAmount() ]
        )

    [<Then("the emergency cash field shows \"(.*)\"")>]
    member this.ThenTheEmergencyCashFieldShows(amount: string) = Assert.Equal(amount, this.EmergencyCashAmount())

    [<Then("the page holds the text \"(.+)\" only encoded")>]
    member _.ThenThePageHoldsTheTextOnlyEncoded(text: string) =
        Assert.Contains(text, WebUtility.HtmlDecode web.Value.LastPage)
        Assert.DoesNotContain(text, web.Value.LastPage)

    [<Then("the page shows the emergency cash form, the allocation and the accounts in that order")>]
    member this.ThenThePageShowsItsSectionsInOrder() =
        let page = web.Value.LastPage

        let positions =
            [ this.EmergencyCashForm(); tableOf "allocation" page; tableOf "accounts" page ]
            |> List.map (fun part -> page.IndexOf(part, StringComparison.Ordinal))

        Assert.Equal<int list>(List.sort positions, positions)

    [<When("I open the target allocation page")>]
    member _.WhenIOpenTheTargetAllocationPage() =
        isolatedWeb () |> ignore
        openPage "/target-allocation"

    /// The page's target allocation form, from its opening tag to its closing one.
    member private _.TargetAllocationForm() : string =
        let form = Regex.Match(web.Value.LastPage, "<form[^>]*action=\"/target-allocation\".*?</form>", RegexOptions.Singleline)
        Assert.True(form.Success, sprintf "The page has no target allocation form: %s" web.Value.LastPage)
        form.Value

    /// The name of each text field of the form with the text it shows, as the browser reads it.
    member private this.TargetFields() : (string * string) list =
        [
            for field in Regex.Matches(this.TargetAllocationForm(), "<input type=\"text\" name=\"([^\"]*)\"[^>]*value=\"([^\"]*)\"") ->
                field.Groups.[1].Value, WebUtility.HtmlDecode field.Groups.[2].Value
        ]

    member private _.PostTarget(fields: (string * string) list) =
        let status, html = isolatedWeb().PostForm("/target-allocation", fields).Result
        web.Value.LastStatus <- status
        web.Value.LastPage <- html

    member private this.PostTargetWithToken(fields: (string * string) list) =
        let _, page = (web.Value.Get "/target-allocation").Result
        this.PostTarget(("__RequestVerificationToken", web.Value.TokenOf page) :: fields)

    [<When("I save the target \"(.*)\"")>]
    member this.WhenISaveTheTarget(target: string) = this.PostTargetWithToken(targetFields target)

    [<When("I save the target \"([^\"]*)\" without a token")>]
    member this.WhenISaveTheTargetWithoutAToken(target: string) = this.PostTarget(targetFields target)

    [<When("I save a target with only (\\S+) for \"(\\w+)\"")>]
    member this.WhenISaveATargetWithOnly(share: string, field: string) = this.PostTargetWithToken [ field, share ]

    [<When("I submit the target allocation form as it came back")>]
    member this.WhenISubmitTheTargetAllocationForm() =
        let token = web.Value.TokenOf(this.TargetAllocationForm())
        this.PostTarget(("__RequestVerificationToken", token) :: this.TargetFields())

    [<Then("the target fields show \"(.*)\"")>]
    member this.ThenTheTargetFieldsShow(target: string) =
        Assert.Equal<(string * string) list>(targetFields target, this.TargetFields())

    [<Then("the price services received (\\d+) requests")>]
    member _.ThenThePriceServicesReceived(count: int) =
        Assert.Equal(count, web.Value.Securities.RequestCount)

    /// Each security was also quoted once when it was first stored.
    [<Then("the refresh requested the prices of (.+)")>]
    member _.ThenTheRefreshRequestedThePricesOf(isins: string) =
        let expected = isins.Split ", " |> List.ofArray
        let requested = web.Value.Securities.QuotedIsins |> List.skip expected.Length
        Assert.Equal<string list>(expected, List.sort requested)

    [<Given("the web security (\\S+) is stored")>]
    member _.GivenTheWebSecurityIsStored(isin: string) =
        web.Value.Resolve(Isin.parse isin |> Result.defaultWith (fun reason -> failwith reason))

    [<Given("the web security (\\S+) is categorised as (Cash|Bonds|Stocks|Gold|Cta)")>]
    member _.GivenTheWebSecurityIsCategorisedAs(isin: string, category: string) =
        let work = isolatedWeb().Connection.beginTransaction ()

        let outcome =
            SavingsTracker.Securities.Securities.categorise
                web.Value.Bus.send
                work.Database
                (Isin.parse isin |> Result.defaultWith (fun reason -> failwith reason))
                (categoryOf category)

        match outcome with
        | Ok() -> work.commit ()
        | Error error ->
            work.rollback ()
            failwithf "The security could not be categorised: %A" error

    [<Then("the application logged the error \"([^\"]+)\"")>]
    member _.ThenTheApplicationLoggedTheError(text: string) =
        let text = names.InText text

        let found =
            web.Value.Logged
            |> List.exists (fun entry ->
                entry.Level = LogLevel.Error
                && (entry.Message.Contains text
                    || entry.Error |> Option.exists (fun error -> error.Message.Contains text)))

        Assert.True(found, sprintf "No error mentioning %s was logged. Logged: %A" text web.Value.Logged)

    [<Then("an error was logged about the account \"([^\"]+)\"")>]
    member _.ThenAnErrorWasLoggedAboutTheAccount(name: string) =
        let accountId = names.AccountOf name

        let isAboutTheAccount (entry: LogEntry) =
            entry.Level = LogLevel.Error
            && entry.Properties.TryFind "User" = Some(NormalizedName.value accountId.User)
            && entry.Properties.TryFind "Account" = Some(NormalizedName.value accountId.Account)

        Assert.Contains(web.Value.Logged, isAboutTheAccount)

    [<When("I open the securities page")>]
    member _.WhenIOpenTheSecuritiesPage() =
        openPage "/securities"

    /// Posts the category form of a security, with the token the securities page carries unless
    /// ``withToken`` is false.
    member private _.SaveCategoryFields(fields: (string * string) list, isin: string, withToken: bool) =
        let _, page = (isolatedWeb().Get "/securities").Result
        let token = if withToken then [ "__RequestVerificationToken", web.Value.TokenOf page ] else []

        let status, html =
            (web.Value.PostForm(sprintf "/securities/%s/category" (Uri.EscapeDataString isin), token @ fields)).Result

        web.Value.LastStatus <- status
        web.Value.LastPage <- html

    member private this.SaveCategory(category: string, isin: string, withToken: bool) =
        this.SaveCategoryFields([ "category", category ], isin, withToken)

    [<When("I save an empty category for the security (\\S+)")>]
    member this.WhenISaveAnEmptyCategory(isin: string) = this.SaveCategory("", isin, true)

    [<When("I save no category for the security (\\S+)")>]
    member this.WhenISaveNoCategory(isin: string) = this.SaveCategoryFields([], isin, true)

    [<When("I save the category (\\w+) for the security (\\S+)")>]
    member this.WhenISaveTheCategory(category: string, isin: string) = this.SaveCategory(category, isin, true)

    [<When("I save the category (\\w+) for the security (\\S+) without a token")>]
    member this.WhenISaveTheCategoryWithoutAToken(category: string, isin: string) =
        this.SaveCategory(category, isin, false)

    [<Then("the page links to \"([^\"]+)\"")>]
    member _.ThenThePageLinksTo(path: string) =
        Assert.Contains(sprintf "href=\"%s\"" path, web.Value.LastPage)

    [<Then("the securities page lists (\\S+) before (\\S+)")>]
    member _.ThenTheSecuritiesPageListsBefore(first: string, second: string) =
        let before = web.Value.LastPage.IndexOf(first, StringComparison.Ordinal)
        let after = web.Value.LastPage.IndexOf(second, StringComparison.Ordinal)
        Assert.True(before >= 0 && after >= 0 && before < after, sprintf "%s does not come before %s." first second)

    /// The category form rendered for one security.
    member private _.CategoryFormOf(isin: string) =
        let matched =
            Regex.Match(web.Value.LastPage, sprintf "<form[^>]*action=\"/securities/%s/category\"[^>]*>.*?</form>" isin, RegexOptions.Singleline)

        Assert.True(matched.Success, sprintf "The page has no category form for %s." isin)
        matched.Value

    [<Then("the category form of (\\S+) offers the Uncategorised placeholder")>]
    member this.ThenTheFormOffersThePlaceholder(isin: string) =
        let placeholder = Regex.Match(this.CategoryFormOf isin, "<option[^>]*>Uncategorised</option>")
        Assert.True(placeholder.Success, "The form has no Uncategorised option.")
        Assert.Contains("disabled", placeholder.Value)
        Assert.Contains("selected", placeholder.Value)

    [<Then("the category form of (\\S+) does not offer the Uncategorised placeholder")>]
    member this.ThenTheFormDoesNotOfferThePlaceholder(isin: string) =
        Assert.DoesNotContain("Uncategorised", this.CategoryFormOf isin)

    [<Then("the category form of (\\S+) offers the categories Cash, Bonds, Stocks, Gold and CTA")>]
    member this.ThenTheFormOffersTheCategories(isin: string) =
        let options =
            [ for matched in Regex.Matches(this.CategoryFormOf isin, "<option[^>]*value=\"([^\"]+)\"[^>]*>([^<]*)</option>") ->
                  matched.Groups.[1].Value, matched.Groups.[2].Value ]

        Assert.Equal<(string * string) list>(
            [ "Cash", "Cash"; "Bonds", "Bonds"; "Stocks", "Stocks"; "Gold", "Gold"; "Cta", "CTA" ],
            options
        )

    [<Then("the category form of (\\S+) has (Cash|Bonds|Stocks|Gold|Cta) selected")>]
    member this.ThenTheFormHasSelected(isin: string, category: string) =
        let selected =
            [ for matched in Regex.Matches(this.CategoryFormOf isin, "<option[^>]*>") do
                  if matched.Value.Contains "selected" then
                      yield matched.Value ]

        match selected with
        | [ only ] -> Assert.Contains(sprintf "value=\"%s\"" category, only)
        | other -> failwithf "Expected exactly %s selected but found %A" category other

    [<Then("the web security (\\S+) has the category (Cash|Bonds|Stocks|Gold|Cta)")>]
    member this.ThenTheWebSecurityHasTheCategory(isin: string, category: string) =
        Assert.Equal(Some(categoryOf category), (this.StoredSecurity isin) |> Option.bind (fun security -> security.Category))

    [<Then("the web security (\\S+) has no category")>]
    member this.ThenTheWebSecurityHasNoCategory(isin: string) =
        Assert.Equal(None, (this.StoredSecurity isin) |> Option.bind (fun security -> security.Category))
