namespace Api

open System
open System.IO
open System.Security.Claims
open System.Security.Cryptography
open System.Text
open System.Threading.Tasks
open Giraffe
open Microsoft.AspNetCore.Authentication
open Microsoft.AspNetCore.Authentication.Cookies
open Microsoft.AspNetCore.DataProtection
open Microsoft.AspNetCore.Http
open Microsoft.AspNetCore.Http.Extensions
open Microsoft.Extensions.Configuration
open Microsoft.Extensions.DependencyInjection
open Microsoft.Extensions.Hosting
open Microsoft.Extensions.Logging
open SavingsTracker.Authentication
open SavingsTracker.Web

/// What login needs from the configuration, already checked at startup.
type LoginSettings =
    {
        /// The username and password hash a sign-in is checked against.
        Credentials: Credentials
        /// The folder the keys that protect the login cookie are kept in.
        KeyFolder: string
        /// Changes whenever a login setting changes, which ends the logins issued before.
        Fingerprint: string
    }

/// The login: its startup check, its services, the requirement to be signed in, and the handlers of
/// the login and sign-out pages.
module Login =
    /// Names the setting that is wrong, never its value.
    let private describe (error: ConfigurationError) : string =
        match error with
        | MissingUsername -> "Authentication:Username is not set."
        | MissingPasswordHash -> "Authentication:PasswordHash is not set."
        | MalformedPasswordHash -> "Authentication:PasswordHash is not a hash made by PasswordHasher."

    /// Hashes everything directly under the Authentication section. It names no setting, so one that
    /// is added or removed later needs no change here.
    let private fingerprintOf (configuration: IConfiguration) : string =
        configuration.GetSection("Authentication").GetChildren()
        |> Seq.map (fun setting -> sprintf "%s=%s" setting.Key (string setting.Value))
        |> Seq.sort
        |> String.concat "\n"
        |> Encoding.UTF8.GetBytes
        |> SHA256.HashData
        |> Convert.ToHexString

    /// Reads the login settings, or returns one line for each problem that keeps the app from starting.
    let loadSettings (configuration: IConfiguration) (environment: IHostEnvironment) : Result<LoginSettings, string list> =
        Credentials.load configuration
        |> Result.map (fun credentials ->
            {
                Credentials = credentials
                KeyFolder = Path.Combine(DatabaseFile.folder configuration environment, "keys")
                Fingerprint = fingerprintOf configuration
            })
        |> Result.mapError (fun error -> [ describe error ])

    let private fingerprintClaim = "SavingsTracker.Fingerprint"

    /// Rejects a cookie that was issued while the login settings were different.
    let private rejectOtherFingerprint (fingerprint: string) (context: CookieValidatePrincipalContext) : Task =
        let isCurrent =
            context.Principal
            |> Option.ofObj
            |> Option.exists (fun principal -> principal.HasClaim(fingerprintClaim, fingerprint))

        if not isCurrent then
            context.RejectPrincipal()

        Task.CompletedTask

    let private configureCookie (fingerprint: string) (options: CookieAuthenticationOptions) =
        options.Cookie.Name <- "SavingsTracker.Auth"
        options.Cookie.HttpOnly <- true
        options.Cookie.SameSite <- SameSiteMode.Lax
        // The app is served over plain HTTP on localhost, where a Secure cookie may not come back.
        options.Cookie.SecurePolicy <- CookieSecurePolicy.SameAsRequest
        options.ExpireTimeSpan <- TimeSpan.FromDays 14.0
        options.SlidingExpiration <- true
        options.Events.OnValidatePrincipal <- Func<_, _>(rejectOtherFingerprint fingerprint)

    /// Registers the login cookie, the keys that protect it and the count of sign-in attempts.
    let configureServices (services: IServiceCollection) (settings: LoginSettings) : unit =
        services.AddSingleton settings |> ignore
        services.AddSingleton<LoginAttempts>(LoginAttempts.create ()) |> ignore

        services
            .AddDataProtection()
            .SetApplicationName("SavingsTracker")
            .PersistKeysToFileSystem(DirectoryInfo settings.KeyFolder)
        |> ignore

        services
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(configureCookie settings.Fingerprint)
        |> ignore

    let private accountsList = "/"

    /// The page that shows the form a request was posted from.
    let private pageOfForm (postedTo: PathString) : string =
        match postedTo.ToUriComponent().Split '/' |> List.ofArray with
        | [ ""; "accounts"; name; ("import" | "transactions" | "cash") ] -> "/accounts/" + name
        | [ ""; "securities"; _; "category" ] -> "/securities"
        | [ ""; "rates"; "refresh" ] -> "/rates"
        | _ -> accountsList

    /// Where a visitor who has to sign in first goes afterwards. A posted form is not repeated, so its
    /// visitor returns to the page that shows it.
    let private returnPathAfter (request: HttpRequest) : string =
        if HttpMethods.IsPost request.Method then
            pageOfForm request.Path
        else
            request.GetEncodedPathAndQuery()

    /// Lets a signed-in request through and sends any other to the login page.
    let requireSignIn: HttpHandler =
        requiresAuthentication (fun next ctx ->
            let returnUrl = returnPathAfter ctx.Request |> Uri.EscapeDataString
            redirectTo false ("/login?returnUrl=" + returnUrl) next ctx)

    /// Whether an address the app wrote itself can contain the character. Those addresses are encoded,
    /// so they are always printable ASCII.
    let private isAddressCharacter (character: char) : bool =
        Char.IsAscii character && not (Char.IsControl character) && character <> '\\'

    /// Keeps a submitted return address that stays inside the app and replaces any other with the
    /// accounts list. A browser reads ``//host`` and ``/\host`` as another site, and drops tabs and
    /// line breaks before it looks.
    let private safeReturnPath (returnUrl: string) : string =
        let isPathInApp = returnUrl.StartsWith '/' && not (returnUrl.StartsWith("//", StringComparison.Ordinal))

        let isLoginPage =
            match returnUrl.Split('?', '#')[0] with
            | "/login"
            | "/logout" -> true
            | _ -> false

        if isPathInApp && Seq.forall isAddressCharacter returnUrl && not isLoginPage then
            returnUrl
        else
            accountsList

    let private queriedReturnPath (ctx: HttpContext) : string =
        safeReturnPath (string ctx.Request.Query["returnUrl"])

    let private showSignInForm: HttpHandler =
        fun next ctx ->
            htmlView
                (Views.Login.loginPage
                    {
                        Token = RequestContext.csrfToken ctx
                        ReturnPath = queriedReturnPath ctx
                        Username = ""
                        Failure = None
                    })
                next
                ctx

    /// Shows the sign-in form, or sends a visitor who is already signed in on to the return address.
    let loginPageHandler: HttpHandler =
        requiresAuthentication showSignInForm
        >=> fun next ctx -> redirectTo false (queriedReturnPath ctx) next ctx

    /// Builds the sign-in from the posted form. A field the form does not carry is empty.
    let private submittedSignIn (form: IFormCollection) : SignIn =
        {
            Username = string form["username"]
            Password = string form["password"]
        }

    let private issueCookie (ctx: HttpContext) (username: string) (fingerprint: string) =
        let identity =
            ClaimsIdentity(
                [ Claim(ClaimTypes.Name, username); Claim(fingerprintClaim, fingerprint) ],
                CookieAuthenticationDefaults.AuthenticationScheme
            )

        ctx.SignInAsync(ClaimsPrincipal identity, AuthenticationProperties(IsPersistent = true))

    /// The status and the message a refused sign-in is answered with. The message does not say which
    /// field was wrong.
    let private refusal (error: SignInError) : int * string =
        match error with
        | IncorrectCredentials -> FailureClass.status InvalidInput, "The sign-in details are not correct."
        | TooManyAttempts -> StatusCodes.Status429TooManyRequests, "Too many attempts. Try again in a minute."

    /// Checks the posted sign-in. A correct one gets the login cookie and is redirected to the
    /// return address; any other sees the form again with the reason.
    let signInHandler: HttpHandler =
        fun next ctx ->
            task {
                let! form = ctx.Request.ReadFormAsync()
                let signIn = submittedSignIn form
                let returnPath = safeReturnPath (string form["returnUrl"])
                let settings = ctx.GetService<LoginSettings>()
                let now = ctx.GetService<TimeProvider>().GetUtcNow()

                match Credentials.verify settings.Credentials (ctx.GetService<LoginAttempts>()) now signIn with
                | Ok() ->
                    do! issueCookie ctx signIn.Username settings.Fingerprint
                    return! redirectTo false returnPath next ctx
                | Error error ->
                    let status, message = refusal error

                    (RequestContext.loggerOf ctx)
                        .LogWarning("A sign-in from {RemoteAddress} was refused: {Error}", ctx.Connection.RemoteIpAddress, error)

                    ctx.Response.StatusCode <- status

                    return!
                        htmlView
                            (Views.Login.loginPage
                                {
                                    Token = RequestContext.csrfToken ctx
                                    ReturnPath = returnPath
                                    Username = signIn.Username
                                    Failure = Some message
                                })
                            next
                            ctx
            }

    /// Asks whether to sign out.
    let logoutPageHandler: HttpHandler =
        fun next ctx -> htmlView (Views.Login.logoutPage (RequestContext.csrfToken ctx)) next ctx

    /// Ends the login in this browser and returns to the login page.
    let signOutHandler: HttpHandler =
        fun next ctx ->
            task {
                do! ctx.SignOutAsync()
                return! redirectTo false "/login" next ctx
            }
