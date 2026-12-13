namespace SavingsTracker.Tests

open global.Xunit
open SavingsTracker.Shared

/// Contract checks for the per-currency table.
module CurrencyTableTests =
    let private currencies = [ SEK; USD; EUR; GBP ]

    [<Fact>]
    let ``init then get returns the created value for every currency`` () =
        let table = CurrencyTable.init Currency.code

        for currency in currencies do
            Assert.Equal(Currency.code currency, CurrencyTable.get currency table)

    [<Fact>]
    let ``init calls the function exactly once per currency`` () =
        let calls = System.Collections.Generic.List<Currency>()

        CurrencyTable.init (fun currency ->
            calls.Add currency
            currency)
        |> ignore

        Assert.Equal(4, calls.Count)
        Assert.Equal<Currency list>(currencies |> List.sort, calls |> List.ofSeq |> List.sort)
