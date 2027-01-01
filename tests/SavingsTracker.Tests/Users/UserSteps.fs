namespace SavingsTracker.Tests

open global.Xunit
open TickSpec
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings
open SavingsTracker.Accounts
open SavingsTracker.Users

/// Steps for the list of users. The shared database also holds the users of other scenarios, so the steps
/// look only at the scenario's own.
type UserSteps() =
    let database = new DatabaseFixture()
    let names = AccountNames()
    let mutable ownUsers: Set<NormalizedName> = Set.empty

    /// Creates an account and waits until the overview has it. The user is stored in the same commit, so
    /// the list is complete from then on.
    let createAccount (accountId: AccountId) (create: Database -> Result<unit, 'error>) =
        let work = database.BeginWork()

        match create work.Database with
        | Ok() -> database.Commit()
        | Error error ->
            database.Rollback()
            failwithf "The account could not be created: %A" error

        ownUsers <- ownUsers |> Set.add accountId.User
        OverviewReading.waitFor database.ReadDatabase accountId

    [<When("a savings account \"([^\"]+)\" is created for the user \"([^\"]+)\"")>]
    member _.WhenASavingsAccountIsCreated(account: string, user: string) =
        let accountId = names.AccountOf(sprintf "%s / %s" user account)
        createAccount accountId (fun work -> Transactions.create database.Bus.send work accountId SEK)

    [<When("a current account \"([^\"]+)\" is created for the user \"([^\"]+)\"")>]
    member _.WhenACurrentAccountIsCreated(account: string, user: string) =
        let accountId = names.AccountOf(sprintf "%s / %s" user account)
        createAccount accountId (fun work -> Current.create database.Bus.send work accountId SEK)

    [<Then("the listed users are (.+)")>]
    member _.ThenTheListedUsersAre(users: string) =
        let expected = users.Split ", " |> Array.map names.UserOf |> List.ofArray
        let listed = Users.list database.ReadDatabase |> List.filter ownUsers.Contains
        Assert.Equal<NormalizedName list>(expected, listed)
