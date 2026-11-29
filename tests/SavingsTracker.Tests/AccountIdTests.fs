namespace SavingsTracker.Tests

open global.Xunit
open SavingsTracker.Shared

/// Contract checks for AccountId parsing (ADR 0006).
module AccountIdTests =
    let private parseOk (text: string) =
        match AccountId.parse text with
        | Ok accountId -> AccountId.value accountId
        | Error reason -> failwithf "Expected %s to parse but got: %s" text reason

    [<Theory>]
    [<InlineData("AVANZA", "Avanza")>]
    [<InlineData("  avanza  ", "Avanza")>]
    [<InlineData("FOO   bar", "Foo Bar")>]
    [<InlineData("foo\tbar", "Foo Bar")>]
    [<InlineData("northwind trading", "Northwind Trading")>]
    let ``parse normalizes whitespace and capitalisation`` (text: string) (expected: string) =
        Assert.Equal(expected, parseOk text)

    [<Theory>]
    [<InlineData("")>]
    [<InlineData("   ")>]
    [<InlineData("\t\n")>]
    let ``parse rejects a blank account id`` (text: string) =
        match AccountId.parse text with
        | Ok accountId -> failwithf "Expected %A to be rejected but it became %s" text (AccountId.value accountId)
        | Error _ -> ()

    [<Fact>]
    let ``a blank account id reports the reason`` () =
        Assert.Equal("account id is blank", (match AccountId.parse "   " with Error reason -> reason | Ok _ -> "parsed"))
