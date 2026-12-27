# SavingsTracker

SavingsTracker keeps track of a savings portfolio. It imports a broker's transaction export,
stores the transactions in SQLite, and shows the resulting position — cash and per-security
holdings — on its home page.

- `src/SavingsTracker.Web` — F# web app on Giraffe with compiled `Giraffe.ViewEngine` views,
  styled with Tailwind CSS v4. Serves the account list on `/`, and each account's overview and
  import form on `/accounts/{name}` with uploads on `POST /accounts/{name}/import`.
- `src/SavingsTracker.Shared` — domain primitives: ISIN, quantity, money, price, currency.
- `src/SavingsTracker.Persistence` — the SQLite connection handle.
- `src/SavingsTracker.Savings.Transactions` — stores transactions and stamps account versions.
- `src/SavingsTracker.Accounts.Overview` — maintains and reads the position.
- `src/SavingsTracker.Accounts.Current` — stores the cash a current account holds.
- `src/SavingsTracker.Rates` — fetches, stores and converts exchange rates.
- `src/SavingsTracker.Rates` — fetches the ECB daily reference feed, stores each day's snapshot,
  and converts between SEK, USD, EUR and GBP. Serves the rates table at `/rates`, with an
  on-demand refresh on `POST /rates/refresh` and a daily refresh in the background.
- `src/SavingsTracker.InMemoryBus` — routes accepted transactions to the overview.
- `src/SavingsTracker.Avanza.Import` — parses and imports the Avanza CSV export.
- `tests/SavingsTracker.Tests` — TickSpec behavior tests.
- `tests/SavingsTracker.ArchitectureTests` — structural checks over the F# source projects.

Architecture decisions live in [`docs/adr/`](docs/adr/README.md) and are the source of
truth for the conventions used here. [`AGENTS.md`](AGENTS.md) summarizes them.

## Setup

1. Clone this repository.
2. Open it in VS Code and choose **Dev Containers: Rebuild Container** (or "Reopen in
   Container" on first open).
3. The container image provides the .NET 11 SDK. On first create, `post-create.sh` restores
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

The app serves on <http://localhost:5000>. The home page lists every account that has activity
with its cash and security count. An account's page shows its current cash, a table of holdings
per ISIN (fully exited positions stay listed, greyed out), and a form that imports a broker
transaction export. The outcome of the last import — how many transactions were stored, or the
errors with line numbers — is shown above the table. Re-importing the same file stores nothing
new.

The database lives at the path named by `Storage:DatabasePath`, by default
`data/savingstracker.db` under the content root; the directory is created if absent.

### Behind a reverse proxy

A reverse proxy that serves the app over HTTPS must run on the same machine and set both the
`X-Forwarded-For` and `X-Forwarded-Proto` headers. The app reads the client's address and scheme
from them, and its rate limits count each client by that address. It ignores the headers when they
come from another machine.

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
