# 0008 — Module per project with owned schema

## Status

Accepted

## Context

The tracker stores data that several concerns touch: an import parses a broker's export, a
transactions module stores what an account holds, an overview module summarises it, and a bus
connects them. A single assembly would let any of them read or write any table, which makes
the boundary between "what was imported" and "what the position is" easy to blur and hard to
enforce.

A bus with no contract of its own had the same problem in the other direction: its only
implementation closed the overview update over one database handle, so a caller could not
substitute it and the domain layer could not publish at all.

## Decision

Each concern is its own F# library project under `src/`, and the dependency direction between
them is fixed:

```
Shared ← Persistence ← Accounts.Current
                     ← Rates
                     ← Messaging ← Securities ← Savings.Transactions
                     ← Messaging ← Avanza.Import
                     ← Messaging ← SqliteBus
Accounts.Overview ← Shared, Persistence, Savings.Transactions, Accounts.Current,
                    Securities, Rates
Overview.Allocations ← Shared, Persistence, Savings.Transactions, Accounts.Current,
                       Securities, Rates
EmergencyCash ← Shared, Persistence, Securities, Overview.Allocations
TargetAllocation ← Shared, Persistence, Securities, Overview.Allocations
Users ← Shared, Persistence, Savings.Transactions, Accounts.Current
Authentication.Credentials (references no other project)
Authentication.AuthenticatorCode (references no other project)
Web  → SqliteBus, Messaging, Persistence, Shared, Avanza.Import, Rates, Securities,
       Savings.Transactions, Accounts.Overview, Accounts.Current, Overview.Allocations,
       EmergencyCash, TargetAllocation, Users, Authentication.Credentials,
       Authentication.AuthenticatorCode
```

- `Messaging` is the bus contract and nothing else: `MessageBus`. It references
  `Persistence` because a send carries the database handle the change was written through, and
  reports a `DatabaseError` when the message cannot be stored.
- `SqliteBus` implements that contract, with no domain references. It stores each message in its
  own table, with prefix `mq_`, and delivers it later ([0012](0012-durable-messaging.md)). The
  composition root — the web app and the tests — constructs the bus and owns every
  subscription, so nothing below the edge knows which handlers exist.
- `Avanza.Import` takes a `MessageBus` and publishes what it wrote; it does not reference
  `SqliteBus`. `Savings.Transactions`, `Accounts.Current` and `Rates` take the bus's `send` as a
  function and do not reference `Messaging`. A failed send surfaces as an error of the module
  itself, such as `TransactionError.MessageNotStored`, and the owner of the unit of work rolls it
  back.
- `Accounts.Overview` references `Accounts.Current` to subscribe to `CurrentAccountCreated` and
  `CashUpdate`, and `Securities` and `Rates` to value positions; record types stay in the module
  that owns them rather than in `Shared`.
- `Overview.Allocations` is a second read model: what one user holds across their accounts, per
  security category in SEK, with table prefix `al_`. There is no allocation over all users.
  It references the same modules as `Accounts.Overview`, does not reference `Messaging`, and is
  independent of `Accounts.Overview`: it keeps its own quantities, prices, categories and cash, and
  never reads `ov_` tables. It reads and writes only `al_`.
- `EmergencyCash` stores the cash each user keeps aside for emergencies, with table prefix `ec_`, and
  calculates an allocation without it. It references `Overview.Allocations` for the `Allocation` and
  `Holding` types and `Securities` for the categories. It does not read `al_` tables: the caller passes
  the allocation in. It sends and receives no messages, because the adjustment is calculated on every
  read and always uses the stored amount.
- `TargetAllocation` stores the one target allocation that all users share, with table prefix `ta_`, and
  calculates how far an allocation is from it. Its schema script fills in 100 % Cash, so there is always
  a target to read. It references `Securities` for the categories and `Overview.Allocations` for the
  `Allocation` type. It does not read `al_` tables: the caller passes the allocation in. It sends and
  receives no messages.
- `Users` is a third read model: the users who own accounts, with table prefix `us_`. It references
  `Savings.Transactions` and `Accounts.Current` to subscribe to `SavingsAccountCreated` and
  `CurrentAccountCreated`, and does not reference `Messaging`. It keeps the list of users out of the
  modules that own accounts. The bus runs all handlers of a message in one transaction
  ([0012](0012-durable-messaging.md)), so a user is listed as soon as the overview knows their first
  account.
- `Authentication.Credentials` checks the username and password and limits sign-in attempts. It
  references no other SavingsTracker project and has no tables; attempts are counted in memory.
- `Authentication.AuthenticatorCode` checks the six-digit codes of an authenticator app and accepts
  each one once. It references no other SavingsTracker project and has no tables; the caller passes in
  the functions that read and write the last used step.
- `Accounts.Overview` does not reference `Messaging`. It reads through the read-only `Query` and
  updates through `Database`, returning its own error type; the composition root adapts that
  to a handler result.
- Persistence hands out one connection per unit of work (`Connection.beginTransaction`), so
  several may be open at once, and reads go through the read-only `Query` surface
  (`Connection.readDatabase`), which has no `execute`. The import opens, commits and rolls
  back its own units of work.
- Each module's SQL mentions only tables carrying its own prefix. `Shared`, `Persistence`,
  `Messaging`, `Avanza.Import`, `Authentication.Credentials` and
  `Authentication.AuthenticatorCode` contain no table references at all.
- The schema rule is enforced by `tests/SavingsTracker.ArchitectureTests`, which scans every
  library project's compiled and embedded SQL against a hardcoded ownership map. A project
  under `src/` with no entry in the map fails the suite, so adding a module forces the
  ownership decision into review.

## Consequences

- The public surface of each concern is its `.fsi` file, and its data boundary is its table
  prefix; both are readable without reading the implementations.
- Wiring lives at the edges: the web app opens one connection string, runs the schema scripts
  in a unit of work, subscribes the read models once at startup, runs the
  delivery of messages, and hands the bus and the connection to the import. Tests do the same against one shared temp-file
  database.
- A concern that genuinely needs another module's tables will surface as an architecture-test
  failure, which is the point: the shortcut is visible, not silent.
- Swapping the bus is a change at the composition root only; the domain modules keep taking
  `MessageBus`.
