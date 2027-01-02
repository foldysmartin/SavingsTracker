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
        /// The secret authenticator codes are checked with, or None when a sign-in needs no code.
        AuthenticatorSecret: AuthenticatorSecret option
        /// The file that keeps the step of the last accepted code.
        LastUsedStepFile: string
        /// The folder the keys that protect the login cookie are kept in.
        KeyFolder: string
        /// Changes whenever a login setting changes, which ends the logins issued before.
        Fingerprint: string
    }

/// The login: its startup check, its services, the requirement to be signed in, and the handlers of
/// the login and sign-out pages.
module Login =
    /// Names the setting that is wrong, never its value.
    let private describeCredentialsError (error: ConfigurationError) : string =
        match error with
        | MissingUsername -> "Authentication:Username is not set."
        | MissingPasswordHash -> "Authentication:PasswordHash is not set."
        | MalformedPasswordHash -> "Authentication:PasswordHash is not a hash made by PasswordHasher."

    /// Names the setting that is wrong, never its value.
    let private describeSecretError (error: SecretError) : string =
        match error with
        | MissingSecret -> "Authentication:AuthenticatorSecret is not set."
        | MalformedSecret -> "Authentication:AuthenticatorSecret is not a Base32 key of at least 16 bytes."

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

    /// Reads the authenticator secret. Only in Development may it be missing.
    let private loadSecret (configuration: IConfiguration) (environment: IHostEnvironment) : Result<AuthenticatorSecret option, SecretError> =
        match AuthenticatorCode.load configuration with
        | Ok secret -> Ok(Some secret)
        | Error MissingSecret when environment.IsDevelopment() -> Ok None
        | Error error -> Error error

    let private problemsOf (describe: 'error -> string) (loaded: Result<'value, 'error>) : string list =
        match loaded with
        | Ok _ -> []
        | Error error -> [ describe error ]

    /// Reads the login settings, or returns one line for each problem that keeps the app from starting.
    let loadSettings (configuration: IConfiguration) (environment: IHostEnvironment) : Result<LoginSettings, string list> =
        match Credentials.load configuration, loadSecret configuration environment with
        | Ok credentials, Ok secret ->
            let folder = DatabaseFile.folder configuration environment

            Ok
                {
                    Credentials = credentials
                    AuthenticatorSecret = secret
                    LastUsedStepFile = Path.Combine(folder, "last-used-step")
                    KeyFolder = Path.Combine(folder, "keys")
                    Fingerprint = fingerprintOf configuration
                }
        | credentials, secret -> Error(problemsOf describeCredentialsError credentials @ problemsOf describeSecretError secret)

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

    /// Logs a warning at startup when a username and a password are enough to sign in.
    let warnWhenNoCodeIsNeeded (services: IServiceProvider) : unit =
        if services.GetRequiredService<LoginSettings>().AuthenticatorSecret.IsNone then
            services
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger("SavingsTracker.Web")
                .LogWarning("Authentication:AuthenticatorSecret is not set, so signing in needs no authenticator code.")

    let private accountsList = "/"

    /// The page that shows the form a request was posted from.
    let private pageOfForm (postedTo: PathString) : string =
        match postedTo.ToUriComponent().Split '/' |> List.ofArray with
        | [ ""; "accounts"; user; account; ("import" | "transactions" | "cash") ] -> sprintf "/accounts/%s/%s" user account
        | [ ""; "accounts"; user; "emergency-cash" ] -> sprintf "/accounts/%s" user
        | [ ""; "securities"; _; "category" ] -> "/securities"
        | [ ""; "rates"; "refresh" ] -> "/rates"
        | [ ""; "target-allocation" ] -> "/target-allocation"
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
    /// home page. A browser reads ``//host`` and ``/\host`` as another site, and drops tabs and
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

    let private renderSignInForm (returnPath: string) (username: string) (failure: string option) : HttpHandler =
        fun next ctx ->
            htmlView
                (Views.Login.loginPage
                    {
                        Token = RequestContext.csrfToken ctx
                        ReturnPath = returnPath
                        Username = username
                        AsksForCode = ctx.GetService<LoginSettings>().AuthenticatorSecret.IsSome
                        Failure = failure
                    })
                next
                ctx

    let private showSignInForm: HttpHandler =
        fun next ctx -> renderSignInForm (queriedReturnPath ctx) "" None next ctx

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

    /// Why a sign-in was not accepted.
    type private SignInFailure =
        | CredentialsRefused of SignInError
        | CodeRefused of CodeError
        /// The file with the last used step could not be read or written. The details say why.
        | FileAccessFailed of details: string

    let private readIfExists (path: string) () : string option =
        if File.Exists path then Some(File.ReadAllText path) else None

    let private writeAllText (path: string) (contents: string) : unit = File.WriteAllText(path, contents)

    /// Checks the code when a secret is configured, and marks it as used when it is right.
    let private verifyCode (settings: LoginSettings) (now: DateTimeOffset) (code: string) : Result<unit, SignInFailure> =
        match settings.AuthenticatorSecret with
        | None -> Ok()
        | Some secret ->
            let file = settings.LastUsedStepFile

            try
                AuthenticatorCode.verify secret (readIfExists file) (writeAllText file) now code
                |> Result.mapError CodeRefused
            with (:? IOException | :? UnauthorizedAccessException) as error ->
                Error(FileAccessFailed error.Message)

    /// The status and the message a refused sign-in is answered with. The message does not say which
    /// field was wrong.
    let private refusal (failure: SignInFailure) : int * string =
        match failure with
        | CredentialsRefused IncorrectCredentials
        | CodeRefused IncorrectCode
        | CodeRefused CodeAlreadyUsed -> FailureClass.status InvalidInput, "The sign-in details are not correct."
        | CredentialsRefused TooManyAttempts -> StatusCodes.Status429TooManyRequests, "Too many attempts. Try again in a minute."
        | CodeRefused MalformedLastUsedStep
        | FileAccessFailed _ -> StatusCodes.Status500InternalServerError, "Sign-in is not available."

    let private logFailure (ctx: HttpContext) (stepFile: string) (failure: SignInFailure) : unit =
        let logger = RequestContext.loggerOf ctx

        let warn (error: obj) =
            logger.LogWarning("A sign-in from {RemoteAddress} was refused: {Error}", ctx.Connection.RemoteIpAddress, error)

        match failure with
        | CredentialsRefused error -> warn error
        | CodeRefused MalformedLastUsedStep ->
            logger.LogError("Nobody can sign in, because {File} does not hold a step number. Delete the file to fix it.", stepFile)
        | CodeRefused error -> warn error
        | FileAccessFailed details ->
            logger.LogError("Nobody can sign in, because {File} could not be read or written: {Details}", stepFile, details)

    /// Checks the posted sign-in. A correct one gets the login cookie and is redirected to the
    /// return address; any other sees the form again with the reason. The code is checked last, so a
    /// mistyped password does not use it up.
    let signInHandler: HttpHandler =
        fun next ctx ->
            task {
                let! form = ctx.Request.ReadFormAsync()
                let signIn = submittedSignIn form
                let returnPath = safeReturnPath (string form["returnUrl"])
                let settings = ctx.GetService<LoginSettings>()
                let now = ctx.GetService<TimeProvider>().GetUtcNow()

                let verified =
                    Credentials.verify settings.Credentials (ctx.GetService<LoginAttempts>()) now signIn
                    |> Result.mapError CredentialsRefused
                    |> Result.bind (fun () -> verifyCode settings now (string form["code"]))

                match verified with
                | Ok() ->
                    do! issueCookie ctx signIn.Username settings.Fingerprint
                    return! redirectTo false returnPath next ctx
                | Error failure ->
                    let status, message = refusal failure
                    logFailure ctx settings.LastUsedStepFile failure
                    ctx.Response.StatusCode <- status
                    return! renderSignInForm returnPath signIn.Username (Some message) next ctx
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
