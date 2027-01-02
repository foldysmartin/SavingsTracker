# SavingsTracker

SavingsTracker keeps track of a savings portfolio. It imports a broker's transaction export,
stores the transactions in SQLite, and shows the resulting position — cash and per-security
holdings — on a page per account.

- `src/SavingsTracker.Web` — F# web app on Giraffe with compiled `Giraffe.ViewEngine` views,
  styled with Tailwind CSS v4. Serves the list of users on `/`, each user's emergency cash, allocation and
  accounts on `/accounts/{user}`, and each account's overview and import form on
  `/accounts/{user}/{account}` with uploads on `POST /accounts/{user}/{account}/import`. The target
  allocation that all users share is on `/target-allocation`.
- `src/SavingsTracker.Authentication.Credentials` — checks the username and password and limits
  sign-in attempts.
- `src/SavingsTracker.Authentication.AuthenticatorCode` — checks the six-digit codes of an
  authenticator app and accepts each one once.
- `src/SavingsTracker.Shared` — domain primitives: normalized name, account id, ISIN, quantity, money, price, currency,
  percentage, non-negative number.
- `src/SavingsTracker.Persistence` — the SQLite connection handle.
- `src/SavingsTracker.Savings.Transactions` — stores transactions and stamps account versions.
- `src/SavingsTracker.Accounts.Overview` — maintains and reads the position.
- `src/SavingsTracker.Accounts.Current` — stores the cash a current account holds.
- `src/SavingsTracker.Users` — keeps the list of users who own accounts.
- `src/SavingsTracker.EmergencyCash` — stores the cash each user keeps aside for emergencies and
  leaves it out of their allocation.
- `src/SavingsTracker.TargetAllocation` — stores the target allocation shared by all users and
  measures how far an allocation is from it.
- `src/SavingsTracker.Rates` — fetches, stores and converts exchange rates.
- `src/SavingsTracker.Rates` — fetches the ECB daily reference feed, stores each day's snapshot,
  and converts between SEK, USD, EUR and GBP. Until a complete snapshot is stored, it converts
  at default rates. Serves the rates table at `/rates`, with an
  on-demand refresh on `POST /rates/refresh` and a daily refresh in the background.
- `src/SavingsTracker.SqliteBus` — stores messages in the database and delivers them in order on a
  background thread.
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

## Create the credentials

Every page needs a login, and the app does not start without a username and a password hash. It
stores only the hash, never the password. Outside the `Development` environment it also needs an
authenticator secret; in `Development` it starts without one, logs a warning and asks for no code.

1. Outside the repository, save this script as `hash-password.fsx`:

   ```fsharp
   #r "nuget: Microsoft.Extensions.Identity.Core, 11.0.1"
   open Microsoft.AspNetCore.Identity
   printf "Password: "
   printfn "%s" (PasswordHasher<string>().HashPassword("", System.Console.ReadLine()))
   ```

2. Run `dotnet fsi hash-password.fsx`, type the password and copy the hash it prints. The password
   is visible while you type it.
3. Create an authenticator secret of 160 random bits:

   ```
   head -c 20 /dev/urandom | base32
   ```

   Add it to an authenticator app as a time-based key, or open this link on the phone:

   ```
   otpauth://totp/SavingsTracker:<username>?secret=<secret>&issuer=SavingsTracker
   ```

4. In the repository, store the values as user secrets, which live outside it. Leave out the last
   line to sign in without a code during development:

   ```
   dotnet user-secrets --project src/SavingsTracker.Web set Authentication:Username '<username>'
   dotnet user-secrets --project src/SavingsTracker.Web set Authentication:PasswordHash '<hash>'
   dotnet user-secrets --project src/SavingsTracker.Web set Authentication:AuthenticatorSecret '<secret>'
   ```

User secrets are read only in the `Development` environment, which `dotnet run` uses. In any other
environment, set `Authentication__Username`, `Authentication__PasswordHash` and
`Authentication__AuthenticatorSecret` as environment variables. Never put the values in
`appsettings*.json`, which are committed. The settings are read once, so restart the app after
changing them. Changing any of them signs out every device, so after losing the phone, configure a
new secret and restart.

Each code works once. After signing out, wait for the next code before signing in again.

## Run

```
dotnet run --project src/SavingsTracker.Web
```

The app serves on <http://localhost:5000>. Sign in with the username, the password and,
when a secret is configured, the current code from the authenticator app. They come from
[Create the credentials](#create-the-credentials). A login lasts until 14 days pass without a visit.
Without usable credentials the app names the setting that is wrong and exits with code 1.

This command uses the launch profile, which sets `Development` and listens on every network
interface, so other devices can reach the app. The traffic is plain HTTP: anyone on the network can
read the password and the login cookie. Use it for development only.

The home page lists the users who have an account. Its form for a new account suggests them; any
other name creates a new user. A user's page has a form for their emergency cash, the amount in SEK
they keep aside. Below it, the page shows their allocation, which is the value in SEK and the share
of each security category across their accounts, without the emergency cash. Next to each share it
shows the target and how far the category is from it: in percentage points, in SEK, and as drift,
which is the distance relative to the target. A distance above the target has a plus sign, one below
it a minus sign. A dash means that there is nothing to compare: the row is the total, the target is
zero, or the user's total is below zero. Then the page lists their accounts with the cash, the
number of securities and the total value of each. An account's page shows its current cash, a table
of holdings per ISIN (fully exited positions stay listed, greyed out), and a form that imports a
broker transaction export. The outcome of the last import — how many transactions were stored, or
the errors with line numbers — is shown above the table. Re-importing the same file stores nothing
new.

The target allocation page, linked from the navigation and from each user's allocation, sets the
share each security category is meant to have, in percent. There is one target for all users, and
anyone who signs in can change it. The shares must add up to exactly 100 %; a blank field counts as
zero. Until a target is saved it is 100 % cash.

The database lives at the path named by `Storage:DatabasePath`, by default
`data/savingstracker.db` under the content root; the directory is created if absent.
The keys that protect the login cookie are kept in `keys/` beside it, so a restart does not sign
anyone out unless the credentials changed. They are not encrypted, so only the app's account
should be able to read that folder, and a custom location must stay outside version control.
The file `last-used-step`, also beside the database, keeps a used code from working again. If it is
damaged, nobody can sign in; the log then names the file, and deleting it fixes the sign-in.

## Run in production

Serve real data without the launch profile. Set the three `Authentication__` variables from
[Create the credentials](#create-the-credentials) in the environment, then run:

```
ASPNETCORE_ENVIRONMENT=Production \
ASPNETCORE_URLS=http://localhost:5000 \
dotnet run -c Release --project src/SavingsTracker.Web --no-launch-profile
```

The app then answers only on this machine, at <http://localhost:5000>. Always set `ASPNETCORE_URLS`:
the dev container sets `ASPNETCORE_HTTP_PORTS=8080`, so without it the app listens on port 8080 of
every network interface, over plain HTTP.

The database, `keys/` and `last-used-step` are in the same place as in development, unless
`Storage__DatabasePath` names another path. Keep the three together when you move the database.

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
