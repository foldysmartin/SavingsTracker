namespace SavingsTracker.Tests

open System
open System.Globalization
open System.Net
open System.Net.Http
open System.Text.RegularExpressions
open System.Threading
open System.Threading.Tasks
open global.Xunit
open Microsoft.AspNetCore.Builder
open Microsoft.AspNetCore.Hosting
open Microsoft.AspNetCore.TestHost
open Microsoft.Extensions.DependencyInjection
open TickSpec
open SavingsTracker.Persistence
open SavingsTracker.InMemoryBus
open SavingsTracker.Broker
open SavingsTracker.Shared
open SavingsTracker.Web

/// Forwards cookies between requests. TestServer keeps no cookie jar, so without this the
/// antiforgery cookie would be lost between a GET and the POST that follows it.
type private CookieHandler(inner: HttpMessageHandler) =
    inherit DelegatingHandler(inner)

    let jar = CookieContainer()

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

/// Builds the web application in process over a database of its own, so a scenario's writes and
/// its rate limiter state are both isolated.
type WebFixture() =
    let connection, bus =
        let path =
            IO.Path.Combine(IO.Path.GetTempPath(), sprintf "savingstracker-web-%s.db" (Guid.NewGuid().ToString "N"))

        let opened = Persistence.openConnection (ConnectionString path)
        let bus = InMemoryBus.create ()

        bus.subscribe<TransactionsWritten, OverviewError> (fun database written ->
            Overview.update database written.AccountId written.Transactions)

        let work = opened.beginTransaction ()
        work.Database.execute (Transactions.schemaScript, []) |> ignore
        work.Database.execute (Overview.schemaScript, []) |> ignore
        work.commit ()

        opened, bus

    let database = AppDatabase(connection, bus)

    let application =
        let builder = WebApplication.CreateBuilder()
        builder.WebHost.UseTestServer() |> ignore
        Program.configureServices builder.Services database
        builder.Services.AddAntiforgery() |> ignore

        let app = builder.Build()
        Program.configureApp app
        app.StartAsync().GetAwaiter().GetResult() |> ignore
        app

    let client =
        let handler = new CookieHandler(application.GetTestServer().CreateHandler())
        let client = new HttpClient(handler)
        client.BaseAddress <- Uri "http://localhost/"
        client.Timeout <- TimeSpan.FromSeconds 30.0
        client

    let mutable lastPage = ""
    let mutable lastStatus = 0
    let mutable lastLocation = ""

    member _.Database = database

    member _.Connection = connection

    member _.Bus = bus

    member _.LastPage
        with get () = lastPage
        and set value = lastPage <- value

    member _.LastStatus
        with get () = lastStatus
        and set value = lastStatus <- value

    member _.LastLocation
        with get () = lastLocation
        and set value = lastLocation <- value

    /// Fetches a path without following redirects, returning the status, body and location header.
    member _.GetWithLocation(path: string) =
        task {
            let! response = client.GetAsync path
            let! html = response.Content.ReadAsStringAsync()

            let location =
                match response.Headers.Location with
                | null -> ""
                | value -> value.ToString()

            return int response.StatusCode, html, location
        }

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
            use content = new FormUrlEncodedContent(fields |> List.map (fun (name, value) -> Collections.Generic.KeyValuePair(name, value)))
            let request = new HttpRequestMessage(HttpMethod.Post, path, Content = content)
            let! response = client.SendAsync request
            let! html = response.Content.ReadAsStringAsync()
            return int response.StatusCode, html
        }

    /// Posts a multipart form carrying one file and returns the status and body.
    member _.PostFile(path: string, fieldName: string, fileName: string, text: string, fields: (string * string) list) =
        task {
            use content = new MultipartFormDataContent()

            for (name, value) in fields do
                content.Add(new StringContent(value), name)

            content.Add(new StringContent(text), fieldName, fileName)

            let request = new HttpRequestMessage(HttpMethod.Post, path, Content = content)
            let! response = client.SendAsync request
            let! html = response.Content.ReadAsStringAsync()
            return int response.StatusCode, html
        }

    /// The antiforgery token the given page carries, or a failure when it has none.
    member _.TokenOf(html: string) =
        let matched = Regex.Match(html, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")

        if matched.Success then
            matched.Groups.[1].Value
        else
            failwithf "The page carries no antiforgery token. It rendered: %s" (html.Substring(0, min 400 html.Length))

/// Steps for the web features. TickSpec builds this once per scenario, so each scenario gets a
/// fresh application.
type TestHostSteps() =
    let web = new WebFixture()

    let mutable accountId =
        AccountId.parse "Broker Steps" |> Result.defaultWith (fun reason -> failwith reason)

    let brokerOf (name: string) =
        AccountId.parse name |> Result.defaultWith (fun reason -> failwith reason)

    let money (text: string) =
        Money.parse SEK text |> Result.defaultWith (fun reason -> failwith reason)

    let dateOf (text: string) =
        DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture)

    let apply (transactions: Transaction list) =
        let work = web.Connection.beginTransaction ()

        match Transactions.apply (fun message -> web.Bus.send work.Database message) work.Database accountId transactions with
        | Ok _ -> work.commit ()
        | Error error ->
            work.rollback ()
            failwithf "The transactions could not be applied: %A" error

    [<Given("a web broker named \"([^\"]+)\"")>]
    member _.GivenAWebBroker(name: string) = accountId <- brokerOf name

    [<Given("the web broker has a deposit of ([\\d.]+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.GivenTheWebBrokerHasADeposit(amount: string, date: string) =
        apply [ Deposit(dateOf date, money amount) ]

    [<Given("the web broker has a buy of ISIN (\\S+) on (\\d{4}-\\d{2}-\\d{2}) for cost ([\\d.]+)")>]
    member _.GivenTheWebBrokerHasABuy(isin: string, date: string, cost: string) =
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

    [<When("I open the brokers list")>]
    member _.WhenIOpenTheBrokersList() =
        let status, html = (web.Get "/").Result
        Assert.Equal(200, status)
        web.LastPage <- html

    [<When("I request a new broker named \"([^\"]+)\"")>]
    member _.WhenIRequestANewBroker(name: string) =
        let status, html, location = (web.GetWithLocation(sprintf "/brokers?new=%s" (Uri.EscapeDataString name))).Result
        web.LastStatus <- status
        web.LastLocation <- location
        web.LastPage <- html

    [<Then("the response redirects to \"([^\"]+)\"")>]
    member _.ThenTheResponseRedirectsTo(location: string) =
        Assert.InRange(web.LastStatus, 300, 399)
        Assert.Equal(location, web.LastLocation)

    [<Then("the row for \"([^\"]+)\" shows (\\d+) securities")>]
    member _.ThenTheRowShows(name: string, count: int) =
        // The row is the one carrying the broker's link; its last cell holds the security count.
        let pattern = sprintf "<a[^>]*href=\"/brokers/[^\"]*\"[^>]*>%s</a>.*?<td[^>]*>(\\d+)</td>" (Regex.Escape name)
        let matched = Text.RegularExpressions.Regex.Match(web.LastPage, pattern, Text.RegularExpressions.RegexOptions.Singleline)

        Assert.True(matched.Success, sprintf "No row for %s in the brokers list: %s" name web.LastPage)
        Assert.Equal(count, Int32.Parse(matched.Groups.[1].Value, CultureInfo.InvariantCulture))


    [<Given("the broker has a deposit of ([\\d.]+) on (\\d{4}-\\d{2}-\\d{2})")>]
    member _.GivenTheBrokerHasADeposit(amount: string, date: string) =
        let money =
            Money.parse SEK amount |> Result.defaultWith (fun reason -> failwith reason)

        apply [ Deposit(DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture), money) ]

    [<Given("the broker has a buy of ISIN (\\S+) on (\\d{4}-\\d{2}-\\d{2}) for cost ([\\d.]+)")>]
    member _.GivenTheBrokerHasABuy(isin: string, date: string, cost: string) =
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
        // Compare on the text the browser shows, so HTML-encoded characters still match.
        let rendered = System.Net.WebUtility.HtmlDecode web.LastPage
        Assert.Contains(amount, rendered)

    [<Then("the page shows a security row for \"([^\"]+)\"")>]
    member _.ThenThePageShowsASecurityRow(isin: string) =
        Assert.Contains(sprintf ">%s<" isin, web.LastPage)

    [<Given("the home page has been opened")>]
    member _.GivenTheHomePageHasBeenOpened() =
        let status, html = (web.Get "/").Result
        Assert.Equal(200, status)
        web.LastPage <- html

    [<Given("a web broker named \"([^\"]+)\" exists and its page has been opened")>]
    member _.GivenABrokerPageHasBeenOpened(name: string) =
        accountId <- brokerOf name
        let status, html = (web.Get(sprintf "/brokers/%s" (Uri.EscapeDataString name))).Result
        Assert.Equal(200, status)
        web.LastPage <- html

    [<When("I post the CSV file")>]
    member _.WhenIPostTheCsvFile(text: string) =
        let token = web.TokenOf web.LastPage
        let path = sprintf "/brokers/%s/import" (Uri.EscapeDataString(AccountId.value accountId))
        let status, html = (web.PostFile(path, "file", "export.csv", text, [ "__RequestVerificationToken", token ])).Result
        Assert.Equal(200, status)
        web.LastPage <- html

    [<Then("the page reports \"([^\"]+)\"")>]
    member _.ThenThePageReports(text: string) =
        let rendered = System.Net.WebUtility.HtmlDecode web.LastPage
        Assert.Contains(text, rendered)

    [<Then("the page does not report \"([^\"]+)\"")>]
    member _.ThenThePageDoesNotReport(text: string) =
        let rendered = System.Net.WebUtility.HtmlDecode web.LastPage
        Assert.DoesNotContain(text, rendered)

    [<When("I open the broker page for \"([^\"]*)\"")>]
    member _.WhenIOpenTheBrokerPage(name: string) =
        let path =
            if System.String.IsNullOrEmpty name then "/brokers/"
            else sprintf "/brokers/%s" (Uri.EscapeDataString name)

        let status, html = (web.Get path).Result
        web.LastStatus <- status
        web.LastPage <- html

    [<Then("the response is 404")>]
    member _.ThenTheResponseIs404() = Assert.Equal(404, web.LastStatus)

    [<Then("the response is 403")>]
    member _.ThenTheResponseIs403() = Assert.Equal(403, web.LastStatus)

    [<When("I open the home page")>]
    member _.WhenIOpenTheHomePage() =
        let status, html = (web.Get "/").Result
        Assert.Equal(200, status)
        web.LastPage <- html

    [<Then("the page is titled \"([^\"]+)\"")>]
    member _.ThenThePageIsTitled(pageTitle: string) =
        Assert.Contains(sprintf "<title>%s</title>" pageTitle, web.LastPage)

    [<When("I open the transactions page for \"([^\"]+)\"")>]
    member _.WhenIOpenTheTransactionsPage(name: string) =
        let status, html = (web.Get(sprintf "/brokers/%s/transactions" (Uri.EscapeDataString name))).Result
        web.LastStatus <- status
        web.LastPage <- html

    /// Opens the broker's page, so the scenario has a token, then posts the CSV to that broker.
    member private _.ImportInto(name: string, text: string) =
        accountId <- brokerOf name
        let slug = Uri.EscapeDataString(AccountId.value accountId)
        let status, page = (web.Get(sprintf "/brokers/%s" slug)).Result
        Assert.Equal(200, status)
        web.LastPage <- page
        let token = web.TokenOf page
        let postStatus, html = (web.PostFile(sprintf "/brokers/%s/import" slug, "file", "export.csv", text, [ "__RequestVerificationToken", token ])).Result
        Assert.Equal(200, postStatus)
        web.LastPage <- html

    [<When("I import the CSV into \"([^\"]+)\"")>]
    member this.WhenIImportTheCsvInto(name: string, text: string) = this.ImportInto(name, text)

    [<When("I import an empty file into \"([^\"]+)\"")>]
    member this.WhenIImportAnEmptyFileInto(name: string) =
        this.ImportInto(name, "Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN\n")

    [<Then("the web broker \"([^\"]+)\" has cash ([-\\d.]+)")>]
    member _.ThenTheWebBrokerHasCash(name: string, cash: string) =
        let expected = Decimal.Parse(cash, NumberStyles.Number, CultureInfo.InvariantCulture)
        let broker = Overview.read (Connection.readDatabase web.Connection) (brokerOf name)
        Assert.Equal(expected, Money.value broker.Cash)

    /// Posts the table's fields as a manual transaction, filling every field the table omits with
    /// an empty string. Binding is strict about missing fields, and the form always sends them all.
    member private _.AddTransactionInto(name: string, fields: (string * string) list) =
        accountId <- brokerOf name
        let slug = Uri.EscapeDataString(AccountId.value accountId)
        let status, page = (web.Get(sprintf "/brokers/%s" slug)).Result
        Assert.Equal(200, status)
        web.LastPage <- page
        let token = web.TokenOf page
        let known = [ "__RequestVerificationToken"; "kind"; "isin"; "date"; "quantity"; "price"; "amount"; "fee"; "tax"; "adrFee"; "currency" ]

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
            |> List.tryFind (fun (name, _) -> System.String.Equals(name, key, StringComparison.OrdinalIgnoreCase))
            |> Option.map snd
            |> Option.defaultValue ""

        let complete = known |> List.map (fun key -> key, valueOf key)
        let postStatus, html = (web.PostForm(sprintf "/brokers/%s/transactions" slug, complete)).Result
        Assert.Equal(200, postStatus)
        web.LastPage <- html

    [<When("I add a transaction to \"([^\"]+)\"")>]
    member this.WhenIAddATransactionTo(name: string, table: TickSpec.Table) =
        // The table names its fields across the header and gives their values in the first row.
        let fields =
            match table.Rows with
            | [| row |] -> Array.zip table.Header row |> List.ofArray
            | _ -> failwith "The transaction table must hold exactly one row of values."

        this.AddTransactionInto(name, fields)

    [<When("I post a manual transaction to \"([^\"]+)\" without a token")>]
    member this.WhenIPostWithoutAToken(name: string) =
        accountId <- brokerOf name
        let slug = Uri.EscapeDataString(AccountId.value accountId)
        (web.Get(sprintf "/brokers/%s" slug)).Result |> ignore
        let fields = [ "kind", "Deposit"; "date", "2025-09-01"; "amount", "1.00"; "currency", "SEK" ]
        let status, _ = (web.PostForm(sprintf "/brokers/%s/transactions" slug, fields)).Result
        web.LastStatus <- status

    [<When("I post six manual transactions to \"([^\"]+)\"")>]
    member this.WhenIPostSixManualTransactions(name: string) =
        accountId <- brokerOf name
        let slug = Uri.EscapeDataString(AccountId.value accountId)
        let _, page = (web.Get(sprintf "/brokers/%s" slug)).Result
        let token = web.TokenOf page
        let fields = [ "__RequestVerificationToken", token; "kind", "Deposit"; "date", "2025-09-01"; "amount", "1.00"; "currency", "SEK" ]

        let statuses =
            [ for _ in 1 .. 6 -> (web.PostForm(sprintf "/brokers/%s/transactions" slug, fields)).Result |> fst ]

        web.LastStatus <- List.last statuses

    [<When("I post two imports to \"([^\"]+)\"")>]
    member this.WhenIPostTwoImports(name: string) =
        accountId <- brokerOf name
        let slug = Uri.EscapeDataString(AccountId.value accountId)
        let _, page = (web.Get(sprintf "/brokers/%s" slug)).Result
        let token = web.TokenOf page
        let csv = "Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN\n"

        let statuses =
            [
                for _ in 1 .. 2 ->
                    (web.PostFile(sprintf "/brokers/%s/import" slug, "file", "export.csv", csv, [ "__RequestVerificationToken", token ])).Result
                    |> fst
            ]

        web.LastStatus <- List.last statuses

    [<Then("the last manual response is 429")>]
    member _.ThenTheLastManualResponseIs429() = Assert.Equal(429, web.LastStatus)

    [<Then("the last import response is 429")>]
    member _.ThenTheLastImportResponseIs429() = Assert.Equal(429, web.LastStatus)
