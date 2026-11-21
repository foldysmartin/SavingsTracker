# 0008 — Module per project with owned schema

## Status

Accepted

## Context

The tracker stores data that several concerns touch: an import parses a broker's export, a
transactions module stores what the broker holds, an overview module summarises it, and a bus
connects them. A single assembly would let any of them read or write any table, which makes
the boundary between "what was imported" and "what the position is" easy to blur and hard to
enforce.

## Decision

Each concern is its own F# library project under `src/`, and the dependency direction between
them is fixed:

```
Shared ← Persistence ← Broker.Transactions ← Broker.Overview
                     ← InMemoryBus           ← Avanza.Import (also → InMemoryBus)
```

- Only `Avanza.Import` creates transactions and only it begins or commits the database
  transaction. `Broker.Transactions` and `Broker.Overview` insert and update on the database
  they are given but never commit.
- `Broker.Overview` never reads the transaction tables; it learns what was accepted from the
  payload passed through `InMemoryBus`.
- Each module's SQL mentions only tables carrying its own prefix. `Shared`, `Persistence`,
  `InMemoryBus`, and `Avanza.Import` contain no table references at all.
- The schema rule is enforced by `tests/SavingsTracker.ArchitectureTests`, which scans every
  library project's compiled and embedded SQL against a hardcoded ownership map. A project
  under `src/` with no entry in the map fails the suite, so adding a module forces the
  ownership decision into review.

## Consequences

- The public surface of each concern is its `.fsi` file, and its data boundary is its table
  prefix; both are readable without reading the implementations.
- Wiring lives at the edges: the web app opens one database, runs the schema scripts, and
  hands the connection to the import.
- A concern that genuinely needs another module's tables will surface as an architecture-test
  failure, which is the point: the shortcut is visible, not silent.
