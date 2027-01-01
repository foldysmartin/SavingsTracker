namespace SavingsTracker.Tests

open System
open SavingsTracker.Shared

/// The addresses of the pages of users and accounts, written out here instead of read from the app, so that the tests
/// notice when an address changes.
module AccountPages =
    /// The address of a user's page, for the name in any spelling.
    let addressForUser (user: string) : string = "/accounts/" + Uri.EscapeDataString user

    /// The address for a user and an account name in any spelling, also ones no account can have. The pages
    /// and forms below an account's page add their own segment.
    let addressFor (user: string, account: string) : string =
        addressForUser user + "/" + Uri.EscapeDataString account

    /// The address of an account's page.
    let addressOf (accountId: AccountId) : string =
        addressFor (NormalizedName.value accountId.User, NormalizedName.value accountId.Account)
