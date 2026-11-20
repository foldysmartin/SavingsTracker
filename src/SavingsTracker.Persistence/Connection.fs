namespace SavingsTracker.Persistence

type ConnectionString = ConnectionString of string

type Row = (string * obj) list

type Database =
    abstract execute: sql: string * parameters: (string * obj) list -> int
    abstract query: sql: string * parameters: (string * obj) list -> Row list

type Transaction =
    abstract commit: unit -> unit
    abstract rollback: unit -> unit

type Connection = Connection of Database * Transaction

module Persistence =
    let openConnection (connectionString: ConnectionString) : Connection =
        ignore connectionString
        failwith "not implemented"
