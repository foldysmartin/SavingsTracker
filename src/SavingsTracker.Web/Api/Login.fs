namespace Api

open System
open System.IO
open System.Security.Claims
open Giraffe
open Microsoft.AspNetCore.Authentication
open Microsoft.AspNetCore.Authentication.Cookies
open Microsoft.AspNetCore.DataProtection
open Microsoft.AspNetCore.Http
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
    }

/// The login: its startup check, its services, the requirement to be signed in, and the handlers of
/// the login page.
module Login =
    /// Names the setting that is wrong, never its value.
    let private describe (error: ConfigurationError) : string =
        match error with
        | MissingUsername -> "Authentication:Username is not set."
        | MissingPasswordHash -> "Authentication:PasswordHash is not set."
        | MalformedPasswordHash -> "Authentication:PasswordHash is not a hash made by PasswordHasher."

    /// Reads the login settings, or returns one line for each problem that keeps the app from starting.
    let loadSettings (configuration: IConfiguration) (environment: IHostEnvironment) : Result<LoginSettings, string list> =
        Credentials.load configuration
        |> Result.map (fun credentials ->
            {
                Credentials = credentials
                KeyFolder = Path.Combine(DatabaseFile.folder configuration environment, "keys")
            })
        |> Result.mapError (fun error -> [ describe error ])

    let private configureCookie (options: CookieAuthenticationOptions) =
        options.Cookie.Name <- "SavingsTracker.Auth"
        options.Cookie.HttpOnly <- true
        options.Cookie.SameSite <- SameSiteMode.Lax
        // The app is served over plain HTTP on localhost, where a Secure cookie may not come back.
        options.Cookie.SecurePolicy <- CookieSecurePolicy.SameAsRequest
        options.ExpireTimeSpan <- TimeSpan.FromDays 14.0
        options.SlidingExpiration <- true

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
            .AddCookie(configureCookie)
        |> ignore

    /// Lets a signed-in request through and sends any other to the login page.
    let requireSignIn: HttpHandler = requiresAuthentication (redirectTo false "/login")

    /// Shows the sign-in form.
    let loginPageHandler: HttpHandler =
        fun next ctx -> htmlView (Views.Login.loginPage (RequestContext.csrfToken ctx) "" None) next ctx

    /// Builds the sign-in from the posted form. A field the form does not carry is empty.
    let private submittedSignIn (form: IFormCollection) : SignIn =
        {
            Username = string form["username"]
            Password = string form["password"]
        }

    let private issueCookie (ctx: HttpContext) (username: string) =
        let identity =
            ClaimsIdentity([ Claim(ClaimTypes.Name, username) ], CookieAuthenticationDefaults.AuthenticationScheme)

        ctx.SignInAsync(ClaimsPrincipal identity, AuthenticationProperties(IsPersistent = true))

    /// The status and the message a refused sign-in is answered with. The message does not say which
    /// field was wrong.
    let private refusal (error: SignInError) : int * string =
        match error with
        | IncorrectCredentials -> FailureClass.status InvalidInput, "The sign-in details are not correct."
        | TooManyAttempts -> StatusCodes.Status429TooManyRequests, "Too many attempts. Try again in a minute."

    /// Checks the posted sign-in. A correct one gets the login cookie and is redirected to the
    /// accounts list; any other sees the form again with the reason.
    let signInHandler: HttpHandler =
        fun next ctx ->
            task {
                let! form = ctx.Request.ReadFormAsync()
                let signIn = submittedSignIn form
                let settings = ctx.GetService<LoginSettings>()
                let now = ctx.GetService<TimeProvider>().GetUtcNow()

                match Credentials.verify settings.Credentials (ctx.GetService<LoginAttempts>()) now signIn with
                | Ok() ->
                    do! issueCookie ctx signIn.Username
                    return! redirectTo false "/" next ctx
                | Error error ->
                    let status, message = refusal error

                    (RequestContext.loggerOf ctx)
                        .LogWarning("A sign-in from {RemoteAddress} was refused: {Error}", ctx.Connection.RemoteIpAddress, error)

                    ctx.Response.StatusCode <- status
                    return! htmlView (Views.Login.loginPage (RequestContext.csrfToken ctx) signIn.Username (Some message)) next ctx
            }
