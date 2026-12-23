namespace SavingsTracker.Tests.Property

open System
open FsCheck
open FsCheck.FSharp
open SavingsTracker.Shared
open SavingsTracker.Savings
open SavingsTracker.Securities

/// Transactions one SEK account accepts in this order: no two share a date, kind and ISIN, and no
/// sell takes more than is held.
type ValidHistory = ValidHistory of Transaction list

/// Transactions with distinct dates, kinds and ISINs, whose sells may take more than is held.
type AttemptedHistory = AttemptedHistory of Transaction list

/// A price in SEK and a category for every traded security.
type Listings = Listings of (Isin * Price * Category option) list

module History =
    /// The securities the generated transactions trade. No other test uses them.
    let tradedIsins = [ "SE0PROPERTY1"; "SE0PROPERTY2"; "SE0PROPERTY3" ] |> List.map Valid.isin

    /// The first day a generated transaction can have.
    let firstDay = DateOnly(2025, 1, 1)

    let private naturalKey (transaction: Transaction) =
        match transaction with
        | Buy(isin, date, _, _, _, _) -> date, "Buy", Some isin
        | Sell(isin, date, _, _, _, _) -> date, "Sell", Some isin
        | Dividend(isin, date, _, _, _, _) -> date, "Dividend", Some isin
        | Deposit(date, _) -> date, "Deposit", None
        | LendingInterest(date, _) -> date, "LendingInterest", None
        | InterestPayment(date, _) -> date, "InterestPayment", None
        | CapitalGainsTax(date, _) -> date, "CapitalGainsTax", None

    /// Keeps the first transaction of each date, kind and ISIN, because the database rejects the rest.
    let withoutDuplicates (transactions: Transaction list) = transactions |> List.distinctBy naturalKey

    /// The shares held of a security after the transactions.
    let held (isin: Isin) (transactions: Transaction list) : int =
        transactions
        |> List.sumBy (function
            | Buy(bought, _, _, _, _, quantity) when bought = isin -> Quantity.value quantity
            | Sell(sold, _, _, _, _, quantity) when sold = isin -> -(Quantity.value quantity)
            | _ -> 0)

    /// Leaves out each sell that takes more than the transactions kept before it hold.
    let withoutOverselling (transactions: Transaction list) : Transaction list =
        let keep kept transaction =
            match transaction with
            | Sell(isin, _, _, _, _, quantity) when Quantity.value quantity > held isin kept -> kept
            | _ -> transaction :: kept

        transactions |> List.fold keep [] |> List.rev

/// The generated histories. Register the type with Properties(Arbitrary = ...).
type HistoryGenerators =
    static member private Transactions: Gen<Transaction list> =
        let isin = Gen.elements History.tradedIsins
        let date = Gen.choose (0, 9) |> Gen.map History.firstDay.AddDays
        let quantity = Gen.choose (1, 100) |> Gen.map Valid.quantity
        let price = Gen.choose (1, 1_000_000) |> Gen.map (fun units -> Valid.price (decimal units / 1000m))
        let sek = Gen.choose (0, 100_000_000) |> Gen.map (fun minor -> Valid.money SEK (decimal minor / 100m))

        let trade kind =
            Gen.zip3 isin date price
            |> Gen.bind (fun (isin, date, price) ->
                Gen.map3 (fun amount fee quantity -> kind (isin, date, price, amount, fee, quantity)) sek (Gen.optionOf sek) quantity)

        let dividend =
            Gen.zip3 isin date quantity
            |> Gen.bind (fun (isin, date, quantity) ->
                Gen.map3 (fun amount tax adrFee -> Dividend(isin, date, quantity, amount, tax, adrFee)) sek sek sek)

        let cashOnly kind = Gen.map2 (fun date amount -> kind (date, amount)) date sek

        Gen.frequency
            [
                4, trade Buy
                4, trade Sell
                2, dividend
                1, cashOnly Deposit
                1, cashOnly LendingInterest
                1, cashOnly InterestPayment
                1, cashOnly CapitalGainsTax
            ]
        |> Gen.listOf
        |> Gen.scaleSize (min 25)

    /// Shrinks by leaving out one transaction at a time.
    static member private Shorter(transactions: Transaction list) : seq<Transaction list> =
        seq { for index in 0 .. transactions.Length - 1 -> List.removeAt index transactions }

    static member ValidHistory() : Arbitrary<ValidHistory> =
        let valid = History.withoutDuplicates >> History.withoutOverselling >> ValidHistory

        Arb.fromGenShrink (
            HistoryGenerators.Transactions |> Gen.map valid,
            fun (ValidHistory transactions) -> HistoryGenerators.Shorter transactions |> Seq.map valid
        )

    static member AttemptedHistory() : Arbitrary<AttemptedHistory> =
        Arb.fromGenShrink (
            HistoryGenerators.Transactions |> Gen.map (History.withoutDuplicates >> AttemptedHistory),
            fun (AttemptedHistory transactions) -> HistoryGenerators.Shorter transactions |> Seq.map AttemptedHistory
        )

    static member Listings() : Arbitrary<Listings> =
        let price = Gen.choose (1, 1_000_000_000) |> Gen.map (fun units -> Valid.price (decimal units / 1_000_000m))
        let category = ArbMap.defaults |> ArbMap.generate<Category option>

        Gen.zip price category
        |> Gen.listOfLength History.tradedIsins.Length
        |> Gen.map (List.map2 (fun isin (price, category) -> isin, price, category) History.tradedIsins >> Listings)
        |> Arb.fromGen
