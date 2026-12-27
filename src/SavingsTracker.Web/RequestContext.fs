namespace SavingsTracker.Web

open Microsoft.AspNetCore.Http
open Microsoft.Extensions.DependencyInjection
open Microsoft.Extensions.Logging

/// What every handler reads from the request it serves.
module RequestContext =
    /// The antiforgery token a page renders, taken from the items Csrf.generateCsrfToken fills.
    let csrfToken (ctx: HttpContext) : string =
        match ctx.Items.TryGetValue "CsrfToken" with
        | true, (:? string as token) -> token
        | _ -> ""

    /// The logger a handler reports its failures to.
    let loggerOf (ctx: HttpContext) : ILogger =
        ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger "SavingsTracker.Web"
