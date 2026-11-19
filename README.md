# SavingsTracker

SavingsTracker is a Blazor Web App backed by an F# library. The current tree is a skeleton: it
establishes the build, styling, testing, and documentation conventions the real application
will be built on.

- `src/SavingsTracker.Web` — Blazor Web App using static server rendering, styled with Tailwind
  CSS v4.
- `src/SavingsTracker.Temp` — F# library; today its only public member is `placeholder`.
- `tests/SavingsTracker.Tests` — TickSpec behavior tests.
- `tests/SavingsTracker.ArchitectureTests` — structural checks over the F# source projects.

Architecture decisions live in [`docs/adr/`](docs/adr/README.md) and are the source of
truth for the conventions used here. [`AGENTS.md`](AGENTS.md) summarizes them.

## Setup

1. Clone this repository.
2. Open it in VS Code and choose **Dev Containers: Rebuild Container** (or "Reopen in
   Container" on first open).
3. The container image provides the .NET 10 SDK. On first create, `post-create.sh` restores
   and builds the solution.

No other host tooling is required — the build downloads the Tailwind standalone CLI itself
on the first build and caches it under `.tools/`.

## Build and test

```
dotnet build SavingsTracker.slnx
dotnet test SavingsTracker.slnx
```

The build generates `src/SavingsTracker.Web/wwwroot/css/app.css` from
`src/SavingsTracker.Web/tailwind.input.css`.

## Run

```
dotnet run --project src/SavingsTracker.Web
```

The app serves on <http://localhost:5000>. The home page shows a six-cell grid that is one
column wide by default and two columns from the `md` breakpoint up.

## Watch

For a live loop, watch the app and regenerate the stylesheet on changes:

```
dotnet watch --project src/SavingsTracker.Web
.tools/tailwindcss/tailwindcss-linux-x64 \
  -i src/SavingsTracker.Web/tailwind.input.css \
  -o src/SavingsTracker.Web/wwwroot/css/app.css --watch
```

`dotnet watch` rebuilds the app on save; Tailwind runs as part of each build, so the CSS is
usually current without the second command. The standalone watcher is faster to iterate on
styles with, but it writes the same `app.css`, so run both together only while tuning the
stylesheet.

## Documentation

- `docs/adr/` — architecture decision records.
- `AGENTS.md` — stack summary, commands, and working conventions.
- `temp/` — gitignored scratch space; nothing there is committed.
