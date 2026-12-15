namespace SavingsTracker.Tests

open global.Xunit
open SavingsTracker.Securities

/// Contract checks for the per-category table.
module CategoryTableTests =
    let private categories = [ Cash; Bonds; Stocks; Gold; Cta ]

    [<Fact>]
    let ``init then get returns the created value for every category`` () =
        let table = CategoryTable.init (fun category -> sprintf "%A" category)

        for category in categories do
            Assert.Equal(sprintf "%A" category, CategoryTable.get category table)

    [<Fact>]
    let ``init calls the function exactly once per category`` () =
        let calls = System.Collections.Generic.List<Category>()

        CategoryTable.init (fun category ->
            calls.Add category
            category)
        |> ignore

        Assert.Equal(5, calls.Count)
        Assert.Equal<Category list>(categories |> List.sort, calls |> List.ofSeq |> List.sort)
