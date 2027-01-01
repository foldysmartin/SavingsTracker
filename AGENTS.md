# AGENTS.md

Conventions for anyone — human or agent — working in this repository.

## Where decisions live

`docs/adr/` is the source of truth. This file summarizes those records and defers to them;
where a summary here and an ADR disagree, the ADR wins. When a decision
changes, delete the ADR text that is no longer valid instead of marking it superseded — see
[`docs/adr/README.md`](docs/adr/README.md).

## Stack

- **Web:** F# on Giraffe with compiled `Giraffe.ViewEngine` views (`src/SavingsTracker.Web`),
  served as an `Exe`, styled with Tailwind CSS v4 via the standalone CLI
  ([ADR 0010](docs/adr/0010-giraffe-web-app.md)).
- **Login:** one user with a username and password, checked by
  `src/SavingsTracker.Authentication.Credentials`, and an authenticator code, checked by
  `src/SavingsTracker.Authentication.AuthenticatorCode`; the cookie, the startup check and the
  sign-in requirement are in `src/SavingsTracker.Web/Api/Login.fs`. Every route inside
  `requireSignIn` in `Program.fs` needs a login, so add new routes there. The app does not start
  without credentials, and only `Development` starts without an authenticator secret
  ([ADR 0015](docs/adr/0015-login.md), setup in [`README.md`](README.md#create-the-credentials)).
- **Libraries:** F# on `net11.0` under `src/` (import, savings, accounts, securities, the
  allocations overview, users, credentials, authenticator codes, messages, persistence, shared
  primitives), each with a paired `.fsi` contract and one owned concern
  ([ADR 0008](docs/adr/0008-module-per-project-with-owned-schema.md)).
- **Database:** one SQLite file for the app, one shared temp file for tests; each module owns
  tables with its own prefix ([ADR 0009](docs/adr/0009-sqlite-shared-file-schema-prefixes.md)).
- **Messages:** `src/SavingsTracker.SqliteBus` stores a message in the transaction of the save that
  sends it and delivers it on a background thread, so the read models follow a moment later. Add
  subscriptions in `src/SavingsTracker.Web/Subscriptions.fs` and schema scripts in
  `src/SavingsTracker.Web/DatabaseSetup.fs`
  ([ADR 0012](docs/adr/0012-durable-messaging.md)).
- **Behavior tests:** TickSpec Gherkin features run through xUnit
  (`tests/SavingsTracker.Tests`).
- **Structural tests:** xUnit architecture facts (`tests/SavingsTracker.ArchitectureTests`).

## Build and test

```
dotnet build SavingsTracker.slnx
dotnet test SavingsTracker.slnx
dotnet run --project src/SavingsTracker.Web    # http://localhost:5000
scripts/coverage.sh                            # report in coverage/report/index.html
scripts/mutate-changed.sh origin/main          # report in .mutato/reports/mutation-report.html
```

`dotnet run` uses the launch profile, which sets `Development` and listens on every interface. Serve
real data with the command under [Run in production](README.md#run-in-production) instead.

`scripts/coverage.sh` runs `tests/SavingsTracker.Tests` in Release and reports the line and branch
coverage of the library projects. `--no-report` stops after the tests and keeps only the raw
Cobertura file.

`scripts/mutate-changed.sh <base-ref>` mutation-tests the library `.fs` files committed since the
base. A score below `thresholds.break` in `.mutato/config.json` fails a pull request to `main`, and
so does lowering that threshold; coverage is only reported
([ADR 0013](docs/adr/0013-quality-gates-and-test-databases.md)).

`global.json` keeps every build on the .NET 11 SDK, also where a newer SDK is installed.

The build generates the Tailwind stylesheet automatically. There is no npm, npx, or Node
step, and no host tooling to install beyond the .NET SDK and network access on the first
build.

## Commit messages

One imperative subject line, for example:

```
Add signature layout checks
```

No `Tests:` line and no required body. Commits are only created when explicitly requested.

## Conventions

- **Whole-word public names.** Public identifiers spell the concept out: `gameDirectory`,
  not `gameDir`; `placeholder`, not `ph`.
- **`temp/` is scratch.** It is gitignored and never committed. Use it for probes,
  generated output, and throwaway notes.
- **Project-native wording.** Comments, documentation, and commit messages describe what
  the project does in its own terms — no references to other codebases or to how the code
  was written.
- **Warnings are errors.** Fix the warning; do not suppress it. Weakening the policy
  requires an ADR update (ADR 0001).
- **Public F# surface lives in `.fsi`.** See ADR 0002; the architecture tests enforce it.
- **Behavior goes in a `.feature` file.** See ADR 0004.
- **Tests use the public surface.** No `InternalsVisibleTo`; reach a helper through the public
  function that calls it. See ADR 0011.
- **Tests share one database.** A test with its own database has a comment saying why. See
  ADR 0013.
- **No web request inside a transaction.** Fetch first, then begin the unit of work that stores the
  result. See ADR 0012.
- **Read models follow later.** A test that reads the overview or the allocations after a save waits
  for them, without fixed sleeps. See ADR 0012.
- **One schema prefix per module.** See ADRs 0008 and 0009; the architecture tests enforce it.
- **Diagrams.** Flows are PlantUML sequence diagrams under
  [`docs/plantuml/flows/`](docs/plantuml/flows/). Each has one focus module and draws its calls one
  level deep. Rules: [`docs/plantuml/README.md`](docs/plantuml/README.md). After changing a route,
  a bus subscription, or the daily rates job, update the diagram and run
  `docs/plantuml/render.sh`. The C4 diagrams under [`docs/plantuml/c4/`](docs/plantuml/c4/) show the
  references between the projects, so change them with every changed `ProjectReference`.
