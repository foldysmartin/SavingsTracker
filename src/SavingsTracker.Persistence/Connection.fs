namespace SavingsTracker.Persistence

open System
open Microsoft.Data.Sqlite

type ConnectionString = ConnectionString of string

type Row = (string * obj) list

type Database =
    abstract execute: sql: string * parameters: (string * obj) list -> int
    abstract query: sql: string * parameters: (string * obj) list -> Row list

type Transaction =
    abstract beginTransaction: unit -> Transaction
    abstract commit: unit -> unit
    abstract rollback: unit -> unit

type Connection = Connection of Database * Transaction

module private Sqlite =
    let bindParameters (command: SqliteCommand) (parameters: (string * obj) list) =
        for (name, value) in parameters do
            command.Parameters.AddWithValue(name, value) |> ignore

    let rec beginTransaction (connection: SqliteConnection) (pending: SqliteTransaction option ref) : Transaction =
        match pending.Value with
        | Some _ -> invalidOp "A transaction is already pending on this database."
        | None ->
            let open_ = connection.BeginTransaction()
            pending.Value <- Some open_

            { new Transaction with
                member _.commit() =
                    match pending.Value with
                    | Some current when obj.ReferenceEquals(current, open_) ->
                        current.Commit()
                        current.Dispose()
                        pending.Value <- None
                    | _ -> invalidOp "This transaction is not the pending one."

                member _.rollback() =
                    match pending.Value with
                    | Some current when obj.ReferenceEquals(current, open_) ->
                        current.Rollback()
                        current.Dispose()
                        pending.Value <- None
                    | _ -> invalidOp "This transaction is not the pending one."

                member _.beginTransaction() = beginTransaction connection pending }

    let databaseOf (connection: SqliteConnection) (pending: SqliteTransaction option ref) : Database =
        { new Database with
            member _.execute(sql, parameters) =
                use command = connection.CreateCommand()
                command.CommandText <- sql

                match pending.Value with
                | Some transaction -> command.Transaction <- transaction
                | None -> ()

                bindParameters command parameters
                command.ExecuteNonQuery()

            member _.query(sql, parameters) =
                    use command = connection.CreateCommand()
                    command.CommandText <- sql

                    match pending.Value with
                    | Some transaction -> command.Transaction <- transaction
                    | None -> ()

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
                    ]

}

module Persistence =
    let openConnection (connectionString: ConnectionString) : Connection =
        let (ConnectionString text) = connectionString
        let connection = new SqliteConnection(sprintf "Data Source=%s" text)
        connection.Open()
        let pending = ref None
        let database = Sqlite.databaseOf connection pending
        Connection(database, Sqlite.beginTransaction connection pending)
