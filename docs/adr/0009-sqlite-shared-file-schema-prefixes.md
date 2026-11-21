# 0009 — SQLite shared file with schema prefixes

## Status

Accepted

## Context

The tracker is local and single-user. The data it keeps — transactions and the position they
sum up to — fits comfortably in an embedded database, and a server would add operations work
the application does not need. Two modules must write to the same database so an import and
its overview update commit together.

## Decision

One SQLite database file for the app, `:memory:` for tests.

- The web app resolves `Storage:DatabasePath` (default `data/savingstracker.db` under the
  content root), creates the directory when absent, opens one connection at startup, runs both
  schema scripts, and holds that handle for the life of the process. The scripts are
  idempotent (`create ... if not exists`), so startup is repeatable.
- Each module owns tables with its own prefix (`tx_`, `ov_`) and its schema lives in an
  embedded `.sql` resource; see [0008](0008-module-per-project-with-owned-schema.md).
- `decimal` values are stored as `INTEGER` minor units at a fixed scale — money at 2 decimal
  places, price as full-precision text so no rounding happens at the storage boundary. Dates
  are ISO `yyyy-MM-dd` `TEXT`; currencies are the three-letter code.
- Transactions are stored once per trading event with a unique index over broker, date, kind,
  and ISIN; duplicates are rejected there rather than by a pre-check.
- An import's writes — its transactions and the overview update they cause — share one
  database transaction, so the two can never disagree. Tests observe this by beginning
  transactions explicitly; the app leaves none pending between requests.

## Consequences

- `dotnet test` needs no database server; every scenario gets a throwaway database.
- A corrupted database file is replaceable by re-importing the source export, which the
  import's idempotency makes lossless.
- Cross-module queries over both prefixes would break the ownership rule; reporting that
  spans modules belongs at the edge, which is where the web app already sits.
