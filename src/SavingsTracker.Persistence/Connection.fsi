namespace SavingsTracker.Persistence

/// Where the SQLite database lives.
type ConnectionString = ConnectionString of string

/// A result row: field name to value, in result order. A SQL NULL value is DBNull.
type Row = (string * obj) list

/// An open SQLite database. Statements run through it enlist in the pending transaction
/// when one is open.
type Database =
    /// Executes a non-query statement and returns the affected row count.
    abstract execute: sql: string * parameters: (string * obj) list -> int
    /// Executes a query and returns the result rows.
    abstract query: sql: string * parameters: (string * obj) list -> Row list

/// A pending database transaction. Only the import module begins one.
type Transaction =
    /// Begins a transaction; fails if one is already pending.
    abstract beginTransaction: unit -> Transaction
    /// Commits the transaction's statements.
    abstract commit: unit -> unit
    /// Discards the transaction's statements.
    abstract rollback: unit -> unit

/// An open database together with the transaction its statements run inside.
type Connection = Connection of Database * Transaction

module Persistence =
    /// Opens a connection to the database the connection string names, with a transaction
    /// pending.
    val openConnection: connectionString: ConnectionString -> Connection
