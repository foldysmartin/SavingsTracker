namespace SavingsTracker.Tests

open System
open System.IO
open global.Xunit
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Securities

/// Contract checks for the securities library (ADR 0004). Each fact gets a temporary SQLite file
/// it applies the securities schema to and deletes when it finishes.
module SecuritiesTests =
    let private isin (text: string) =
        Isin.parse text |> Result.defaultWith (fun reason -> failwith reason)

    /// Opens a temporary SQLite file with the securities schema applied, returning the connection
    /// and the cleanup that deletes its files.
    let private tempDatabase () =
        let path =
            Path.Combine(Path.GetTempPath(), sprintf "savings-securities-%s.db" (Guid.NewGuid().ToString("N")))

        let connection = Persistence.openConnection (ConnectionString path)
        let work = connection.beginTransaction ()
        work.Database.execute (Securities.schemaScript, []) |> ignore
        work.commit ()

        let cleanup () =
            for suffix in [ ""; "-wal"; "-shm" ] do
                let candidate = path + suffix
                if File.Exists candidate then File.Delete candidate

        connection, cleanup

    [<Fact>]
    let ``the schema script can be applied twice`` () =
        let connection, cleanup = tempDatabase ()

        try
            let work = connection.beginTransaction ()
            work.Database.execute (Securities.schemaScript, []) |> ignore
            work.commit ()
        finally
            cleanup ()

    [<Fact>]
    let ``read returns nothing for an unknown ISIN`` () =
        let connection, cleanup = tempDatabase ()

        try
            let database = Connection.readDatabase connection
            Assert.Equal(None, Securities.read database (isin "US0378331005"))
        finally
            cleanup ()

    [<Fact>]
    let ``readMany returns an empty map for unknown ISINs`` () =
        let connection, cleanup = tempDatabase ()

        try
            let database = Connection.readDatabase connection
            let found = Securities.readMany database [ isin "US0378331005"; isin "SE0000115446" ]
            Assert.True(Map.isEmpty found)
        finally
            cleanup ()
