namespace SavingsTracker.Tests

open global.Xunit
open SavingsTracker.Shared

/// Contract checks for parsing the names an account is identified by (ADR 0006).
module NameTypeTests =
    /// The text each of the three types holds after parsing. They share one rule.
    let private parsers: (string -> Result<string, string>) list =
        [
            NormalizedName.parse >> Result.map NormalizedName.value
            User.parse >> Result.map User.value
            AccountName.parse >> Result.map AccountName.value
        ]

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
        for parse in parsers do
            Assert.Equal(Ok expected, parse text)

    [<Theory>]
    [<InlineData("")>]
    [<InlineData("   ")>]
    [<InlineData("\t\n")>]
    [<InlineData(null)>]
    let ``blank text is refused with the name of what is blank`` (text: string) =
        let refusals = parsers |> List.map (fun parse -> parse text)
        Assert.Equal<Result<string, string> list>([ Error "name is blank"; Error "user is blank"; Error "account name is blank" ], refusals)
