namespace SavingsTracker.Tests

open System
open global.Xunit
open TickSpec
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Securities
open SavingsTracker.TargetAllocation
open SavingsTracker.Web
open SavingsTracker.Tests.BucketLists

/// Steps for the target allocation. Targets are written in percent.
type TargetAllocationSteps(scenario: ScenarioDatabase) =
    let mutable lastSave: Result<unit, TargetAllocationError> = Ok()

    let percent (text: string) : Percentage = Percentage.ofRatio (number text) 100m

    let targetOf (targets: string) : CategoryTable<NonNegative<Percentage>> =
        let fractionOf = bucketsOf (percent >> Percentage.fraction) targets

        CategoryTable.init (fun category ->
            Percentage.ofRatio (fractionOf (string category)) 1m
            |> NonNegative.tryCreate
            |> Result.defaultWith (failwithf "Not a target: %A"))

    /// The scenario's own database: the target in the shared one belongs to every test.
    let connection () : Connection =
        scenario.RequireOwn()
        scenario.Tracker.Connection

    let readTarget () : CategoryTable<NonNegative<Percentage>> =
        TargetAllocation.read (Connection.readDatabase (connection ()))

    let writeTo (finish: UnitOfWork -> unit) (write: Database -> 'result) : 'result =
        let work = (connection ()).beginTransaction ()
        let result = write work.Database
        finish work
        result

    let committed (write: Database -> 'result) : 'result = writeTo _.commit() write

    [<Given("the target allocation is saved as (.+\\d)")>]
    [<When("the target allocation is saved as (.+\\d)")>]
    member _.WhenTheTargetIsSaved(targets: string) =
        Assert.Equal(Ok(), committed (fun database -> TargetAllocation.save database (targetOf targets)))

    /// Commits even though the save is refused, so that anything it wrote would be stored.
    [<When("someone tries to save the target allocation (.+)")>]
    member _.WhenASaveIsTried(targets: string) =
        lastSave <- committed (fun database -> TargetAllocation.save database (targetOf targets))

    [<When("the target allocation is saved as (.+) and the save is rolled back")>]
    member _.WhenASaveIsRolledBack(targets: string) =
        let saved =
            writeTo _.rollback() (fun database -> TargetAllocation.save database (targetOf targets))

        Assert.Equal(Ok(), saved)

    [<When("the schema scripts run again")>]
    member _.WhenTheSchemaScriptsRunAgain() = DatabaseSetup.applySchemas (connection ())

    [<When("the stored target for (\\w+) is removed")>]
    member _.WhenAStoredTargetIsRemoved(category: string) =
        committed (fun database ->
            database.execute ("delete from ta_target where category = @category", [ "@category", category :> obj ]))
        |> ignore

    [<When("the stored target for (\\w+) is set to \"([^\"]+)\"")>]
    member _.WhenAStoredTargetIsDamaged(category: string, share: string) =
        committed (fun database ->
            database.execute (
                "update ta_target set share = @share where category = @category",
                [ "@category", category :> obj; "@share", share :> obj ]
            ))
        |> ignore

    [<Then("the target allocation is ((?:\\w+ [\\d.]+(?:, )?)+)")>]
    member _.ThenTheTargetIs(targets: string) = Assert.Equal(targetOf targets, readTarget ())

    [<Then("the target allocation is refused because it adds up to ([\\d.]+) %")>]
    member _.ThenTheTargetIsRefused(sum: string) =
        Assert.Equal(Error(SumNotWhole(percent sum)), lastSave)

    [<Then("reading the target allocation fails because of (\\w+)")>]
    member _.ThenReadingFails(category: string) =
        let failure = Assert.ThrowsAny<Exception>(fun () -> readTarget () |> ignore)
        Assert.Contains(category, failure.Message)
