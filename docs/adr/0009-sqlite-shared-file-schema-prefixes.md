# 0009 — SQLite shared file with schema prefixes

## Status

Accepted

## Context

The tracker is local and single-user. The data it keeps — transactions and the position they
sum up to — fits comfortably in an embedded database, and a server would add operations work
the application does not need. The modules share one database because a change and the messages
about it must commit together; see [0012](0012-durable-messaging.md).

## Decision

One SQLite database file for the app, and one shared temporary file per test process.

- The web app keeps its data in the file that `Storage:DatabasePath` names, by default
  `data/savingstracker.db` under the content root.
- Tests open one file under the system temp directory, apply the schema once, and delete the
  file and its `-wal`/`-shm` siblings when the process exits. Every connection opens with
  `journal_mode=WAL` and a busy timeout, so parallel scenarios contending for one file wait for
  the write lock instead of failing; each scenario isolates itself with its own account id.
- Each module owns tables with its own prefix (`tx_`, `ov_`) and its schema lives in an
  embedded `.sql` resource; see [0008](0008-module-per-project-with-owned-schema.md).

## Consequences

- `dotnet test` needs no database server; one temp-file database per test process serves every
  scenario, and account ids keep them apart.
- Cross-module queries over both prefixes would break the ownership rule; reporting that
  spans modules belongs at the edge, which is where the web app already sits.
