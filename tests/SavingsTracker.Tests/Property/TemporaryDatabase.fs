namespace SavingsTracker.Tests.Property

open System
open System.IO
open SavingsTracker.Persistence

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

    member _.Connection = connection

    interface IDisposable with
        member _.Dispose() =
            for suffix in [ ""; "-wal"; "-shm" ] do
                File.Delete(path + suffix)
