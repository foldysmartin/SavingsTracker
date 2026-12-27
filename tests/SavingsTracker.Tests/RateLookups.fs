namespace SavingsTracker.Tests

open SavingsTracker.Persistence

/// Counts the lookups of the stored exchange rates, each of which is one query on er_snapshot.
type RateLookups() =
    let mutable count = 0

    let countLookup (sql: string) =
        if sql.Contains "er_snapshot" then
            count <- count + 1

    /// The lookups made while the last counted message was handled.
    member _.OfLastMessage = count

    /// Starts the count again, and gives a handler a database that hands every statement to the real one
    /// and counts the lookups.
    member _.Counting(inner: Database) : Database =
        count <- 0

        { new Database with
            member _.query(sql, parameters) =
                countLookup sql
                inner.query (sql, parameters)

            member _.querySingle(sql, parameters) =
                countLookup sql
                inner.querySingle (sql, parameters)

            member _.execute(sql, parameters) = inner.execute (sql, parameters) }
