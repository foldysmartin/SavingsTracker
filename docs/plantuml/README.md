# Diagrams

How this repository draws its user-facing flows and the dependencies between its modules, and the rules
a diagram must follow.

## What a flow diagram is

A PlantUML **sequence diagram**, one per user-facing flow, under [`flows/`](flows/). A reader opens
one file and can answer: what a request or job asks of one module, in what order, what that module
reads or saves, what it announces on the bus, and which part of the database it owns.

Every diagram starts with `@startuml <slug>`, a `title` and `autonumber`. The diagrams are
documentation of behaviour that already exists. They never describe planned work.

## Participants

- One participant per `src/*.fsproj` the focus touches, named as the project is (`Securities`,
  `"Savings.Transactions" as tx`).
- The entry point is a participant too: `"Giraffe handlers"`, or the background service that runs
  the job (`RatesRefreshService`).
- `SQLite` is the one `database` participant: `savingstracker.db`, a single shared file.
- `SqliteBus` is a `participant`, drawn only when the focus sends an event or is a subscriber the bus
  delivers to. How it stores and delivers a message is drawn once, in `deliver-messages`, where
  `"Any sender"` and `"Any subscriber"` stand for the modules on either side.
- Systems outside the process (OpenFIGI, Yahoo, the ECB feed) are `participant ... <<external>>`,
  drawn only where the focus calls them.
- `SavingsTracker.Shared`, `SavingsTracker.Persistence` and `SavingsTracker.Messaging` never get a
  participant, even when a flow passes through them.

## Focus

- A diagram has one focus module, plus at most a couple of handlers or entry points that call it.
- It draws the calls the focus makes one level deep. What a called module does in turn belongs to
  that module's own diagram and is left out. Where a flow's behaviour continues in another
  diagram, a one-line `note` says so or points to that diagram.
- An event is drawn as the focus sending it to `SqliteBus`, not as what its subscribers do. The bus
  stores the message in the sender's unit of work.
- A read model's diagram starts from `SqliteBus` delivering a message, after the sender's commit.
- Do not duplicate content between diagrams. A diagram holds one focus; its entry points (a handler, a background service, the bus) are `==` sections or `alt`/`else` branches of that diagram, not separate files.
- When two entry points run the same steps (a button and a daily job), draw the steps once and show who calls them with `alt`/`else`.

## Labels and actions

- Arrow labels are descriptive sentences saying what is done ("Read the stored security",
  "Save the transactions"), with the technical name in parentheses only when it helps find the
  code: a message type, a function, an endpoint path.
- Database steps are `read`, `save`, `commit` and `roll back`, never SQL verbs. The schema prefix
  goes in parentheses (`(se_*)`) only when it is the only way to say which data is meant.
- A return arrow (`-->`) is drawn only when what comes back matters to the next step.

## What a flow diagram leaves to notes

- The happy path is the diagram. A decision is drawn as `alt` only when the flow really takes two
  paths (the import retry); otherwise it is a `note`.
- Failures go in a `note` on the participant that owns the unit of work, naming the mapped error
  and what the page does with it.
- A page that waits for the overview after a save has a note with the 2 second limit and what it shows
  when the overview is still behind.
- What happens when a subscriber fails is drawn in `deliver-messages`. It never fails the sender's save.
- Failure notes name the status class: 400 invalid input, 404 unknown target, 409 conflict with
  stored state, 500 failed save.
- A shortcut that skips steps (for example, today's rates already stored) is a note beside the
  step it skips.

## When to change a diagram

| Code change | Diagram change |
|---|---|
| New route in `Program.webApp` | a new file, or extend the owning flow |
| New bus subscription in `Subscriptions.register` | a new section in the subscriber's diagram; the sender's diagram already ends at the bus |
| Changed `ProjectReference` in a `.fsproj` under `src/` | the C4 diagrams: see [C4 diagrams](#c4-diagrams) |
| New call from the focus to another module | add that call, one level deep |
| Route or module removed | reduce, then delete the file and its SVG together |
| Label or endpoint path renamed | edit the label; keep the steps |

## C4 diagrams

Two C4 component diagrams under [`c4/`](c4/) show which project references which.

| Diagram | Shows |
|---|---|
| `modules` | the references between the modules, grouped into read models, write modules and messaging |
| `foundations` | the references to `Shared` and `Persistence`, and which modules have tables of their own |

- A changed project reference means a changed diagram: every `ProjectReference` in the `.fsproj` files
  under `src/` is either drawn in one of the two or named in its caption as left out.
- An arrow points from the project that has the reference to the one it references. Its label, when it
  has one, says what the reference is for, such as the message a read model follows.
- A new module is added to `foundations` too, with its table prefix or "no tables".
- The dependencies themselves are decided in
  [ADR 0008](../adr/0008-module-per-project-with-owned-schema.md).

## Rendering

[`render.sh`](render.sh) renders every `flows/*.puml` and `c4/*.puml` into `svg/<slug>.svg`. Run it after editing a
diagram and commit the regenerated SVG with the source.

The script uses PlantUML's built-in Smetana layout, so no Graphviz install is needed.

## Source of truth per flow

One diagram per focus module, with its entry points as sections.

| Flow | Focus | Re-read to check for drift |
|---|---|---|
| `update-current-account` | `Accounts.Current` | `createAccountHandler CurrentAccountKind`, `Current.create`, `cashHandler`, `Current.updateCashAccount`, `followSave`, `renderSaved` |
| `transactions` | `Savings.Transactions` | `createAccountHandler SavingsAccount`, `Transactions.create`, `manualEntryHandler`, `Api.TransactionForm.toTransaction`, `Api.ManualEntry.store`, `Transactions.apply`, `followSave`, `renderSaved`, `transactionsHandler`, `Transactions.read` |
| `import-avanza-export` | `Avanza.Import` | `importHandler`, `Import.parse`, `Securities.resolveMany`, `applyWithRetry`, `Transactions.apply`, `followSave`, `renderSaved` |
| `get-security` | `Securities` | `Securities.resolve`, `Securities.resolveMany` |
| `refresh-security-prices` | `Securities` | `pricesRefreshHandler`, `PricesRefreshService`, `refreshHeldPrices`, `Securities.refreshPrices` |
| `refresh-exchange-rates` | `Rates` | `ratesRefreshHandler`, `ratesHandler`, `RatesRefreshService`, `Rates.refreshExchangeRates`, `Rates.exchangeRates` |
| `overview-savings` | `Accounts.Overview` | `Subscriptions.register`, `Overview.registerSavingsAccount`, `Overview.updateSavings`, `Overview.updatePrice`, `Overview.updateRates`, `accountsHandler`, `accountPageHandler`, `Overview.list`, `Overview.read` |
| `users` | `Users` | `Subscriptions.register`, `Users.registerSavingsAccount`, `Users.registerCurrentAccount`, `renderAccounts`, `Views.Accounts.accountsPage`, `Users.list` |
| `read-securities` | `Securities` | `securitiesHandler`, `Views.Securities.securitiesPage`, `Securities.list` |
| `categorise-security` | `Securities` | `categoryHandler`, `Securities.categorise` |
| `sign-in` | `Web` (`Api.Login`) | `requireSignIn`, `rejectOtherFingerprint`, `loginPageHandler`, `signInHandler`, `verifyCode`, `refusal`, `logoutPageHandler`, `signOutHandler`, `Credentials.verify`, `AuthenticatorCode.verify` |
| `deliver-messages` | `SqliteBus` | `SqliteBus.send`, `SqliteBus.run`, `MessageDeliveryService`, `Subscriptions.register` |
| `allocations-update` | `Overview.Allocations` | `Subscriptions.register`, `Allocations.updateSavings`, `Allocations.updateCurrent`, `Allocations.updatePrice`, `Allocations.updateCategory`, `Allocations.updateRates`, `accountsHandler`, `Views.Accounts.accountsPage`, `Allocations.read` |
