namespace SavingsTracker.Web

open Microsoft.AspNetCore.Antiforgery
open Microsoft.AspNetCore.Http
open Microsoft.Extensions.DependencyInjection
open Microsoft.Extensions.Logging
open Giraffe

/// What every handler reads from the request it serves, and the check every form post passes first.
module RequestContext =
    /// The antiforgery token a page renders, taken from the items Csrf.generateCsrfToken fills.
    let csrfToken (ctx: HttpContext) : string =
        match ctx.Items.TryGetValue "CsrfToken" with
        | true, (:? string as token) -> token
        | _ -> ""

    /// The logger a handler reports its failures to.
    let loggerOf (ctx: HttpContext) : ILogger =
        ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger "SavingsTracker.Web"

    /// Refuses a form post without a valid antiforgery token with a 403. Giraffe's
    /// Csrf.validateCsrfToken also answers 403 when a later handler throws; here only the token
    /// check does, so a handler's exception stays a 500.
    let validateCsrfToken: HttpHandler =
        fun next ctx ->
            task {
                let! refusal =
                    task {
                        try
                            do! ctx.GetService<IAntiforgery>().ValidateRequestAsync ctx
                            return None
                        with :? AntiforgeryValidationException as invalid ->
                            return Some invalid
                    }

                match refusal with
                | None -> return! next ctx
                | Some invalid ->
                    (loggerOf ctx).LogWarning(invalid, "The antiforgery token of {Path} is not valid.", ctx.Request.Path)
                    return! setStatusCode StatusCodes.Status403Forbidden earlyReturn ctx
            }
