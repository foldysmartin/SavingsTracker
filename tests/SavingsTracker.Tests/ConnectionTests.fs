namespace SavingsTracker.Tests

open System.IO
open global.Xunit
open Microsoft.Data.Sqlite
open SavingsTracker.Persistence
open SavingsTracker.Tests.Property

/// Contract checks for connections to a database that another transaction locks (ADR 0004). Each fact
/// has a database of its own, because it locks the whole file.
module ConnectionLockTests =
    /// Closes the connections to the file that are no longer in use.
    let private closeIdle (connectionString: string) =
        use pooled = new SqliteConnection(sprintf "Data Source=%s" connectionString)
        SqliteConnection.ClearPool pooled

    [<Fact>]
    let ``a unit of work that cannot begin leaves no connection open`` () =
        use file = new TemporaryDatabase([])
        // The shared cache reports the lock after one second instead of thirty.
        let connectionString = sprintf "%s;Default Timeout=1;Cache=Shared" file.Path
        let connection = Persistence.openConnection (ConnectionString connectionString)
        let lock = connection.beginTransaction ()

        Assert.Throws<SqliteException>(fun () -> connection.beginTransaction () |> ignore) |> ignore

        lock.rollback ()
        closeIdle connectionString
        closeIdle file.Path
        // SQLite deletes the write-ahead log when the last connection to the file closes.
        Assert.False(File.Exists(file.Path + "-wal"))
