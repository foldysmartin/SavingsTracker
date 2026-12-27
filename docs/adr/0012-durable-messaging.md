# 0012 — Durable messaging

## Status

Accepted

Supersedes the rule in [0009](0009-sqlite-shared-file-schema-prefixes.md) that an import and its
overview update share one database transaction, and the rule in
[0008](0008-module-per-project-with-owned-schema.md) that a failing subscriber fails the save.

## Context

Subscribers ran inside the save that sent the message. A fault in the overview or the allocations
therefore refused a correct save, and a save held SQLite's only write lock for as long as every read
model needed. An exchange rate download held the lock while it waited for the network.

Running subscribers after the save, in memory, would lose the messages of a process that stops between
the two. A message broker would be another server to run for an app with one user.

## Decision

`SavingsTracker.SqliteBus` stores each message in the app's own SQLite file, in the table `mq_message`,
and delivers it later.

- **Sending.** A module sends a message through the `Database` it writes with, so the change and its
  message are committed or rolled back together. When the message cannot be stored, the save fails and
  the reason is logged as an error.
- **Delivery.** `SqliteBus.run` delivers on a background thread. The web app runs it in a hosted service,
  which logs an exception that ends it and starts it again a second later. Messages left by an earlier
  process are delivered after a restart.
- **Order.** Messages are delivered one at a time, in the order they were stored, and the handlers of a
  message run in the order they were registered.
- **Effects once.** The writes of a message's handlers and the removal of the message are one
  transaction.
- **Failing handlers.** When a handler returns an error or throws, the writes of that message are rolled
  back. The message stays in the table with the error, is not tried again, and later messages are
  delivered. The same holds for a message that has no handler or cannot be read. A locked database is
  not a failure: the delivery keeps trying.
- **Versions.** Every account has a version, which each write raises by one. The messages about an
  account carry it, and the overview stores the last one it applied.
- **Pages.** After creating an account, importing, adding a transaction or setting the cash, the page
  waits until the overview has the saved version. After two seconds it answers with status 200 and
  "Saved. Totals are still updating; reload to see them.", and an error is logged with the account and
  both versions. Changes of prices, rates and categories concern no single account, so their pages do
  not wait.
- **Cash.** The cash form carries the version it was shown with. An update from an out-of-date page is
  refused with status 409.
- **No web request inside a transaction.** Rates, prices and securities are fetched before the
  transaction that stores them begins, so a slow service never holds the write lock.

## Consequences

- A fault in a read model no longer refuses a save. Its page says that the totals are behind, and the
  error is in the log and in `mq_message`.
- The read models can be behind the modules they follow, normally for some milliseconds. A test that
  reads them waits for the version it expects.
- A message that was set aside is a fault to repair by hand in the database, and totals can be wrong
  until then. For a price, a rate or a category, `mq_message.error` is the only record of it.
- A later message for the same account hides an earlier one that was set aside, because the overview's
  version moves past it.
- When a cash update was set aside, the overview keeps the old version, so every later cash update of
  that account is refused with status 409.
- Messages are stored as JSON under the short name of their type. Renaming a message type, or changing
  its fields, can leave stored messages that cannot be read.
- One thread delivers every message, so a slow handler delays the pages that wait.
