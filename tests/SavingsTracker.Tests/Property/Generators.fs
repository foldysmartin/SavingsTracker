namespace SavingsTracker.Tests.Property

open System
open System.Globalization
open FsCheck
open FsCheck.FSharp
open SavingsTracker.Shared

/// Text as a parser may receive it: missing, blank, close to valid, or nothing like it.
type ParserInput = ParserInput of string

/// Positive exchange rates against the euro, one for each currency.
type EuroRates = EuroRates of CurrencyTable<decimal>

/// The text each value type is written as, which its parser reads back.
module Text =
    let ofDecimal (value: decimal) = value.ToString CultureInfo.InvariantCulture
    let ofMoney (money: Money) = ofDecimal (Money.value money)
    let ofPrice (price: Price) = ofDecimal (Price.value price)
    let ofQuantity (quantity: Quantity) = (Quantity.value quantity).ToString CultureInfo.InvariantCulture

/// Builds values from text that is known to be valid.
module Valid =
    let private require (parsed: Result<'a, string>) : 'a =
        parsed |> Result.defaultWith (fun reason -> failwith reason)

    let normalizedName = NormalizedName.parse >> require
    let user = User.parse >> require
    let accountName = AccountName.parse >> require
    let isin = Isin.parse >> require
    let quantity (count: int) = Quantity.parse (string count) |> require
    let money (currency: Currency) (amount: decimal) = Money.parse currency (Text.ofDecimal amount) |> require
    let price (value: decimal) = Price.parse (Text.ofDecimal value) |> require

/// The generated inputs of the properties. Register the type with Properties(Arbitrary = ...).
type Generators =
    /// Any whole number of 64 bits, small ones as often as large ones. Amounts are stored as 64-bit
    /// minor units, so this covers every amount an account can hold.
    static member private WholeNumbers: Arbitrary<int64> =
        let small = ArbMap.defaults |> ArbMap.arbitrary<int64>
        let any = ArbMap.defaults |> ArbMap.generate<DoNotSize<int64>> |> Gen.map (fun (DoNotSize number) -> number)
        Arb.fromGenShrink (Gen.oneof [ small.Generator; any ], small.Shrinker)

    static member private TextOf(characters: string, length: int) : Gen<string> =
        Gen.elements characters |> Gen.arrayOfLength length |> Gen.map String

    /// One to four words, in any mix of upper and lower case.
    static member private Names: Gen<string> =
        let word =
            Gen.choose (1, 12)
            |> Gen.bind (fun length -> Generators.TextOf("abcxyzABCXYZåäöÅÄÖßéñ0189-&", length))

        Gen.choose (1, 4)
        |> Gen.bind (fun words -> Gen.listOfLength words word)
        |> Gen.map (String.concat " ")

    static member NormalizedName() : Arbitrary<NormalizedName> =
        Generators.Names |> Gen.map Valid.normalizedName |> Arb.fromGen

    static member User() : Arbitrary<User> = Generators.Names |> Gen.map Valid.user |> Arb.fromGen

    static member AccountName() : Arbitrary<AccountName> =
        Generators.Names |> Gen.map Valid.accountName |> Arb.fromGen

    static member AccountId() : Arbitrary<AccountId> =
        Gen.map2
            (fun user account -> { User = Valid.user user; Account = Valid.accountName account })
            Generators.Names
            Generators.Names
        |> Arb.fromGen

    static member Isin() : Arbitrary<Isin> =
        let letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ"
        let digits = "0123456789"

        // The parser checks the shape of the check digit and not its value, so any digit is valid.
        Gen.map3
            (fun prefix body check -> Valid.isin (prefix + body + check))
            (Generators.TextOf(letters, 2))
            (Generators.TextOf(letters + digits, 9))
            (Generators.TextOf(digits, 1))
        |> Arb.fromGen

    static member Quantity() : Arbitrary<Quantity> =
        let counts =
            Arb.fromGenShrink (
                Gen.oneof [ Gen.elements [ 0; Int32.MaxValue ]; Gen.choose (0, 1000); Gen.choose (0, Int32.MaxValue) ],
                (ArbMap.defaults |> ArbMap.arbitrary<int>).Shrinker >> Seq.filter (fun count -> count >= 0)
            )

        counts |> Arb.convert Valid.quantity Quantity.value

    static member Price() : Arbitrary<Price> =
        let scale = 100_000_000m

        Generators.WholeNumbers
        |> Arb.convert (fun units -> Valid.price (decimal units / scale)) (fun price -> int64 (Price.value price * scale))

    static member Money() : Arbitrary<Money> =
        let ofMinor (currency, minor: int64) = Valid.money currency (decimal minor / 100m)
        let toMinor money = Money.currency money, int64 (Money.value money * 100m)
        let currencies = ArbMap.defaults |> ArbMap.arbitrary<Currency>

        let shrink (currency, minor) =
            Generators.WholeNumbers.Shrinker minor |> Seq.map (fun smaller -> currency, smaller)

        Arb.fromGenShrink (Gen.zip currencies.Generator Generators.WholeNumbers.Generator, shrink)
        |> Arb.convert ofMinor toMinor

    static member DateOnly() : Arbitrary<DateOnly> =
        Gen.choose (DateOnly.MinValue.DayNumber, DateOnly.MaxValue.DayNumber)
        |> Gen.map DateOnly.FromDayNumber
        |> Arb.fromGen

    static member EuroRates() : Arbitrary<EuroRates> =
        let rate = Gen.choose (1, 10_000_000) |> Gen.map (fun units -> decimal units / 10_000m)

        Gen.map3
            (fun usd sek gbp -> EuroRates { EUR = 1m; USD = usd; SEK = sek; GBP = gbp })
            rate
            rate
            rate
        |> Arb.fromGen

    static member ParserInput() : Arbitrary<ParserInput> =
        // The largest decimal has 29 digits, so the middle range lies on both sides of that limit.
        let lengths = Gen.frequency [ 4, Gen.choose (0, 15); 4, Gen.choose (16, 32); 1, Gen.choose (100, 10_000) ]
        let textOf characters = lengths |> Gen.bind (fun length -> Generators.TextOf(characters, length))
        let anyCharacter = Gen.choose (0, int Char.MaxValue) |> Gen.map char

        // A caller outside F# can pass null where the signature says string.
        let missing = Unchecked.defaultof<string>

        let shrink (ParserInput text) =
            (ArbMap.defaults |> ArbMap.arbitrary<string>).Shrinker text |> Seq.map ParserInput

        let texts =
            Gen.oneof
                [
                    Gen.elements [ missing; "" ]
                    Gen.elements [ " "; "\t\n"; "\000"; "null"; "NaN"; "SEK"; "sek"; "1e5"; "--1"; "1.2.3" ]
                    textOf "0123456789"
                    textOf "0123456789.,-+ "
                    textOf "ABCXYZ0189"
                    textOf "åäöÅßİı漢字٣५ \u00A0\u2212"
                    lengths |> Gen.bind (fun length -> Gen.arrayOfLength length anyCharacter |> Gen.map String)
                ]
            |> Gen.map ParserInput

        Arb.fromGenShrink (texts, shrink)
