# Flow diagrams

How this repository draws its user-facing flows, and the rules a diagram must follow.

## What a flow diagram is

A C4 **dynamic** diagram, one per user-facing flow, under [`flows/`](flows/). A reader opens one
file and can answer: which `src/*.fsproj` projects a request touches, in what order, what each one
reads or writes, and which part of the database it owns.

The diagrams are documentation of behaviour that already exists. They never describe planned work.

## Containers

- One `Container` per participating `src/*.fsproj`. A flow draws only the projects it reaches.
- `SavingsTracker.Shared`, `SavingsTracker.Persistence` and `SavingsTracker.Messaging` never get a
  container, even when a flow passes through them.
- `SQLite` is the one `ContainerDb`: `savingstracker.db`, a single shared file.
- The bus is a `Container` named `InMemoryBus`, annotated with its `Messaging` contract.
- Systems outside the process are `System_Ext`: the ECB feed, OpenFIGI and Yahoo.
- Web-side participants sit in a `Container_Boundary("SavingsTracker.Web")`; library participants
  sit in `Container_Boundary("SavingsTracker libraries · in process")`.

## Relationships

- `Rel(source, target, "n label", "techn")`.
- `n` numbers the step. When a file holds more than one scenario, the number restarts at 1 per
  scenario and carries a scenario letter (`1a`, `2a`, `1b`, …).
- `label` names the call or the SQL effect. A SQL effect carries the schema prefix it touches
  (`insert tx_*`, `upsert ov_*`, `select er_*`), so the diagram doubles as a table-owner map.
- `techn` is exactly one of `in-process`, `SQL`, `HTTPS`.

| Module | Prefix |
|---|---|
| `Savings.Transactions` | `tx_*` |
| `Accounts.Overview` | `ov_*` |
| `Accounts.Current` | `ca_*` |
| `Rates` | `er_*` |
| `Securities` | `se_*` |

## Focus

- A diagram has one focus module, plus at most a couple of handlers or entry points that call it.
- It draws the calls the focus makes one level deep. What a called module does in turn belongs to
  that module's own diagram and is left out.
- An event is drawn as the focus sending it to `InMemoryBus`, not as what its subscribers do.
- A flow diagram may be a sequence diagram. Database steps are written as actions (read, save,
  commit, roll back) on the data they touch ("Read the stored security"); the schema prefix goes
  in parentheses only when it is the only way to say which data (`(se_*)`).
- Arrow labels are descriptive sentences saying what is done, with the technical name in
  parentheses only when it helps find the code (a message type, a function, an endpoint path).

## What a dynamic diagram cannot say

- No decisions and no stop terminals. The happy path is the diagram.
- Failures go in a `note` on the step that owns the unit of work, naming the mapped error and what
  the page does with it.
- A shortcut that skips hops (for example, today's rates already stored) is a note, not a second
  edge.

## When to change a diagram

| Code change | Diagram change |
|---|---|
| New route in `Program.webApp` | a new file, or extend the owning flow |
| New bus subscription in `openDatabase` | extend every flow that sends that message |
| New `.fsproj` referenced by a flow | a new container in that flow only |
| Route or module removed | reduce, then delete the file and its SVG together |
| Label or endpoint path renamed | edit the label; keep the hops |

## Rendering

[`render.sh`](render.sh) renders every `flows/*.puml` into `svg/<slug>.svg`. Run it after editing a
diagram and commit the regenerated SVG with the source.

The script uses PlantUML's built-in Smetana layout, so no Graphviz install is needed. The C4
stdlib ships inside the PlantUML jar, so rendering is offline.

## Source of truth per flow

| Flow | Re-read to check for drift |
|---|---|
| `create-current-account` | `createAccountHandler CurrentAccountKind`, `Current.create`, `Overview.registerCurrentAccount` |
| `create-savings-account` | `createAccountHandler SavingsAccount`, `Transactions.create`, `Overview.registerSavingsAccount` |
| `manual-transaction-entry` | `manualEntryHandler`, `Api.TransactionForm.toTransaction`, `Api.ManualEntry.store`, `Securities.resolve`, `Transactions.apply` |
| `update-current-account-cash` | `cashHandler`, `Current.updateCashAccount`, `Overview.updateCurrent` |
| `import-avanza-export` | `importHandler`, `Avanza.Import.Import.parse`, `Securities.resolveMany`, `applyWithRetry`, `Transactions.apply` |
| `refresh-exchange-rates` | `ratesRefreshHandler`, `RatesRefreshService`, `Rates.refreshExchangeRates` |
| `refresh-security-prices` | `pricesRefreshHandler`, `PricesRefreshService`, `refreshHeldPrices`, `Securities.refreshPrices` |
| `read-views` | `accountsHandler`, `accountPageHandler`, `transactionsHandler`, `ratesHandler`, `Overview.list`/`read`, `Transactions.read`, `Rates.exchangeRates` |
