# 0010 — Giraffe web app

## Status

Accepted

Supersedes [0005](0005-tailwind-standalone-cli-in-msbuild.md), whose decision is restated here.

## Context

The web app started as a Blazor Web App with static server rendering. Nothing in the product
needs a client runtime: the pages render stored data and accept two forms. A component framework
also brought a second language into a repository whose libraries are all F#, and the only
behaviour it needed was "render this model as HTML" and "accept this form post".

Tailwind CSS is still a build-time step producing a stylesheet the app serves. Requiring Node for
that step would make the build depend on tooling the app itself does not use.

## Decision

The web app is F# on Giraffe, using compiled `Giraffe.ViewEngine` nodes for its markup.

- Every handler is a plain GET or POST. A POST renders its own result page; there is no redirect
  after a write, no flash store, and no session state.
- Nothing on a page depends on JavaScript. Forms post form-encoded or multipart data and the
  server answers with a complete document.
- Views are F# functions returning `XmlNode` values in `src/SavingsTracker.Web/Views`. Only the
  views open `Giraffe.ViewEngine`, because its element names (`form`, `select`, `option`) collide
  with Giraffe's core combinators.
- Antiforgery uses ASP.NET Core's antiforgery service. The token is generated on the GET and
  rendered as a hidden input named `__RequestVerificationToken`; every POST validates it. Giraffe's
  `Csrf.csrfTokenHtml` is not used: it writes the header name into the `name` attribute, which
  the antiforgery service does not read. Its `Csrf.validateCsrfToken` is not used either: it also
  answers 403 when a later handler throws. `RequestContext.validateCsrfToken` answers 403 only for a
  missing or invalid token.
- Tailwind CSS v4.3.5 runs through the standalone CLI, pinned as `TailwindVersion` in
  `SavingsTracker.Web.fsproj`:

  - `tailwindcss-linux-x64` is downloaded on first build into the gitignored
    `.tools/tailwindcss/` directory and cached; later builds reuse it.
  - MSBuild targets `EnsureTailwindCli` and `BuildTailwind` run before the build and generate
    `wwwroot/css/app.css` from `tailwind.input.css`.
  - Content scanning is explicit: `tailwind.input.css` declares `@source "./Views/**/*.fs"`, so
    class names are read from the compiled views.
  - The generated `wwwroot/css/app.css` is gitignored; the input CSS is committed.
  - Neither the download nor the CLI run sets `ContinueOnError`, so a missing binary or a failing
    run fails the build rather than serving a stale stylesheet.
- The web project is a `Microsoft.NET.Sdk.Web` `Exe`. It holds the composition root and views, so
  it is outside the signature-file rule of [0002](0002-fsharp-signature-contracts.md); the
  architecture tests skip `Exe` projects.
- The manual-entry form renders every transaction kind's inputs, but only the chosen kind's are
  visible. Each field sits in a container carrying the `hidden` attribute unless the chosen kind
  uses it, and the containers stay enabled so a POST without scripting still carries every field.
  The server renders the posted kind selected, so the form is correct before any script runs. One
  small inline script listens for the kind select's `change` event and toggles each container's
  `hidden` attribute from the kinds it lists, so a browser without scripting still sees a complete
  form and one with scripting sees only the fields that apply. The account's currency is shown as
  read-only text beside a hidden input, since it is fixed by the account rather than chosen per
  transaction. Which fields a kind uses comes from the same module that parses a posted form, so
  the visible inputs and the read fields cannot drift apart.

## Consequences

- `dotnet build` produces the CSS; no npm, npx, or Node installation is required.
- The binary is pinned, so repeated builds on a fresh checkout are deterministic.
- Anyone building on a platform other than Linux x64 must extend the target with the matching
  release asset before the build will work there.
- The whole web layer is F#, so one set of conventions, one compiler policy, and one test
  approach cover the repository.
- A changed view is exercised by posting the form again rather than by a client round trip, which
  is also how the behaviour tests drive it.

## Copy

All user-facing text is English. Swedish survives only as incoming CSV vocabulary: the
`Typ av transaktion` values the broker's export uses (`Köp`, `Sälj`, `Inlösen`, `Utdelning`,
`Utländsk källskatt`, `ADR-avgift`, `Insättning`, `Utlåningsränta`) and the export's column
headers. Nothing Swedish is stored or rendered.

Amounts are printed with the invariant `N2` format — `1,234.56` — so a number reads the same on
every machine regardless of its culture. A form field filled with a stored amount leaves out the
thousands separator — `1234.56` — because a posted comma is read as the decimal point.
