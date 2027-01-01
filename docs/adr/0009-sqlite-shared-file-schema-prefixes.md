# 0009 — SQLite shared file with schema prefixes

## Status

Accepted

## Context

The tracker is local and single-user. The data it keeps — transactions and the position they
sum up to — fits comfortably in an embedded database, and a server would add operations work
the application does not need. Two modules must write to the same database so an import and
its overview update commit together.

## Decision

One SQLite database file for the app, and one shared temporary file per test process.

- The web app resolves `Storage:DatabasePath` (default `data/savingstracker.db` under the
  content root), creates the directory when absent, opens one connection at startup, runs both
  schema scripts, and holds that handle for the life of the process. The scripts are
  idempotent (`create ... if not exists`), so startup is repeatable.
- Tests open one file under the system temp directory, apply the schema once, and delete the
  file and its `-wal`/`-shm` siblings when the process exits. Every connection opens with
  `journal_mode=WAL` and a busy timeout, so parallel scenarios contending for one file wait for
  the write lock instead of failing; each web and account-list scenario has users
  of its own, and the others an account name of their own.
- Each module owns tables with its own prefix (`tx_`, `ov_`) and its schema lives in an
  embedded `.sql` resource; see [0008](0008-module-per-project-with-owned-schema.md).
- A table that holds data per account identifies it with the two columns `user_name` and `account_name`,
  both in the normalized form of their types. They start its primary key or unique indexes, and every
  condition, join and conflict clause on an account uses both. An account name is unique only among the
  accounts of its user.
- `decimal` values are stored as `INTEGER` minor units at a fixed scale — money at 2 decimal
  places, price as full-precision text so no rounding happens at the storage boundary. Dates
  are ISO `yyyy-MM-dd` `TEXT`; currencies are the three-letter code.
- Transactions are stored once per trading event with a unique index over user, account, date,
  kind, and ISIN; duplicates are rejected there rather than by a pre-check.

## Consequences

- `dotnet test` needs no database server; one temp-file database per test process serves every
  scenario, and the users and accounts they name keep them apart.
- A corrupted database file is replaceable by re-importing the source export, which the
  import's idempotency makes lossless.
- Cross-module queries over both prefixes would break the ownership rule; reporting that
  spans modules belongs at the edge, which is where the web app already sits.
