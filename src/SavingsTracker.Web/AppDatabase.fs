namespace SavingsTracker.Web

open System.IO
open Microsoft.Extensions.Configuration
open Microsoft.Extensions.Hosting
open Microsoft.Extensions.Logging
open SavingsTracker.Persistence
open SavingsTracker.Messaging

/// The single app-wide database handle and bus. SQLite serialises writes and the app is
/// single-user, so one handle serves every request.
type AppDatabase(connection: Connection, bus: MessageBus) =
    /// The handle units of work begin from.
    member _.Connection = connection
    /// The bus the modules send their messages through, inside the unit of work that saves the change.
    member _.Bus = bus

/// Where the SQLite file and the files kept beside it live.
module DatabaseFile =
    /// The path from Storage:DatabasePath, defaulting to data/savingstracker.db. A relative path is
    /// taken from the content root.
    let path (configuration: IConfiguration) (environment: IHostEnvironment) : string =
        let configured =
            configuration["Storage:DatabasePath"] |> Option.ofObj |> Option.defaultValue "data/savingstracker.db"

        Path.Combine(environment.ContentRootPath, configured)

    /// The folder that holds the database.
    let folder (configuration: IConfiguration) (environment: IHostEnvironment) : string =
        path configuration environment
        |> Path.GetDirectoryName
        |> Option.ofObj
        |> Option.defaultValue environment.ContentRootPath

/// How a guarded unit of work ended.
type Saved<'value, 'error> =
    /// The work succeeded and was committed.
    | Committed of 'value
    /// The work reported an error and was rolled back.
    | Refused of 'error
    /// The work threw, or its commit failed. The failure is logged and the work rolled back.
    | Threw

/// Runs the writes of one form in one unit of work, so every handler treats a thrown exception the
/// same way: it is logged, the unit is rolled back, and a rollback that itself fails cannot escape.
module UnitOfWorkGuard =
    /// Rolls the unit back. A rollback that fails is logged rather than raised, so the failure the
    /// caller is handling is not replaced.
    let rollBackQuietly (logger: ILogger) (work: UnitOfWork) : unit =
        try
            work.rollback ()
        with error ->
            logger.LogWarning(error, "A unit of work could not be rolled back.")

    /// Begins a unit of work, runs the body on it, and commits when the body returns Ok or rolls
    /// back when it returns Error. A body or commit that throws is logged under the description.
    let run
        (logger: ILogger)
        (description: string)
        (connection: Connection)
        (body: UnitOfWork -> Result<'value, 'error>)
        : Saved<'value, 'error> =
        let mutable started: UnitOfWork option = None

        try
            let work = connection.beginTransaction ()
            started <- Some work

            match body work with
            | Ok value ->
                work.commit ()
                Committed value
            | Error error ->
                rollBackQuietly logger work
                Refused error
        with error ->
            logger.LogError(error, "{Description} failed.", description)
            started |> Option.iter (rollBackQuietly logger)
            Threw

/// The classes a form's failure falls into, each with the status the response carries.
type FailureClass =
    /// The posted input cannot be used: 400.
    | InvalidInput
    /// The account or security the request names does not exist: 404.
    | UnknownTarget
    /// The input is valid but conflicts with what is stored: 409.
    | Conflict
    /// A save failed, its message could not be stored, or something threw: 500.
    | Failed

module FailureClass =
    /// The response status of a failure class.
    let status (failure: FailureClass) : int =
        match failure with
        | InvalidInput -> 400
        | UnknownTarget -> 404
        | Conflict -> 409
        | Failed -> 500

    /// The class that decides the response when several failures are reported together: a failed
    /// operation outranks a conflict, which outranks invalid input.
    let worst (failures: FailureClass list) : FailureClass =
        let rank failure =
            match failure with
            | InvalidInput -> 0
            | UnknownTarget -> 1
            | Conflict -> 2
            | Failed -> 3

        failures |> List.sortByDescending rank |> List.tryHead |> Option.defaultValue Failed
