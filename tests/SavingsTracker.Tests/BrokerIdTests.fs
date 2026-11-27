namespace SavingsTracker.Tests

open global.Xunit
open SavingsTracker.Shared

/// Contract checks for BrokerId parsing (ADR 0006).
module BrokerIdTests =
    let private parseOk (text: string) =
        match BrokerId.parse text with
        | Ok brokerId -> BrokerId.value brokerId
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
    let ``parse rejects a blank broker id`` (text: string) =
        match BrokerId.parse text with
        | Ok brokerId -> failwithf "Expected %A to be rejected but it became %s" text (BrokerId.value brokerId)
        | Error _ -> ()
