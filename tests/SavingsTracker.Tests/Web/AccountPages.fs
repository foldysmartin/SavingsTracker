namespace SavingsTracker.Tests

open System
open SavingsTracker.Shared

/// The addresses of account pages, written out here instead of read from the app, so that the tests
/// notice when an address changes.
module AccountPages =
    /// The address of the account with the given name, which may be one no account can have.
    let named (name: string) : string = "/accounts/" + Uri.EscapeDataString name

    /// The address of an account's page. The pages and forms below it add their own segment.
    let addressOf (accountId: AccountId) : string = named (AccountId.value accountId)
