namespace SavingsTracker.Persistence

open System
open Microsoft.Data.Sqlite

type ConnectionString = ConnectionString of string

type Row = (string * obj) list

type Database =
    abstract execute: sql: string * parameters: (string * obj) list -> int
    abstract query: sql: string * parameters: (string * obj) list -> Row list

type Transaction =
    abstract commit: unit -> unit
    abstract rollback: unit -> unit

type Connection = Connection of Database * Transaction

module private Sqlite =
    let bindParameters (command: SqliteCommand) (parameters: (string * obj) list) =
        for (name, value) in parameters do
            command.Parameters.AddWithValue(name, value) |> ignore

    /// Attaches the pending transaction to a command, if one is still open.
    let enlist (command: SqliteCommand) (pending: SqliteTransaction option) =
        match pending with
        | Some transaction -> command.Transaction <- transaction
        | None -> ()

    let databaseOf (connection: SqliteConnection) (pending: SqliteTransaction option ref) : Database =
        { new Database with
            member _.execute(sql, parameters) =
                use command = connection.CreateCommand()
                command.CommandText <- sql
                enlist command pending.Value
                bindParameters command parameters
                command.ExecuteNonQuery()

            member _.query(sql, parameters) =
                use command = connection.CreateCommand()
                command.CommandText <- sql
                enlist command pending.Value
                bindParameters command parameters
                use reader = command.ExecuteReader()

                [
                    while reader.Read() do
                        [
                            for index in 0 .. reader.FieldCount - 1 ->
                                let value: obj =
                                    if reader.IsDBNull index then
                                        (DBNull.Value :> obj)
                                    else
                                        reader.GetValue index

                                reader.GetName index, value
                        ]
                ] }

module Persistence =
    let openConnection (connectionString: ConnectionString) : Connection =
        let (ConnectionString text) = connectionString
        let connection = new SqliteConnection(sprintf "Data Source=%s" text)
        connection.Open()
        let pending = ref (Some(connection.BeginTransaction()))

        let transaction =
            { new Transaction with
                member _.commit() =
                    match pending.Value with
                    | Some open_ ->
                        open_.Commit()
                        open_.Dispose()
                        pending.Value <- None
                    | None -> ()

                member _.rollback() =
                    match pending.Value with
                    | Some open_ ->
                        open_.Rollback()
                        open_.Dispose()
                        pending.Value <- None
                    | None -> () }

        Connection(Sqlite.databaseOf connection pending, transaction)
