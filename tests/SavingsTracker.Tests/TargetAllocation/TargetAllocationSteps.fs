namespace SavingsTracker.Tests

open System
open global.Xunit
open TickSpec
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Overview
open SavingsTracker.Securities
open SavingsTracker.TargetAllocation
open SavingsTracker.Web
open SavingsTracker.Tests.BucketLists

/// Steps for the target allocation. Targets are written in percent.
type TargetAllocationSteps(scenario: ScenarioDatabase) =
    let mutable lastSave: Result<unit, TargetAllocationError> = Ok()

    let mutable comparison: Result<AllocationDistance, DistanceError> option = None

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

    /// The distance of every bucket in the last comparison.
    let distances () : Map<string, Distance> =
        match comparison with
        | Some(Ok distances) ->
            [ Cash; Bonds; Stocks; Gold; Cta ]
            |> List.map (fun category -> string category, CategoryTable.get category distances.Categories)
            |> List.append [ "Uncategorised", distances.Uncategorised ]
            |> Map.ofList
        | other -> failwithf "There are no distances: %A" other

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

    /// Needs no database: the distance is calculated from what it is given.
    [<When("an allocation with (.+) is compared with the target (.+)")>]
    member _.WhenAnAllocationIsCompared(values: string, targets: string) =
        comparison <- Some(TargetAllocation.distance (targetOf targets) (allocationIn "SEK" values))

    /// Shares and drift are in percent. The table lists every bucket.
    [<Then("the distances are")>]
    member _.ThenTheDistancesAre(table: Table) =
        let expected =
            table.Rows
            |> Array.map (fun row ->
                match row with
                | [| bucket; share; value; drift |] ->
                    bucket,
                    {
                        Share = percent share
                        Value = money "SEK" value
                        Drift = if drift = "none" then None else Some(percent drift)
                    }
                | _ -> failwithf "Not a bucket, a share, a value and a drift: %A" row)
            |> Map.ofArray

        Assert.Equal<Map<string, Distance>>(expected, distances ())

    [<Then("the distances in SEK are Stocks (-?[\\d.]+), Bonds (-?[\\d.]+)")>]
    member _.ThenTheDistancesInSekAre(stocks: string, bonds: string) =
        Assert.Equal(money "SEK" stocks, distances().["Stocks"].Value)
        Assert.Equal(money "SEK" bonds, distances().["Bonds"].Value)

    [<Then("the share of (\\w+) is off by exactly ([\\d.]+), a drift of ([\\d.]+)")>]
    member _.ThenTheShareAndDriftAre(bucket: string, share: string, drift: string) =
        let distance = distances().[bucket]
        Assert.Equal(number share, Percentage.fraction distance.Share)
        Assert.Equal(Some(number drift), distance.Drift |> Option.map Percentage.fraction)

    [<Then("there is no distance because the total (-[\\d.]+) is negative")>]
    member _.ThenThereIsNoDistance(total: string) =
        Assert.Equal(Some(Error(NegativeTotal(money "SEK" total))), comparison)

    [<Then("comparing an allocation in USD with (.+) fails")>]
    member _.ThenAnotherCurrencyFails(values: string) =
        let compare () =
            TargetAllocation.distance (targetOf "Cash 100") (allocationIn "USD" values)

        let failure = Assert.Throws<InvalidOperationException>(fun () -> compare () |> ignore)
        Assert.Contains("not in SEK", failure.Message)
