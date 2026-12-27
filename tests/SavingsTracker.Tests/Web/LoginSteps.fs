namespace SavingsTracker.Tests

open System
open System.Collections.Generic
open System.Diagnostics
open System.IO
open System.Net
open System.Net.Http
open System.Text.RegularExpressions
open System.Threading.Tasks
open global.Xunit
open Microsoft.AspNetCore.Builder
open Microsoft.Extensions.Configuration
open Microsoft.Extensions.Logging
open Microsoft.Net.Http.Headers
open TickSpec
open SavingsTracker.Persistence

/// What one request to the login host came back with.
type private Answer =
    {
        Status: int
        Location: string
        Page: string
        Cookies: SetCookieHeaderValue list
    }

/// How the app ended when it was started as a process of its own.
type private AppExit =
    {
        Code: int
        StandardError: string
        DataFolder: string
    }

/// Steps for the login. The visitor starts signed out, and the login follows the scenario's clock.
type LoginSteps() =
    let host = lazy (WebFixture SignedOut)

    let savingsAccount = "/accounts/Nest%20Egg"
    let currentAccount = "/accounts/Wallet"
    let heldSecurity = "US0378331005"

    let mutable answer: Answer option = None
    /// The page the visitor can take an antiforgery token from: the login page while signed out.
    let mutable tokenPage = "/login"

    let mutable storedBefore: Map<string, string> = Map.empty
    let mutable outsideRequestsBefore = 0
    let mutable settings: (string * string) list = []
    let mutable checkedSettings: Result<Api.LoginSettings, string list> option = None
    let mutable appExit: AppExit option = None

    let lastAnswer () =
        answer |> Option.defaultWith (fun () -> failwith "The visitor has not made a request.")

    let lastExit () =
        appExit |> Option.defaultWith (fun () -> failwith "The app has not been started.")

    let keep (response: HttpResponseMessage) =
        let cookies =
            [
                for header in response.Headers do
                    if header.Key = HeaderNames.SetCookie then
                        yield! SetCookieHeaderValue.ParseList(ResizeArray header.Value)
            ]

        answer <-
            Some
                {
                    Status = int response.StatusCode
                    Location = response.Headers.Location |> Option.ofObj |> Option.map string |> Option.defaultValue ""
                    Page = response.Content.ReadAsStringAsync().Result
                    Cookies = cookies
                }

    /// The antiforgery token of the form on the given page, as a field to post.
    let tokenField (page: string) =
        let _, html = host.Value.Get(page).Result
        "__RequestVerificationToken", host.Value.TokenOf html

    let submitSignIn (loginAddress: string) (fields: (string * string) list) =
        keep (host.Value.PostForResponse(loginAddress, tokenField loginAddress :: fields).Result)

    let correctFields =
        [ "username", TestCredentials.username; "password", TestCredentials.password ]

    let signInAs (username: string) (password: string) =
        submitSignIn "/login" [ "username", username; "password", password ]

    let loginCookies () =
        (lastAnswer ()).Cookies |> List.filter (fun cookie -> cookie.Name.Value = "SavingsTracker.Auth")

    let loginCookie () = Assert.Single(loginCookies ())

    /// Every table with its rows as text, so two readings are equal when nothing was written between them.
    let readStored () : Map<string, string> =
        let database = Connection.readDatabase host.Value.Connection
        let rowText (row: Row) = row |> Map.toList |> List.map (fun (field, value) -> sprintf "%s=%O" field value) |> String.concat ";"

        database.query ("SELECT name FROM sqlite_master WHERE type = 'table'", [])
        |> List.map (fun row ->
            let table = string row["name"]
            table, database.query (sprintf "SELECT * FROM \"%s\"" table, []) |> List.map rowText |> String.concat "\n")
        |> Map.ofList

    let outsideRequests () =
        host.Value.StubRequestCount + host.Value.Securities.RequestCount

    /// The manual-entry form's fields. The form always sends all of them, so the rest are empty.
    let transactionFields (filled: (string * string) list) =
        let values = Map.ofList filled

        [ "kind"; "isin"; "date"; "quantity"; "price"; "amount"; "fee"; "tax"; "adrFee"; "currency" ]
        |> List.map (fun name -> name, values |> Map.tryFind name |> Option.defaultValue "")

    let store (path: string) (fields: (string * string) list) =
        let status, page = host.Value.PostForm(path, tokenField "/" :: fields).Result
        Assert.True((status = 200), sprintf "Posting to %s answered %d: %s" path status page)

    /// Signs in and stores an account of each kind and a holding through the app's own forms, then
    /// lets a day pass and the price change, so that every form of the app has something to change.
    let storeAccounts () =
        host.Value.SignIn()
        store "/savings" [ "name", "Nest Egg"; "currency", "SEK" ]
        store "/current" [ "name", "Wallet"; "currency", "SEK" ]

        transactionFields [
            "kind", "Buy"
            "isin", heldSecurity
            "date", "2025-09-01"
            "quantity", "5"
            "price", "10.00"
            "amount", "50.00"
            "currency", "SEK"
        ]
        |> store (savingsAccount + "/transactions")

        host.Value.Securities.Quotes(heldSecurity, "240.00")
        host.Value.AdvanceDays 1

    /// Posts the named form with values that would change what is stored, using the token of tokenPage.
    let submitForm (tokenPage: string) (form: string) : HttpResponseMessage =
        let submit (path: string) (fields: (string * string) list) =
            host.Value.PostForResponse(path, tokenField tokenPage :: fields).Result

        match form with
        | "current account" -> submit "/current" [ "name", "Second Wallet"; "currency", "SEK" ]
        | "savings account" -> submit "/savings" [ "name", "Second Egg"; "currency", "SEK" ]
        | "cash" -> submit (currentAccount + "/cash") [ "amount", "125.00" ]
        | "transaction" ->
            transactionFields [ "kind", "Deposit"; "date", "2025-09-02"; "amount", "75.00"; "currency", "SEK" ]
            |> submit (savingsAccount + "/transactions")
        | "import" ->
            let export =
                "Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN\n"
                + "2025-07-15;Köp;10;10,00;-100,00;SEK;;US0378331005\n"

            host.Value.PostFileForResponse(savingsAccount + "/import", "file", "export.csv", export, [ tokenField tokenPage ]).Result
        | "security category" -> submit (sprintf "/securities/%s/category" heldSecurity) [ "category", "Stocks" ]
        | "price refresh" -> submit "/prices/refresh" []
        | "rates refresh" -> submit "/rates/refresh" []
        | other -> failwithf "Unknown form %s" other

    /// Runs the app in a process of its own, because it reports through its exit
    /// code and standard error.
    let startApp (username: string) (passwordHash: string) : AppExit =
        let dataFolder =
            Path.Combine(Path.GetTempPath(), sprintf "savingstracker-start-%s" (Guid.NewGuid().ToString "N"))

        let start =
            ProcessStartInfo(
                "dotnet",
                [
                    Path.Combine(AppContext.BaseDirectory, "SavingsTracker.Web.dll")
                    "--environment=Production"
                    "--urls=http://127.0.0.1:0"
                    sprintf "--Storage:DatabasePath=%s" (Path.Combine(dataFolder, "savingstracker.db"))
                    sprintf "--Authentication:Username=%s" username
                    sprintf "--Authentication:PasswordHash=%s" passwordHash
                ],
                RedirectStandardError = true,
                RedirectStandardOutput = true
            )

        use app =
            Process.Start start
            |> Option.ofObj
            |> Option.defaultWith (fun () -> failwith "The app could not be started.")

        let standardError = app.StandardError.ReadToEndAsync()
        let standardOutput = app.StandardOutput.ReadToEndAsync()

        if not (app.WaitForExit(TimeSpan.FromSeconds 60.0)) then
            app.Kill()
            failwith "The app kept running."

        Task.WaitAll(standardError, standardOutput)

        {
            Code = app.ExitCode
            StandardError = standardError.Result
            DataFolder = dataFolder
        }

    [<When("the visitor opens \"([^\"]*)\"")>]
    member _.WhenOpening(path: string) = keep (host.Value.GetForResponse(path).Result)

    [<Then("the visitor is redirected to \"([^\"]*)\"")>]
    member _.ThenRedirected(location: string) =
        Assert.Equal((302, location), ((lastAnswer ()).Status, (lastAnswer ()).Location))

    [<Then("the login host answers (\\d+)")>]
    member _.ThenAnswers(status: int) =
        Assert.Equal(status, (lastAnswer ()).Status)

    [<Given("stored accounts and a visitor who is signed (in|out)")>]
    member _.GivenStoredAccounts(session: string) =
        storeAccounts ()

        if session = "in" then
            tokenPage <- "/"
        else
            host.Value.ForgetCookies()

        storedBefore <- readStored ()
        outsideRequestsBefore <- outsideRequests ()

    [<When("the visitor submits the (.+) form with a valid token")>]
    member _.WhenSubmitting(form: string) = keep (submitForm tokenPage form)

    [<Then("nothing that is stored has changed")>]
    member _.ThenNothingChanged() =
        Assert.Equal<Map<string, string>>(storedBefore, readStored ())

    [<Then("something that is stored has changed")>]
    member _.ThenSomethingChanged() =
        Assert.NotEqual<Map<string, string>>(storedBefore, readStored ())

    [<Then("no outside service was called")>]
    member _.ThenNoOutsideService() =
        Assert.Equal(outsideRequestsBefore, outsideRequests ())

    [<Then("the login page has a \"(\\w+)\" field \"(\\w+)\" that autocompletes \"([\\w-]+)\"")>]
    member _.ThenTheLoginPageHasAField(inputType: string, name: string, autocomplete: string) =
        Assert.Contains(
            sprintf "type=\"%s\" name=\"%s\" autocomplete=\"%s\"" inputType name autocomplete,
            (lastAnswer ()).Page
        )

    [<Then("the login page has no navigation")>]
    member _.ThenNoNavigation() =
        Assert.DoesNotContain("<nav", (lastAnswer ()).Page)

    [<Given("the visitor is signed in")>]
    member _.GivenSignedIn() = host.Value.SignIn()

    [<When("the visitor signs in correctly")>]
    member _.WhenSigningInCorrectly() = submitSignIn "/login" correctFields

    [<When("the visitor signs in correctly over HTTPS")>]
    member _.WhenSigningInOverHttps() =
        submitSignIn "https://localhost/login" correctFields

    [<When("the visitor signs in correctly without a token")>]
    member _.WhenSigningInWithoutAToken() =
        keep (host.Value.PostForResponse("/login", correctFields).Result)

    [<When("the visitor signs in as \"([^\"]*)\" with \"([^\"]*)\"")>]
    member _.WhenSigningInAs(username: string, password: string) = signInAs username password

    [<When("the visitor signs in without any fields")>]
    member _.WhenSigningInWithoutFields() = submitSignIn "/login" []

    [<Given("the visitor has failed to sign in (\\d+) times as \"([^\"]*)\"")>]
    member _.GivenFailedAttempts(count: int, username: string) =
        for _ in 1..count do
            signInAs username "wrong horse"

    [<Given("(\\d+) days have passed for the login")>]
    member _.GivenDaysHavePassed(days: int) = host.Value.AdvanceDays days

    [<Then("the login page reports \"([^\"]+)\"")>]
    member _.ThenTheLoginPageReports(text: string) =
        Assert.Contains(text, WebUtility.HtmlDecode (lastAnswer ()).Page)

    [<Then("the login page keeps the username \"([^\"]*)\"")>]
    member _.ThenTheUsernameIsKept(username: string) =
        let input = Regex.Match((lastAnswer ()).Page, "<input\\b[^>]*name=\"username\"[^>]*value=\"([^\"]*)\"")
        Assert.Equal(username, WebUtility.HtmlDecode input.Groups[1].Value)

    [<Then("the login page does not contain \"([^\"]*)\"")>]
    member _.ThenTheLoginPageDoesNotContain(text: string) =
        Assert.DoesNotContain(text, (lastAnswer ()).Page)

    [<Then("no login cookie is issued")>]
    member _.ThenNoCookie() = Assert.Empty(loginCookies ())

    [<Then("the login cookie lasts (\\d+) days")>]
    member _.ThenTheCookieLasts(days: int) =
        let expires = (loginCookie ()).Expires
        Assert.True(expires.HasValue, "The login cookie ends with the browser session.")
        Assert.Equal(float days, (expires.Value - DateTimeOffset.UtcNow).TotalDays, 0.01)

    [<Then("the login cookie is HttpOnly and SameSite Lax")>]
    member _.ThenTheCookieIsHidden() =
        Assert.True((loginCookie ()).HttpOnly)
        Assert.Equal(SameSiteMode.Lax, (loginCookie ()).SameSite)

    [<Then("the login cookie is marked Secure")>]
    member _.ThenTheCookieIsSecure() = Assert.True((loginCookie ()).Secure)

    [<Then("the login cookie is not marked Secure")>]
    member _.ThenTheCookieIsNotSecure() = Assert.False((loginCookie ()).Secure)

    [<Then("the folder \"([^\"]+)\" beside the database holds a key")>]
    member _.ThenTheFolderHoldsAKey(folder: string) =
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(host.Value.DataFolder, folder), "key-*.xml"))

    [<Then("the login warnings logged \"([^\"]+)\" (\\d+) times")>]
    member _.ThenTheWarningsLogged(text: string, count: int) =
        let warnings =
            host.Value.Logged
            |> List.filter (fun entry -> entry.Level = LogLevel.Warning && entry.Message.Contains text)

        Assert.Equal(count, List.length warnings)

    [<Then("the log never mentions \"([^\"]+)\"")>]
    member _.ThenTheLogNeverMentions(text: string) =
        Assert.All(host.Value.Logged, fun entry -> Assert.DoesNotContain(text, sprintf "%s %O" entry.Message entry.Error))

    [<Given("login settings with the username \"([^\"]*)\" and the password hash \"([^\"]*)\"")>]
    member _.GivenLoginSettings(username: string, passwordHash: string) =
        settings <- [ "Authentication:Username", username; "Authentication:PasswordHash", passwordHash ]

    [<Given("login settings with usable credentials")>]
    member this.GivenUsableSettings() =
        this.GivenLoginSettings(TestCredentials.username, TestCredentials.passwordHash)

    [<When("the login settings are checked in (Development|Production)")>]
    member _.WhenTheSettingsAreChecked(environment: string) =
        let builder = WebApplication.CreateBuilder(WebApplicationOptions(EnvironmentName = environment))

        builder.Configuration.AddInMemoryCollection(
            settings |> Seq.map (fun (key, value) -> KeyValuePair<string, string | null>(key, value))
        )
        |> ignore

        checkedSettings <- Some(Api.Login.loadSettings builder.Configuration builder.Environment)

    [<Then("the only problem is \"([^\"]+)\"")>]
    member _.ThenTheOnlyProblemIs(problem: string) =
        match checkedSettings with
        | Some(Error problems) -> Assert.Equal<string list>([ problem ], problems)
        | _ -> failwith "The settings were accepted."

    [<Then("there are no problems")>]
    member _.ThenThereAreNoProblems() =
        match checkedSettings with
        | Some(Ok _) -> ()
        | Some(Error problems) -> failwithf "The settings have problems: %A" problems
        | None -> failwith "The settings have not been checked."

    [<When("the app is started with the username \"([^\"]*)\" and the password hash \"([^\"]*)\"")>]
    member _.WhenTheAppIsStarted(username: string, passwordHash: string) =
        appExit <- Some(startApp username passwordHash)

    [<Then("the app exits with code (\\d+)")>]
    member _.ThenTheAppExits(code: int) = Assert.Equal(code, (lastExit ()).Code)

    [<Then("the app writes only \"([^\"]+)\" to standard error")>]
    member _.ThenTheAppWrites(problem: string) =
        Assert.Equal(problem, (lastExit ()).StandardError.Trim())

    [<Then("the app has not created a database")>]
    member _.ThenNoDatabase() =
        Assert.False(Directory.Exists (lastExit ()).DataFolder)
