namespace SavingsTracker.Tests.Property

open System
open global.Xunit
open FsCheck
open FsCheck.FSharp
open FsCheck.Xunit
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Rates

/// Properties of the public value types and of converting money.
[<Properties(Arbitrary = [| typeof<Generators> |])>]
module ValueTypeProperties =
    [<Property>]
    let ``formatting then parsing money returns the same money`` (money: Money) =
        Money.parse (Money.currency money) (Text.ofMoney money) = Ok money

    [<Property>]
    let ``formatting then parsing a quantity returns the same quantity`` (quantity: Quantity) =
        Quantity.parse (Text.ofQuantity quantity) = Ok quantity

    [<Property>]
    let ``formatting then parsing a price returns the same price`` (price: Price) =
        Price.parse (Text.ofPrice price) = Ok price

    [<Property>]
    let ``formatting then parsing an ISIN returns the same ISIN`` (isin: Isin) =
        Isin.parse (Isin.value isin) = Ok isin

    [<Property>]
    let ``formatting then parsing a currency returns the same currency`` (currency: Currency) =
        Currency.parse (Currency.code currency) = Ok currency

    [<Property>]
    let ``formatting then parsing a normalized name returns the same name`` (name: NormalizedName) =
        NormalizedName.parse (NormalizedName.value name) = Ok name

    // An exception fails a property, so these only have to call the parser.

    [<Property>]
    let ``parsing any text as money never throws`` (currency: Currency) (ParserInput text) =
        Money.parse currency text |> ignore

    [<Property>]
    let ``parsing any text as a quantity never throws`` (ParserInput text) = Quantity.parse text |> ignore

    [<Property>]
    let ``parsing any text as a price never throws`` (ParserInput text) = Price.parse text |> ignore

    [<Property>]
    let ``parsing any text as an ISIN never throws`` (ParserInput text) = Isin.parse text |> ignore

    [<Property>]
    let ``parsing any text as a currency never throws`` (ParserInput text) = Currency.parse text |> ignore

    [<Property>]
    let ``parsing any text as a normalized name never throws`` (ParserInput text) = NormalizedName.parse text |> ignore

    // Examples the properties above found.

    [<Theory>]
    [<InlineData(null)>]
    [<InlineData("4021755542067963727492039869")>]
    let ``text that once threw is refused as money`` (text: string) =
        Assert.True(Money.parse SEK text |> Result.isError)

    [<Fact>]
    let ``a decimal comma is read as a decimal point`` () =
        Assert.Equal(Ok 1234.5m, Money.parse SEK "1234,5" |> Result.map Money.value)
        Assert.Equal(Ok 1234.5m, Price.parse "1234,5" |> Result.map Price.value)

    // Amounts are stored as 64-bit minor units, so these are the largest that fit and the first that do not.

    [<Theory>]
    [<InlineData("92233720368547758.07")>]
    [<InlineData("-92233720368547758.07")>]
    let ``the largest storable amount is accepted as money`` (text: string) =
        Assert.True(Money.parse SEK text |> Result.isOk)

    [<Theory>]
    [<InlineData("92233720368547758.08")>]
    [<InlineData("-92233720368547758.08")>]
    let ``an amount too large to store is refused as money`` (text: string) =
        Assert.True(Money.parse SEK text |> Result.isError)

    [<Theory>]
    [<InlineData(null)>]
    [<InlineData("863118061278173395631")>]
    let ``text that once threw is refused as a price`` (text: string) =
        Assert.True(Price.parse text |> Result.isError)

    // The largest decimal that can still hold eight decimal places, and the next one up.

    [<Fact>]
    let ``the largest price is accepted and the next one up is refused`` () =
        Assert.True(Price.parse "792281625142643375935.43950335" |> Result.isOk)

        Assert.Equal(
            Error "number is too large: 792281625142643375935.43950336",
            Price.parse "792281625142643375935.43950336" |> Result.map Price.value
        )

    [<Theory>]
    [<InlineData("-1", "quantity must not be negative but was -1")>]
    [<InlineData("1.5", "quantity is not a whole number: 1.5")>]
    let ``a quantity that is negative or not whole is refused with the reason`` (text: string, reason: string) =
        Assert.Equal(Error reason, Quantity.parse text)

    [<Theory>]
    [<InlineData("", "ISIN is blank")>]
    [<InlineData("            ", "ISIN is blank")>]
    [<InlineData("US037833100", "ISIN must be 12 characters but was 11: US037833100")>]
    [<InlineData("us0378331005", "ISIN must be two letters, nine alphanumeric characters and a digit: us0378331005")>]
    [<InlineData("U10378331005", "ISIN must be two letters, nine alphanumeric characters and a digit: U10378331005")>]
    [<InlineData("US03783-1005", "ISIN must be two letters, nine alphanumeric characters and a digit: US03783-1005")>]
    [<InlineData("US037833100X", "ISIN must be two letters, nine alphanumeric characters and a digit: US037833100X")>]
    let ``text that is not an ISIN is refused with the reason`` (text: string) (reason: string) =
        Assert.Equal(Error reason, Isin.parse text |> Result.map Isin.value)

    [<Property>]
    let ``adding then subtracting an amount returns the original money`` (original: Money) (other: Money) =
        let change = Valid.money (Money.currency original) (Money.value other)

        Money.add original change |> Result.bind (fun sum -> Money.subtract sum change) = Ok original

    [<Property>]
    let ``money in different currencies cannot be added or subtracted`` (left: Money) (right: Money) =
        let mismatch = Error(CurrencyMismatch(Money.currency left, Money.currency right))

        Money.currency left <> Money.currency right
        ==> lazy (Money.add left right = mismatch && Money.subtract left right = mismatch)

    // Amounts of money, so that the division never overflows a decimal.

    [<Property>]
    let ``a percentage of a whole that is not zero is the part divided by the whole`` (part: Money) (whole: Money) =
        let part, whole = Money.value part, Money.value whole

        whole <> 0m ==> lazy (Percentage.fraction (Percentage.ofRatio part whole) = part / whole)

    [<Property>]
    let ``a percentage of zero is zero`` (part: Money) =
        Percentage.fraction (Percentage.ofRatio (Money.value part) 0m) = 0m

    [<Fact>]
    let ``a percentage is signed and not rounded`` () =
        Assert.Equal(0.3333333333333333333333333333m, Percentage.fraction (Percentage.ofRatio 1m 3m))
        Assert.Equal(-0.625m, Percentage.fraction (Percentage.ofRatio -62.5m 100m))

    // One property per number type, because the type decides what zero is. Amounts of money give percentages
    // without overflow.

    /// A number is accepted unchanged from zero up, and a lower one comes back in the error.
    let private isAcceptedFromZero (zero: 'T) (actual: 'T) : bool =
        NonNegative.tryCreate actual |> Result.map NonNegative.value = if actual >= zero then Ok actual else Error(Negative actual)

    [<Property>]
    let ``a whole number is non-negative from zero up`` (actual: int) = isAcceptedFromZero 0 actual

    [<Property>]
    let ``a decimal is non-negative from zero up`` (actual: decimal) = isAcceptedFromZero 0m actual

    [<Property>]
    let ``a floating-point number is non-negative from zero up`` (NormalFloat actual) = isAcceptedFromZero 0.0 actual

    [<Property>]
    let ``a percentage is non-negative from zero up`` (part: Money) =
        isAcceptedFromZero (Percentage.ofRatio 0m 1m) (Percentage.ofRatio (Money.value part) 100m)

    [<Fact>]
    let ``zero is non-negative`` () =
        let zero = Percentage.ofRatio 0m 1m

        Assert.Equal(Ok 0, NonNegative.tryCreate 0 |> Result.map NonNegative.value)
        Assert.Equal(Ok 0m, NonNegative.tryCreate 0m |> Result.map NonNegative.value)
        Assert.Equal(Ok 0.0, NonNegative.tryCreate 0.0 |> Result.map NonNegative.value)
        Assert.Equal(Ok zero, NonNegative.tryCreate zero |> Result.map NonNegative.value)

    [<Fact>]
    let ``a value that is not a number is refused as non-negative`` () =
        match NonNegative.tryCreate nan with
        | Error(Negative actual) -> Assert.True(Double.IsNaN actual)
        | Ok accepted -> failwithf "Accepted as non-negative: %A" accepted

    let private storeRates (connection: Connection) (rates: CurrencyTable<decimal>) =
        let work = connection.beginTransaction ()

        for currency in [ EUR; USD; SEK; GBP ] do
            work.Database.execute (
                "insert into er_snapshot (on_date, quote, rate) values ('2026-11-27', @quote, @rate)",
                [
                    "@quote", (Currency.code currency :> obj)
                    "@rate", (Text.ofDecimal (CurrencyTable.get currency rates) :> obj)
                ]
            )
            |> ignore

        work.commit ()

    // Each case has a database of its own: conversions read the latest stored snapshot, so in the
    // shared one these rates would change the values other tests see.
    [<Property(MaxTest = 50)>]
    let ``converting money into its own currency changes nothing`` (EuroRates rates) (money: Money) =
        use database = new TemporaryDatabase([ Rates.schemaScript ])
        storeRates database.Connection rates

        let stored =
            Rates.exchangeRates (Connection.readDatabase database.Connection) (Money.currency money)

        // The date shows that the generated rates were read, not the default rates.
        stored.OnDate = DateOnly(2026, 11, 27) && stored.Convert money = money
