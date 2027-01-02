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
open Microsoft.AspNetCore.Identity
open Microsoft.AspNetCore.Builder
open Microsoft.Extensions.Configuration
open Microsoft.Extensions.Logging
open Microsoft.Net.Http.Headers
open TickSpec
open SavingsTracker.Shared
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
type LoginSteps(scenario: ScenarioDatabase) =
    /// The app, started by the first step that needs it, so an earlier step can choose the database.
    let mutable host = lazy (scenario.StoppingAtEnd(new WebFixture(SignedOut, scenario.Tracker)))

    let savingsAccount = AccountPages.addressFor ("Anna", "Nest Egg")
    let currentAccount = AccountPages.addressFor ("Anna", "Wallet")
    let heldSecurity = "US0378331005"

    let mutable answer: Answer option = None
    /// The page the visitor can take an antiforgery token from: the login page while signed out.
    let mutable tokenPage = "/login"

    let mutable storedBefore: Map<string, string> = Map.empty
    let mutable outsideRequestsBefore = 0
    let mutable settings: (string * string) list = []
    let mutable checkedSettings: Result<Api.LoginSettings, string list> option = None
    let mutable appExit: AppExit option = None
    let mutable enteredCode = ""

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
                    Location = response.Headers.Location |> Option.ofObj |> Option.map _.OriginalString |> Option.defaultValue ""
                    Page = response.Content.ReadAsStringAsync().Result
                    Cookies = cookies
                }

    /// The antiforgery token of the form on the given page, as a field to post.
    let tokenField (page: string) =
        let _, html = host.Value.Get(page).Result
        "__RequestVerificationToken", host.Value.TokenOf html

    /// The return address the login page carries in its hidden field.
    let returnAddressOf (page: string) =
        let input = Regex.Match(page, "<input type=\"hidden\" name=\"returnUrl\" value=\"([^\"]*)\"")
        Assert.True(input.Success, "The login page carries no return address.")
        WebUtility.HtmlDecode input.Groups[1].Value

    /// Submits the form of a login page that is already open. Like the form itself, it posts to the
    /// address without a query.
    let submitOpenForm (loginAddress: string) (page: string) (returnAddress: string) (fields: (string * string) list) =
        let hidden = [ "__RequestVerificationToken", host.Value.TokenOf page; "returnUrl", returnAddress ]
        keep (host.Value.PostForResponse(loginAddress, hidden @ fields).Result)

    let submitSignIn (loginAddress: string) (fields: (string * string) list) =
        let _, page = host.Value.Get(loginAddress).Result
        submitOpenForm loginAddress page (returnAddressOf page) fields

    let correctFields =
        [ "username", TestCredentials.username; "password", TestCredentials.password ]

    let signInAs (username: string) (password: string) =
        submitSignIn "/login" [ "username", username; "password", password ]

    let restart (changedSettings: (string * string) list) =
        let restarted = scenario.StoppingAtEnd(host.Value.Restarted changedSettings)
        host <- lazy restarted

    let lastUsedStepFile () =
        Path.Combine(host.Value.DataFolder, "last-used-step")

    /// A code that no step around the current one has.
    let wrongCode () =
        let nearbyCodes = List.map (TestCredentials.codeAt host.Value.Now) [ -2L .. 2L ]
        [ "000000"; "111111"; "222222"; "333333"; "444444"; "555555" ] |> List.find (fun code -> not (List.contains code nearbyCodes))

    let signInWithCode (password: string) (code: string) =
        enteredCode <- code
        submitSignIn "/login" [ "username", TestCredentials.username; "password", password; "code", code ]

    let loggedErrors () =
        host.Value.Logged |> List.filter (fun entry -> entry.Level = LogLevel.Error)

    let loginCookies () =
        (lastAnswer ()).Cookies |> List.filter (fun cookie -> cookie.Name.Value = "SavingsTracker.Auth")

    let loginCookie () = Assert.Single(loginCookies ())

    /// Every table with its rows as text, so two readings are equal when nothing was written between them.
    let readStored () : Map<string, string> =
        let database = host.Value.ReadDatabase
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

    /// Moves the clock, which decides whether prices and rates are fetched again and what they are stored as.
    let advanceDays (days: int) =
        scenario.RequireOwn()
        host.Value.AdvanceDays days

    /// Signs in and stores an account of each kind and a holding through the app's own forms, then
    /// lets a day pass and the price change, so that every form of the app has something to change.
    let storeAccounts () =
        host.Value.SignIn()
        store "/savings" [ "user", "Anna"; "name", "Nest Egg"; "currency", "SEK" ]
        store "/current" [ "user", "Anna"; "name", "Wallet"; "currency", "SEK" ]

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

        for name in [ "Nest Egg"; "Wallet" ] do
            TestAccount.ownedBy "Anna" name
            |> OverviewReading.waitFor host.Value.ReadDatabase

        host.Value.Securities.Quotes(heldSecurity, "240.00")
        advanceDays 1

    /// Posts the named form with values that would change what is stored, using the token of tokenPage.
    let submitForm (tokenPage: string) (form: string) : HttpResponseMessage =
        let submit (path: string) (fields: (string * string) list) =
            host.Value.PostForResponse(path, tokenField tokenPage :: fields).Result

        match form with
        | "current account" -> submit "/current" [ "user", "Anna"; "name", "Second Wallet"; "currency", "SEK" ]
        | "savings account" -> submit "/savings" [ "user", "Anna"; "name", "Second Egg"; "currency", "SEK" ]
        // The account's cash was never set, so it is still at version 1.
        | "cash" -> submit (currentAccount + "/cash") [ "version", "1"; "amount", "125.00" ]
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
        | "emergency cash" -> submit (AccountPages.addressForUser "Anna" + "/emergency-cash") [ "amount", "50.00" ]
        | "target allocation" -> submit "/target-allocation" [ "stocks", "60"; "cash", "40" ]
        | other -> failwithf "Unknown form %s" other

    /// Runs the app in a process of its own, because it reports through its exit
    /// code and standard error.
    let startApp (username: string) (passwordHash: string) (authenticatorSecret: string) : AppExit =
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
                    sprintf "--Authentication:AuthenticatorSecret=%s" authenticatorSecret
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

    [<Then("the visitor is asked to sign in to reach \"([^\"]*)\"")>]
    member _.ThenAskedToSignIn(address: string) =
        Assert.Equal((302, "/login?returnUrl=" + Uri.EscapeDataString address), ((lastAnswer ()).Status, (lastAnswer ()).Location))

    [<When("the visitor follows the redirect")>]
    member _.WhenFollowing() =
        keep (host.Value.GetForResponse((lastAnswer ()).Location).Result)

    [<When("the visitor fills in the open login page (correctly|wrongly)")>]
    member _.WhenFillingIn(outcome: string) =
        let page = (lastAnswer ()).Page

        let fields =
            if outcome = "correctly" then correctFields
            else [ "username", TestCredentials.username; "password", "wrong horse" ]

        submitOpenForm "/login" page (returnAddressOf page) fields

    [<When("the visitor signs in correctly after changing the return address to \"([^\"]*)\"")>]
    member _.WhenChangingTheReturnAddress(encodedAddress: string) =
        let _, page = host.Value.Get("/login").Result
        submitOpenForm "/login" page (Uri.UnescapeDataString encodedAddress) correctFields

    [<Then("the login page returns to \"([^\"]*)\"")>]
    member _.ThenTheLoginPageReturnsTo(address: string) =
        Assert.Equal(address, returnAddressOf (lastAnswer ()).Page)

    [<Then("the page links to \"([^\"]*)\" as \"([^\"]*)\"")>]
    member _.ThenThePageLinksTo(address: string, caption: string) =
        Assert.Matches(sprintf "<a href=\"%s\"[^>]*>%s</a>" address caption, (lastAnswer ()).Page)

    [<Then("the page asks \"([^\"]*)\" with a \"([^\"]*)\" button that posts to \"([^\"]*)\"")>]
    member _.ThenThePageAsks(question: string, caption: string, address: string) =
        let page = (lastAnswer ()).Page
        Assert.Contains(question, page)
        Assert.Matches(sprintf "<form method=\"post\" action=\"%s\"[\\s\\S]*<button type=\"submit\"[^>]*>%s</button>" address caption, page)

    [<When("the visitor signs out")>]
    member _.WhenSigningOut() =
        keep (host.Value.PostForResponse("/logout", [ tokenField "/logout" ]).Result)

    [<When("the visitor signs out without a token")>]
    member _.WhenSigningOutWithoutAToken() =
        keep (host.Value.PostForResponse("/logout", []).Result)

    [<When("the app restarts with the same settings")>]
    member _.WhenRestarting() =
        restart []

    [<When("the app restarts with a different (username|password hash|authenticator secret)")>]
    member _.WhenRestartingWithADifferent(setting: string) =
        let changed =
            match setting with
            | "username" -> "Authentication:Username", "another-saver"
            // The salt is random, so this differs from the configured hash of the same password.
            | "password hash" -> "Authentication:PasswordHash", PasswordHasher<string>().HashPassword("", TestCredentials.password)
            | _ -> "Authentication:AuthenticatorSecret", "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"

        restart [ changed ]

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

        // The snapshot covers every table, which delivering a message changes.
        MessageQueue.waitUntilHandled host.Value.Connection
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
    member _.GivenDaysHavePassed(days: int) = advanceDays days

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
        settings <-
            [
                "Authentication:Username", username
                "Authentication:PasswordHash", passwordHash
                "Authentication:AuthenticatorSecret", TestCredentials.authenticatorSecret
            ]

    [<Given("login settings with usable credentials")>]
    member this.GivenUsableSettings() =
        this.GivenLoginSettings(TestCredentials.username, TestCredentials.passwordHash)

    [<Given("login settings with the username \"([^\"]*)\" and the authenticator secret \"([^\"]*)\"")>]
    member _.GivenSettingsWithASecret(username: string, authenticatorSecret: string) =
        settings <-
            [
                "Authentication:Username", username
                "Authentication:PasswordHash", TestCredentials.passwordHash
                "Authentication:AuthenticatorSecret", authenticatorSecret
            ]

    [<When("the login settings are checked in (Development|Production|Staging)")>]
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

    [<Then("the problems are \"([^\"]+)\" and \"([^\"]+)\"")>]
    member _.ThenTheProblemsAre(first: string, second: string) =
        match checkedSettings with
        | Some(Error problems) -> Assert.Equal<string list>([ first; second ], problems)
        | _ -> failwith "The settings were accepted."

    [<Then("there are no problems")>]
    member _.ThenThereAreNoProblems() =
        match checkedSettings with
        | Some(Ok _) -> ()
        | Some(Error problems) -> failwithf "The settings have problems: %A" problems
        | None -> failwith "The settings have not been checked."

    [<When("the app is started with the username \"([^\"]*)\" and the password hash \"([^\"]*)\"")>]
    member _.WhenTheAppIsStarted(username: string, passwordHash: string) =
        appExit <- Some(startApp username passwordHash TestCredentials.authenticatorSecret)

    [<When("the app is started in Production without an authenticator secret")>]
    member _.WhenTheAppIsStartedWithoutASecret() =
        appExit <- Some(startApp TestCredentials.username TestCredentials.passwordHash "")

    [<Then("the app exits with code (\\d+)")>]
    member _.ThenTheAppExits(code: int) = Assert.Equal(code, (lastExit ()).Code)

    [<Then("the app writes only \"([^\"]+)\" to standard error")>]
    member _.ThenTheAppWrites(problem: string) =
        Assert.Equal(problem, (lastExit ()).StandardError.Trim())

    [<Then("the app has not created a database")>]
    member _.ThenNoDatabase() =
        Assert.False(Directory.Exists (lastExit ()).DataFolder)

    [<Given("the app asks for an authenticator code")>]
    member _.GivenTheAppAsksForACode() =
        restart [ "Authentication:AuthenticatorSecret", TestCredentials.authenticatorSecret ]

    [<Then("the code field shows a number pad and is empty")>]
    member _.ThenTheCodeFieldIsEmpty() =
        let input = Regex.Match((lastAnswer ()).Page, "<input\\b[^>]*name=\"code\"[^>]*>")
        Assert.Contains("inputmode=\"numeric\"", input.Value)
        Assert.DoesNotContain("value=", input.Value)

    [<Then("the login page has no code field")>]
    member _.ThenNoCodeField() =
        Assert.DoesNotContain("name=\"code\"", (lastAnswer ()).Page)

    [<When("the visitor signs in with (the current|the next|a wrong|the same|an empty) code")>]
    member _.WhenSigningInWithACode(choice: string) =
        match choice with
        | "the current" -> TestCredentials.codeAt host.Value.Now 0L
        | "the next" -> TestCredentials.codeAt host.Value.Now 1L
        | "a wrong" -> wrongCode ()
        | "the same" -> enteredCode
        | _ -> ""
        |> signInWithCode TestCredentials.password

    [<When("the visitor signs in with a wrong password and the current code")>]
    member _.WhenSigningInWithAWrongPassword() =
        signInWithCode "wrong horse" (TestCredentials.codeAt host.Value.Now 0L)

    [<Given("the visitor has entered a wrong code (\\d+) times")>]
    member _.GivenWrongCodes(count: int) =
        for _ in 1..count do
            signInWithCode TestCredentials.password (wrongCode ())

    [<Given("the last-used-step file is damaged")>]
    member _.GivenADamagedStepFile() =
        File.WriteAllText(lastUsedStepFile (), "damaged")

    [<Given("the last-used-step file has no step yet")>]
    member _.GivenNoStepFile() =
        Assert.False(File.Exists(lastUsedStepFile ()))

    // A folder in the file's place makes writing fail for every account, also for root.
    [<Given("the last-used-step file cannot be written")>]
    member _.GivenAnUnwritableStepFile() =
        Directory.CreateDirectory(lastUsedStepFile ()) |> ignore

    [<When("the last-used-step file is deleted")>]
    member _.WhenTheStepFileIsDeleted() = File.Delete(lastUsedStepFile ())

    [<Then("the last-used-step file beside the database holds a step")>]
    member _.ThenTheStepFileHoldsAStep() =
        Assert.Matches("^[0-9]+$", File.ReadAllText(lastUsedStepFile ()))

    [<Then("there is no last-used-step file beside the database")>]
    member _.ThenNoStepFile() =
        Assert.False(File.Exists(lastUsedStepFile ()))

    [<Then("one error is logged that names the last-used-step file and says to delete it")>]
    member _.ThenTheDamagedFileIsLogged() =
        let entry = Assert.Single(loggedErrors ())
        Assert.Contains(lastUsedStepFile (), entry.Message)
        Assert.Contains("Delete the file", entry.Message)

    [<Then("one error is logged that names the last-used-step file and says why access failed")>]
    member _.ThenTheFailedWriteIsLogged() =
        let entry = Assert.Single(loggedErrors ())
        Assert.Contains(lastUsedStepFile (), entry.Message)
        Assert.Contains("is denied", entry.Message)

    [<Then("the log never mentions the entered code or the authenticator secret")>]
    member _.ThenTheLogKeepsTheCodeSecret() =
        Assert.NotEmpty enteredCode

        for hidden in [ enteredCode; TestCredentials.authenticatorSecret ] do
            Assert.All(host.Value.Logged, fun entry -> Assert.DoesNotContain(hidden, sprintf "%s %O" entry.Message entry.Error))
