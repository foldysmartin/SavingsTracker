namespace SavingsTracker.Tests

open global.Xunit
open SavingsTracker.Shared

/// Contract checks for parsing the user and the name an account is identified by (ADR 0006).
module NormalizedNameTests =
    [<Theory>]
    [<InlineData("  anna ", "Anna")>]
    [<InlineData("AVANZA", "Avanza")>]
    [<InlineData("ANNA\t svensson", "Anna Svensson")>]
    [<InlineData("anna   maria\r\nsvensson", "Anna Maria Svensson")>]
    [<InlineData("Anna-Karin", "Anna-karin")>]
    [<InlineData("McDonald", "Mcdonald")>]
    [<InlineData("åke", "Åke")>]
    [<InlineData("x", "X")>]
    let ``every name is trimmed, has single spaces and capitalises each word`` (text: string) (expected: string) =
        Assert.Equal(Ok expected, NormalizedName.parse text |> Result.map NormalizedName.value)

    [<Theory>]
    [<InlineData("")>]
    [<InlineData("   ")>]
    [<InlineData("\t\n")>]
    [<InlineData(null)>]
    let ``blank text is refused`` (text: string) =
        Assert.Equal(Error "name is blank", NormalizedName.parse text)
