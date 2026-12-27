namespace SavingsTracker.Tests.Property

open System
open System.IO
open global.Xunit
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Accounts

/// A SQLite file of its own with the given schemas applied, deleted when disposed.
type TemporaryDatabase(schemaScripts: string list) =
    let path =
        Path.Combine(Path.GetTempPath(), sprintf "savingstracker-property-%s.db" (Guid.NewGuid().ToString "N"))

    let connection = Persistence.openConnection (ConnectionString path)

    do
        let work = connection.beginTransaction ()

        for script in schemaScripts do
            work.Database.execute (script, []) |> ignore

        work.commit ()

    /// The file, for a test that copies it or opens it with other settings.
    member _.Path = path

    member _.Connection = connection

    interface IDisposable with
        member _.Dispose() =
            for suffix in [ ""; "-wal"; "-shm" ] do
                File.Delete(path + suffix)

/// Contract checks for the unit of work and the handles that read and write one SQLite file
/// (ADR 0004). Each fact has a database of its own.
module UnitOfWorkTests =
    let private rowsOf (connection: Connection) (table: string) : Row list =
        (Connection.readDatabase connection).query (sprintf "select * from %s" table, [])

    /// The one value a query returns, as text.
    let private textOf (database: Query) (sql: string) : string =
        database.query (sql, []) |> List.exactlyOne |> Map.toList |> List.exactlyOne |> snd |> string

    [<Theory>]
    [<InlineData(true)>]
    [<InlineData(false)>]
    let ``a finished unit of work cannot be finished again`` (committed: bool) =
        use file = new TemporaryDatabase([])
        let work = file.Connection.beginTransaction ()
        if committed then work.commit () else work.rollback ()

        Assert.Throws<InvalidOperationException>(work.commit) |> ignore
        Assert.Throws<InvalidOperationException>(work.rollback) |> ignore

    [<Fact>]
    let ``a unit of work whose commit fails can be rolled back`` () =
        use file =
            new TemporaryDatabase(
                [
                    "create table parent (id integer primary key)"
                    "create table child (parent_id integer references parent (id) deferrable initially deferred)"
                ]
            )

        let insertOrphan (work: UnitOfWork) =
            work.Database.execute ("insert into child (parent_id) values (1)", []) |> ignore

        let failing = file.Connection.beginTransaction ()
        insertOrphan failing
        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(failing.commit) |> ignore
        failing.rollback ()

        Assert.Empty(rowsOf file.Connection "child")
        let next = file.Connection.beginTransaction ()
        next.Database.execute ("insert into parent (id) values (1)", []) |> ignore
        insertOrphan next
        next.commit ()
        Assert.Single(rowsOf file.Connection "child") |> ignore

    [<Fact>]
    let ``every connection uses the write-ahead log and waits five seconds for a lock`` () =
        use file = new TemporaryDatabase([])
        let work = file.Connection.beginTransaction ()

        let settings =
            [
                for database in [ work.Database :> Query; Connection.readDatabase file.Connection ] ->
                    textOf database "PRAGMA journal_mode", textOf database "PRAGMA busy_timeout"
            ]

        work.rollback ()
        Assert.Equal<(string * string) list>(List.replicate 2 ("wal", "5000"), settings)

    [<Fact>]
    let ``a single read gives the first row, and nothing when there is none`` () =
        use file =
            new TemporaryDatabase(
                [ "create table entry (id integer, note text)"; "insert into entry values (2, null), (1, 'first')" ]
            )

        let work = file.Connection.beginTransaction ()

        for database in [ work.Database :> Query; Connection.readDatabase file.Connection ] do
            let first: Row option =
                database.querySingle ("select id, note from entry order by id desc", [])

            Assert.Equal(Some(Map.ofList [ "id", 2L :> obj; "note", DBNull.Value :> obj ]), first)
            Assert.Equal(None, database.querySingle ("select id from entry where id = @id", [ "@id", 3 :> obj ]))

        work.rollback ()

    [<Fact>]
    let ``a current account's cash is stored in minor units`` () =
        use file = new TemporaryDatabase([ Current.schemaScript ])
        let accountId = AccountId.parse "Cash" |> Result.defaultWith (fun reason -> failwith reason)
        let work = file.Connection.beginTransaction ()

        Current.create (fun _ _ -> Ok()) work.Database accountId SEK |> Result.isOk |> Assert.True
        Current.updateCashAccount (fun _ _ -> Ok()) work.Database accountId 1 750.75m |> Result.isOk |> Assert.True
        work.commit ()

        let stored = Connection.readDatabase file.Connection
        Assert.Equal("75075", textOf stored "select amount from ca_cash")
