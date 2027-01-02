namespace SavingsTracker.Tests

open System.Globalization
open global.Xunit
open TickSpec
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Overview
open SavingsTracker.Securities
open SavingsTracker.EmergencyCash

/// Steps for emergency cash. They build the allocations themselves, so a scenario needs no accounts, prices
/// or rates, and shares the database under users of its own.
type EmergencyCashSteps() =
    let database = new DatabaseFixture()
    let names = AccountNames()
    let mutable lastSave: Result<unit, EmergencyCashError> = Ok()
    let mutable adjusted: Allocation option = None

    let money (currency: string) (amount: string) : Money =
        Currency.parse currency
        |> Result.bind (fun parsed -> Money.parse parsed amount)
        |> Result.defaultWith failwith

    let number (text: string) : decimal =
        System.Decimal.Parse(text, CultureInfo.InvariantCulture)

    /// A share as a decimal or as a fraction, which is exact for thirds.
    let share (text: string) : decimal =
        match text.Split '/' with
        | [| dividend; divisor |] -> number dividend / number divisor
        | _ -> number text

    /// What a list such as "Stocks 1000, Cash 3000" holds for each bucket. A bucket it leaves out is zero.
    let bucketsOf (parse: string -> decimal) (text: string) : string -> decimal =
        let listed =
            text.Split ", "
            |> Array.map (fun entry ->
                match entry.Split ' ' with
                | [| bucket; amount |] -> bucket, parse amount
                | _ -> failwithf "Not a bucket and an amount: %s" entry)
            |> Map.ofArray

        fun bucket -> listed |> Map.tryFind bucket |> Option.defaultValue 0m

    let bucketNames = [ "Cash"; "Bonds"; "Stocks"; "Gold"; "Cta"; "Uncategorised" ]

    /// The full allocation of a user who holds the listed values.
    let allocationIn (currency: string) (values: string) : Allocation =
        let valueOf = bucketsOf number values
        let total = bucketNames |> List.sumBy valueOf

        let holding (bucket: string) : Holding =
            let value = valueOf bucket

            {
                Value = money currency (value.ToString CultureInfo.InvariantCulture)
                Share = Percentage.ofRatio value total
            }

        {
            Categories = CategoryTable.init (fun category -> holding (string category))
            Uncategorised = holding "Uncategorised"
            Total = money currency (total.ToString CultureInfo.InvariantCulture)
        }

    let adjustedAllocation () : Allocation =
        adjusted
        |> Option.defaultWith (fun () -> failwith "The scenario has not left emergency cash out of an allocation.")

    /// Checks one figure of every bucket, so a bucket the scenario does not list has to be zero.
    let assertBuckets (expected: string -> decimal) (figure: Holding -> decimal) : unit =
        let allocation = adjustedAllocation ()

        let actual =
            [ Cash; Bonds; Stocks; Gold; Cta ]
            |> List.map (fun category -> string category, figure (CategoryTable.get category allocation.Categories))

        Assert.Equal<(string * decimal) list>(
            bucketNames |> List.map (fun bucket -> bucket, expected bucket),
            actual @ [ "Uncategorised", figure allocation.Uncategorised ]
        )

    /// Saves and commits even when the save is refused, so that anything it wrote would be stored.
    let save (user: string) (amount: Money) : unit =
        let work = database.BeginWork()
        lastSave <- EmergencyCash.save work.Database (names.UserOf user) amount
        database.Commit()

    [<Given("\"([^\"]+)\" has saved ([\\d.]+) SEK as emergency cash")>]
    [<When("\"([^\"]+)\" saves ([\\d.]+) SEK as emergency cash")>]
    member _.WhenEmergencyCashIsSaved(user: string, amount: string) =
        save user (money "SEK" amount)
        Assert.Equal(Ok(), lastSave)

    [<Given("\"([^\"]+)\" has saved nothing as emergency cash")>]
    member _.GivenNothingIsSaved(user: string) =
        Assert.Equal(money "SEK" "0", EmergencyCash.read database.ReadDatabase (names.UserOf user))

    [<When("\"([^\"]+)\" tries to save (-?[\\d.]+) (SEK|USD) as emergency cash")>]
    member _.WhenASaveIsTried(user: string, amount: string, currency: string) = save user (money currency amount)

    [<When("\"([^\"]+)\" saves ([\\d.]+) SEK as emergency cash and the save is rolled back")>]
    member _.WhenASaveIsRolledBack(user: string, amount: string) =
        let work = database.BeginWork()
        let saved = EmergencyCash.save work.Database (names.UserOf user) (money "SEK" amount)
        database.Rollback()
        Assert.Equal(Ok(), saved)

    [<When("the emergency cash of \"([^\"]+)\" is left out of an allocation with (.+)")>]
    member _.WhenEmergencyCashIsLeftOut(user: string, values: string) =
        adjusted <- Some(EmergencyCash.adjust database.ReadDatabase (names.UserOf user) (allocationIn "SEK" values))

    [<Then("leaving the emergency cash of \"([^\"]+)\" out of an allocation in USD fails")>]
    member _.ThenAnotherCurrencyFails(user: string) =
        let adjust () =
            EmergencyCash.adjust database.ReadDatabase (names.UserOf user) (allocationIn "USD" "Cash 3000")

        let failure = Assert.Throws<System.InvalidOperationException>(fun () -> adjust () |> ignore)
        Assert.Contains("not in SEK", failure.Message)

    [<Then("the emergency cash of \"([^\"]+)\" is ([\\d.]+) SEK")>]
    member _.ThenTheEmergencyCashIs(user: string, amount: string) =
        Assert.Equal(money "SEK" amount, EmergencyCash.read database.ReadDatabase (names.UserOf user))

    [<Then("the emergency cash is refused because (-[\\d.]+) SEK is negative")>]
    member _.ThenTheAmountIsNegative(amount: string) =
        Assert.Equal(Error(NegativeAmount(money "SEK" amount)), lastSave)

    [<Then("the emergency cash is refused because USD is not supported")>]
    member _.ThenTheCurrencyIsNotSupported() =
        Assert.Equal(Error(EmergencyCashError.UnsupportedCurrency USD), lastSave)

    [<Then("the allocation without emergency cash has the values (.+) and the total (-?[\\d.]+)")>]
    member _.ThenTheValuesAre(values: string, total: string) =
        assertBuckets (bucketsOf number values) (fun holding -> Money.value holding.Value)
        Assert.Equal(money "SEK" total, adjustedAllocation().Total)

    [<Then("the allocation without emergency cash has the shares (.+)")>]
    member _.ThenTheSharesAre(shares: string) =
        assertBuckets (bucketsOf share shares) (fun holding -> Percentage.fraction holding.Share)
