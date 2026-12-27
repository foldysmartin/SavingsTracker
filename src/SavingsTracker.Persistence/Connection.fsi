namespace SavingsTracker.Persistence

/// Where the SQLite database lives.
type ConnectionString = ConnectionString of string

/// Why SQLite rejected a statement that had to be stored.
type DatabaseError = DatabaseError of reason: string

/// A result row: field name to value. A SQL NULL value is DBNull.
type Row = Map<string, obj>

/// The read surface: statements only.
type Query =
    /// Executes a query and returns the result rows.
    abstract query: sql: string * parameters: (string * obj) list -> Row list
    /// Executes a query and returns its first row; None when there is none.
    abstract querySingle: sql: string * parameters: (string * obj) list -> Row option

/// An open SQLite database that can also write. Enlists in the unit of work that owns it.
type Database =
    inherit Query
    /// Executes a non-query statement and returns the affected row count.
    abstract execute: sql: string * parameters: (string * obj) list -> int

/// One open database transaction, on its own connection.
type UnitOfWork =
    /// The handle whose statements run inside this transaction.
    abstract Database: Database
    /// Commits the statements. Single use.
    abstract commit: unit -> unit
    /// Discards the statements. Single use.
    abstract rollback: unit -> unit

/// An open connection string. Units of work opened from it are independent.
type Connection =
    /// Opens a new unit of work on a fresh connection.
    abstract beginTransaction: unit -> UnitOfWork

module Connection =
    /// A read-only handle on its own connection. Treat it as a read replica.
    val readDatabase: connection: Connection -> Query

module Persistence =
    /// Opens a connection to the database the connection string names.
    val openConnection: connectionString: ConnectionString -> Connection
