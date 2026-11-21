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
#r "../src/SavingsTracker.Broker.Transactions/bin/Debug/net10.0/SavingsTracker.Broker.Transactions.dll"
#r "../src/SavingsTracker.Broker.Overview/bin/Debug/net10.0/SavingsTracker.Broker.Overview.dll"
#r "../src/SavingsTracker.InMemoryBus/bin/Debug/net10.0/SavingsTracker.InMemoryBus.dll"
#r "../src/SavingsTracker.Avanza.Import/bin/Debug/net10.0/SavingsTracker.Avanza.Import.dll"
#r "nuget: Microsoft.Data.Sqlite, 10.0.15"

open System
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Broker
open SavingsTracker.InMemoryBus
open SavingsTracker.Avanza.Import

// A throwaway in-memory database; nothing is pending until a unit of work begins one.
match Persistence.openConnection (ConnectionString ":memory:") with
| Connection(database, root) ->
    let schema = root.beginTransaction ()
    database.execute (Transactions.schemaScript, []) |> ignore
    database.execute (Overview.schemaScript, []) |> ignore
    schema.commit ()

    // Import.parse begins, commits or rolls back its own transaction.
    let csv = "Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN\n2025-07-15;Köp;8;45,25;-3622,46;SEK;9,98;IE00B77D4428\n"

    printfn "import: %A" (Import.parse (Connection(database, root)) csv)
    printfn "stored: %A" (Transactions.read database (BrokerId.Broker "AVANZA"))
    printfn "overview: %A" (Overview.read database (BrokerId.Broker "AVANZA"))
```

## Notes

- `Transaction` names two types: `SavingsTracker.Persistence.Transaction` (the database
  transaction) and `SavingsTracker.Broker.Transaction` (the domain case). Qualify when both
  namespaces are open.
- `openConnection` returns a root handle with no transaction pending; every unit of work —
  including an import — begins its own and commits or rolls it back.
- Keep probe scripts in `temp/`; nothing there is committed.
