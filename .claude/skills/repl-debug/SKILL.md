---
name: repl-debug
description: Debug the SavingsTracker F# libraries with dotnet fsi against a throwaway SQLite database.
---

# REPL debugging

Use `dotnet fsi` from the repository root to poke at the libraries directly — parsing a CSV,
checking what `apply` stores, or reading the overview — without running the web app.

## Requirements

The libraries must be built first, because the script references their DLLs:

```
dotnet build SavingsTracker.slnx
```

## Script

Save this as a `.fsx` under `temp/` (it is gitignored) and adapt it:

```fsharp
// temp/probe.fsx — run with: dotnet fsi temp/probe.fsx
// #r paths resolve relative to the script's directory, hence the leading "../".
#r "../src/SavingsTracker.Shared/bin/Debug/net10.0/SavingsTracker.Shared.dll"
#r "../src/SavingsTracker.Persistence/bin/Debug/net10.0/SavingsTracker.Persistence.dll"
#r "../src/SavingsTracker.Messaging/bin/Debug/net10.0/SavingsTracker.Messaging.dll"
#r "../src/SavingsTracker.Broker.Transactions/bin/Debug/net10.0/SavingsTracker.Broker.Transactions.dll"
#r "../src/SavingsTracker.Broker.Overview/bin/Debug/net10.0/SavingsTracker.Broker.Overview.dll"
#r "../src/SavingsTracker.InMemoryBus/bin/Debug/net10.0/SavingsTracker.InMemoryBus.dll"
#r "../src/SavingsTracker.Avanza.Import/bin/Debug/net10.0/SavingsTracker.Avanza.Import.dll"
#r "nuget: Microsoft.Data.Sqlite, 10.0.15"

open System
open System.IO
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Broker
open SavingsTracker.Messaging
open SavingsTracker.InMemoryBus
open SavingsTracker.Avanza.Import

// A throwaway database file under temp/ (gitignored): units of work each open their own
// connection, so :memory: would not be shared between them.
let path = Path.Combine(__SOURCE_DIRECTORY__, sprintf "probe-%s.db" (Guid.NewGuid().ToString("N")))
let connection = Persistence.openConnection (ConnectionString path)
let bus = InMemoryBus.create ()

bus.subscribe<TransactionsWritten, OverviewError> (fun database written ->
    Overview.update database written.BrokerId written.Transactions)

let schema = connection.beginTransaction ()
schema.Database.execute (Transactions.schemaScript, []) |> ignore
schema.Database.execute (Overview.schemaScript, []) |> ignore
schema.commit ()

let brokerId = BrokerId.parse "AVANZA" |> Result.defaultWith failwith
let csv = "Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN\n2025-07-15;Köp;8;45,25;-3622,46;SEK;9,98;IE00B77D4428\n"

printfn "import: %A" (Import.parse bus connection brokerId csv)

let work = connection.beginTransaction ()
printfn "stored: %A" (Transactions.read work.Database brokerId)
work.rollback ()

printfn "overview: %A" (Overview.read (Connection.readDatabase connection) brokerId)

```

## Notes

- `Connection` is an open connection string, not a handle: call `beginTransaction` for each unit
  of work and `commit`/`rollback` it once. `Database` can write; `Query` (from
  `Connection.readDatabase`) cannot.
- The bus publishes `TransactionsWritten`; nothing updates the overview unless a handler is
  subscribed, as in the script.
- `Persistence.openConnection` holds no open connection, so you can also read through a second
  connection while a unit of work is open; it sees committed state only.
- Keep probe scripts in `temp/`; nothing there is committed.
