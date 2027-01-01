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
#r "nuget: Microsoft.Data.Sqlite, 10.0.15"
#r "nuget: FSharp.SystemTextJson, 1.4.36"
#r "../src/SavingsTracker.Shared/bin/Debug/net11.0/SavingsTracker.Shared.dll"
#r "../src/SavingsTracker.Persistence/bin/Debug/net11.0/SavingsTracker.Persistence.dll"
#r "../src/SavingsTracker.Messaging/bin/Debug/net11.0/SavingsTracker.Messaging.dll"
#r "../src/SavingsTracker.SqliteBus/bin/Debug/net11.0/SavingsTracker.SqliteBus.dll"
#r "../src/SavingsTracker.Rates/bin/Debug/net11.0/SavingsTracker.Rates.dll"
#r "../src/SavingsTracker.Securities/bin/Debug/net11.0/SavingsTracker.Securities.dll"
#r "../src/SavingsTracker.Accounts.Current/bin/Debug/net11.0/SavingsTracker.Accounts.Current.dll"
#r "../src/SavingsTracker.Savings.Transactions/bin/Debug/net11.0/SavingsTracker.Savings.Transactions.dll"
#r "../src/SavingsTracker.Accounts.Overview/bin/Debug/net11.0/SavingsTracker.Accounts.Overview.dll"

open System
open System.IO
open System.Threading
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.SqliteBus
open SavingsTracker.Rates
open SavingsTracker.Securities
open SavingsTracker.Savings
open SavingsTracker.Accounts

// A throwaway database file under temp/ (gitignored): units of work each open their own
// connection, so :memory: would not be shared between them.
let path = Path.Combine(__SOURCE_DIRECTORY__, sprintf "probe-%s.db" (Guid.NewGuid().ToString("N")))
let connection = Persistence.openConnection (ConnectionString path)
let bus = SqliteBus.create connection

bus.subscribe<SavingsAccountCreated, OverviewError> Overview.registerSavingsAccount
bus.subscribe<TransactionsWritten, OverviewError> Overview.updateSavings

let committed (write: Database -> 'a) : 'a =
    let work = connection.beginTransaction ()
    let result = write work.Database
    work.commit ()
    result

committed (fun database ->
    for script in [
        Transactions.schemaScript
        Overview.schemaScript
        Rates.schemaScript
        Securities.schemaScript
        SqliteBus.schemaScript
    ] do
        database.execute (script, []) |> ignore)

let accountId =
    {
        User = NormalizedName.parse "PROBE" |> Result.defaultWith failwith
        Account = NormalizedName.parse "PROBE" |> Result.defaultWith failwith
    }

let amount = Money.parse SEK "1000.00" |> Result.defaultWith failwith

printfn "created: %A" (committed (fun database -> Transactions.create bus.send database accountId SEK))

printfn
    "applied: %A"
    (committed (fun database -> Transactions.apply bus.send database accountId [ Deposit(DateOnly(2025, 9, 1), amount) ]))

let query = Connection.readDatabase connection
printfn "stored: %A" (Transactions.read query accountId)

// Delivers the stored messages for a second. The overview is empty before.
let stopping = new CancellationTokenSource(TimeSpan.FromSeconds 1.0)
(bus.run stopping.Token).Wait()

printfn "overview: %A" (Overview.read query accountId)
printfn "messages left: %A" (query.query ("select type, error from mq_message", []))
```

## Notes

- `Connection` is an open connection string, not a handle: call `beginTransaction` for each unit
  of work and `commit`/`rollback` it once. `Database` can write; `Query` (from
  `Connection.readDatabase`) cannot.
- The bus stores every message in `mq_message`. Nothing updates the overview unless a handler is
  subscribed and `run` delivers the messages, as in the script. A failed delivery stays in the table
  with its error.
- `Persistence.openConnection` holds no open connection, so you can also read through a second
  connection while a unit of work is open; it sees committed state only.
- Keep probe scripts in `temp/`; nothing there is committed.
