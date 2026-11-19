# 0005 — Tailwind standalone CLI in MSBuild

## Status

Accepted

## Context

Tailwind CSS is a build-time step that produces a stylesheet the web app serves. The
obvious wiring is npm plus the `tailwindcss` package, but the devcontainer is a .NET image
and the project has no other JavaScript tooling; requiring Node for a CSS build makes the
build depend on host tooling that the app itself does not use.

## Decision

Tailwind CSS v4 is run through the standalone CLI, pinned to version `4.3.5`:

- The `tailwindcss-linux-x64` binary is downloaded on first build into the gitignored
  `.tools/tailwindcss/` directory and cached; subsequent builds reuse it.
- An MSBuild target in `src/SavingsTracker.Web/SavingsTracker.Web.csproj` runs before the build and
  generates `wwwroot/css/app.css` from `tailwind.input.css`.
- Content scanning is explicit: `tailwind.input.css` declares
  `@source "./Components/**/*.razor";` so component classes are detected.
- The generated `wwwroot/css/app.css` is gitignored; the input CSS is committed.
- Neither the download nor the CLI run sets `ContinueOnError`, so a missing binary or a
  failing run fails the build instead of silently serving a stale stylesheet.

## Consequences

- `dotnet build` produces the CSS; no npm, npx, or Node installation is required.
- The binary is pinned, so repeated builds on a fresh checkout are deterministic.
- Anyone building on a platform other than Linux x64 must extend the target with the
  matching release asset before the build will work there.
