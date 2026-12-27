namespace SavingsTracker.Persistence

open System
open Microsoft.Data.Sqlite

type ConnectionString = ConnectionString of string

type DatabaseError = DatabaseError of reason: string

type Row = Map<string, obj>

type Query =
    abstract query: sql: string * parameters: (string * obj) list -> Row list
    abstract querySingle: sql: string * parameters: (string * obj) list -> Row option

type Database =
    inherit Query
    abstract execute: sql: string * parameters: (string * obj) list -> int

type UnitOfWork =
    abstract Database: Database
    abstract commit: unit -> unit
    abstract rollback: unit -> unit

type Connection = abstract beginTransaction: unit -> UnitOfWork

module private Sqlite =
    let bindParameters (command: SqliteCommand) (parameters: (string * obj) list) =
        for (name, value) in parameters do
            command.Parameters.AddWithValue(name, value) |> ignore

    /// Opens a connection and makes it safe for several writers on one file: WAL lets readers and a
    /// writer proceed together, and the busy timeout makes a contending writer wait rather than fail.
    let openAndConfigure (connectionString: string) : SqliteConnection =
        let connection = new SqliteConnection(sprintf "Data Source=%s" connectionString)
        connection.Open()

        use command = connection.CreateCommand()
        command.CommandText <- "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;"
        command.ExecuteNonQuery() |> ignore

        connection

    let private currentRow (reader: SqliteDataReader) : Row =
        Map.ofList
            [
                for index in 0 .. reader.FieldCount - 1 ->
                    let value: obj =
                        if reader.IsDBNull index then
                            (DBNull.Value :> obj)
                        else
                            reader.GetValue index

                    reader.GetName index, value
            ]

    let readRows (command: SqliteCommand) : Row list =
        use reader = command.ExecuteReader()

        [
            while reader.Read() do
                currentRow reader
        ]

    let readFirstRow (command: SqliteCommand) : Row option =
        use reader = command.ExecuteReader()
        if reader.Read() then Some(currentRow reader) else None

    /// Runs one statement. CreateCommand assigns the connection's open transaction to the command, if
    /// there is one.
    let run (connection: SqliteConnection) (sql: string) (parameters: (string * obj) list) (execute: SqliteCommand -> 'result) : 'result =
        use command = connection.CreateCommand()
        command.CommandText <- sql
        bindParameters command parameters
        execute command

    let databaseOf (connection: SqliteConnection) : Database =
        { new Database with
            member _.execute(sql, parameters) =
                run connection sql parameters (fun command -> command.ExecuteNonQuery())

            member _.query(sql, parameters) = run connection sql parameters readRows

            member _.querySingle(sql, parameters) = run connection sql parameters readFirstRow }

    /// A read handle opens its own short-lived connection per statement and never exposes writes.
    let queryOf (connectionString: string) : Query =
        { new Query with
            member _.query(sql, parameters) =
                use connection = openAndConfigure connectionString
                run connection sql parameters readRows

            member _.querySingle(sql, parameters) =
                use connection = openAndConfigure connectionString
                run connection sql parameters readFirstRow }

    let beginTransaction (connectionString: string) : UnitOfWork =
        let connection = openAndConfigure connectionString

        let transaction =
            try
                connection.BeginTransaction()
            with _ ->
                connection.Dispose()
                reraise ()

        let database = databaseOf connection

        // A finished transaction refuses to finish again. One whose commit failed is still open, so it
        // can be rolled back.
        let finish (complete: SqliteTransaction -> unit) =
            complete transaction
            transaction.Dispose()
            connection.Dispose()

        { new UnitOfWork with
            member _.Database = database
            member _.commit() = finish (fun current -> current.Commit())
            member _.rollback() = finish (fun current -> current.Rollback()) }

/// The implementation behind a Connection: it keeps the connection string, never an open handle.
type private SqliteConnection(connectionString: string) =
    interface Connection with
        member _.beginTransaction() = Sqlite.beginTransaction connectionString

    member _.ReadDatabase : Query = Sqlite.queryOf connectionString

module Connection =
    let readDatabase (connection: Connection) : Query =
        match connection with
        | :? SqliteConnection as sqlite -> sqlite.ReadDatabase
        | _ -> invalidOp "This connection cannot hand out a read handle."

module Persistence =
    let openConnection (connectionString: ConnectionString) : Connection =
        let (ConnectionString text) = connectionString
        SqliteConnection text :> Connection
