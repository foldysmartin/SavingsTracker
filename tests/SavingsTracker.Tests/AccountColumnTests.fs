namespace SavingsTracker.Tests

open System
open global.Xunit
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings
open SavingsTracker.Accounts
open SavingsTracker.Tests.Property

/// Both parts of an account's identity are normalized names, so the compiler accepts them the wrong way
/// round. A module that swapped them in every statement would still read back what it wrote.
module AccountColumnTests =
    let private fixture = DatabaseFixture()

    let private isin = Valid.isin "IE00B77D4428"

    let private write (action: Database -> Result<'value, 'error>) : unit =
        let work = fixture.Connection.beginTransaction ()

        match action work.Database with
        | Ok _ -> work.commit ()
        | Error error ->
            work.rollback ()
            failwithf "Expected the write to succeed but got %A" error

    /// The user and the account name of the rows in the table that mention the name in either column.
    let private storedNames (table: string) (name: string) : (string * string) list =
        fixture.ReadDatabase.query (
            sprintf "select distinct user_name, account_name from %s where @name in (user_name, account_name)" table,
            [ "@name", name :> obj ]
        )
        |> List.map (fun row -> string row.["user_name"], string row.["account_name"])

    let private assertColumns (tables: string list) (accountId: AccountId) : unit =
        let user = NormalizedName.value accountId.User
        let account = NormalizedName.value accountId.Account

        for table in tables do
            Waiting.eventually (fun () ->
                Assert.Equal<(string * string) list>([ user, account ], storedNames table account))

    [<Fact>]
    let ``every table of a savings account has the user and the account name in their own columns`` () =
        let accountId = TestAccount.ownedBy "Anna" (Guid.NewGuid().ToString "N")
        let buy = Buy(isin, DateOnly(2025, 9, 1), Valid.price 10m, Valid.money SEK 50m, None, Valid.quantity 5)
        fixture.CreateAccount(accountId, SEK)
        fixture.Resolve [ isin ]
        write (fun database -> Transactions.apply fixture.Bus.send database accountId [ buy ])

        assertColumns [ "tx_transaction"; "ov_cash"; "ov_version"; "ov_security"; "al_cash"; "al_position" ] accountId

    [<Fact>]
    let ``every table of a current account has the user and the account name in their own columns`` () =
        let accountId = TestAccount.ownedBy "Anna" (Guid.NewGuid().ToString "N")
        write (fun database -> Current.create fixture.Bus.send database accountId SEK)
        write (fun database -> Current.updateCashAccount fixture.Bus.send database accountId 1 10m)

        assertColumns [ "ca_cash"; "ca_version"; "ov_cash"; "ov_version"; "al_cash" ] accountId
