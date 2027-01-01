namespace SavingsTracker.Tests

open System
open global.Xunit
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings
open SavingsTracker.Accounts
open SavingsTracker.SqliteBus
open SavingsTracker.Web
open SavingsTracker.Tests.Property

/// Contract checks for an account's version, from the module that owns the account to the overview
/// (ADR 0004).
module AccountVersionTests =
    let private fixture = DatabaseFixture()

    let private newAccountId () =
        TestAccount.named (Guid.NewGuid().ToString "N")

    let private deposit (day: int) =
        Deposit(DateOnly(2025, 9, day), Valid.money SEK 100m)

    /// Runs the action in a unit of work of its own and commits, also when it returns an error, so a
    /// test sees whatever a refused write left behind.
    let private inWork (connection: Connection) (action: Database -> 'a) : 'a =
        let work = connection.beginTransaction ()

        try
            let outcome = action work.Database
            work.commit ()
            outcome
        with _ ->
            work.rollback ()
            reraise ()

    let private assertOk (outcome: Result<'a, 'e>) : unit =
        match outcome with
        | Ok _ -> ()
        | Error error -> failwithf "Expected the write to succeed but got %A" error

    /// Keeps the messages a module sends instead of delivering them.
    type private Recorder<'message>() =
        let mutable messages: 'message list = []

        /// The messages sent so far, oldest first.
        member _.Messages = messages

        member _.Send (_: Database) (message: 'message) : Result<unit, DatabaseError> =
            messages <- messages @ [ message ]
            Ok()

    let private accountIdOf (account: Account) : AccountId =
        match account with
        | Account.Current current -> current.AccountId
        | Account.Savings savings -> savings.AccountId

    let private cashOf (account: Account) : Money =
        match account with
        | Account.Current current -> current.Cash
        | Account.Savings savings -> savings.Cash

    let private overviewOf (connection: Connection) (accountId: AccountId) : Account =
        Overview.read (Connection.readDatabase connection) accountId
        |> Option.defaultWith (fun () -> failwith "The overview does not know the account.")

    /// The account's version as the overview reads it alone and as it lists it.
    let private overviewVersions (connection: Connection) (accountId: AccountId) : int * int =
        let listed =
            Overview.list (Connection.readDatabase connection) accountId.User
            |> List.filter (fun account -> accountIdOf account = accountId)
            |> List.exactlyOne

        OverviewReading.versionOf (overviewOf connection accountId), OverviewReading.versionOf listed

    [<Fact>]
    let ``a new savings account is sent and stored with version 1`` () =
        let accountId = newAccountId ()
        let sent = Recorder<SavingsAccountCreated>()

        inWork fixture.Connection (fun database -> Transactions.create sent.Send database accountId SEK) |> assertOk

        let expected: SavingsAccountCreated = { AccountId = accountId; Currency = SEK; Version = 1 }
        Assert.Equal(expected, Assert.Single sent.Messages)
        Assert.Equal(1, fst (Transactions.read fixture.ReadDatabase accountId))

    [<Fact>]
    let ``written transactions are sent with the version that is read afterwards`` () =
        let accountId = newAccountId ()
        fixture.CreateAccount(accountId, SEK)
        let sent = Recorder<TransactionsWritten>()

        let versionAfter transactions =
            inWork fixture.Connection (fun database -> Transactions.apply sent.Send database accountId transactions)
            |> assertOk

            fst (Transactions.read fixture.ReadDatabase accountId)

        let read = [ versionAfter [ deposit 1; deposit 2 ]; versionAfter [ deposit 3 ] ]

        Assert.Equal<int list>([ 3; 4 ], read)
        Assert.Equal<int list>(read, sent.Messages |> List.map _.Version)

    /// Creates a current account without telling the overview.
    let private newCurrentAccount () : AccountId =
        let accountId = newAccountId ()

        inWork fixture.Connection (fun database -> Current.create (fun _ _ -> Ok()) database accountId SEK)
        |> assertOk

        accountId

    let private storedCash (accountId: AccountId) : string =
        fixture.ReadDatabase.querySingle (
            "select amount from ca_cash where user_name = @user and account_name = @account",
            TestAccount.parameters accountId
        )
        |> Option.map (fun row -> string row.["amount"])
        |> Option.defaultWith (fun () -> failwith "The account has no cash row.")

    [<Fact>]
    let ``a new current account is sent with version 1`` () =
        let accountId = newAccountId ()
        let sent = Recorder<CurrentAccountCreated>()

        inWork fixture.Connection (fun database -> Current.create sent.Send database accountId SEK) |> assertOk

        let expected: CurrentAccountCreated = { AccountId = accountId; Currency = SEK; Version = 1 }
        Assert.Equal(expected, Assert.Single sent.Messages)

    [<Fact>]
    let ``each cash update is sent with one version more`` () =
        let accountId = newCurrentAccount ()
        let sent = Recorder<CashUpdate>()

        for expectedVersion, amount in [ 1, 10m; 2, 20m; 3, 20m ] do
            inWork fixture.Connection (fun database ->
                Current.updateCashAccount sent.Send database accountId expectedVersion amount)
            |> assertOk

        let updateTo version amount : CashUpdate =
            { AccountId = accountId; Cash = Valid.money SEK amount; Version = version }

        Assert.Equal<CashUpdate list>([ updateTo 2 10m; updateTo 3 20m; updateTo 4 20m ], sent.Messages)

    [<Theory>]
    [<InlineData(1)>]
    [<InlineData(3)>]
    let ``a cash update that expects another version writes and sends nothing`` (expectedVersion: int) =
        let accountId = newCurrentAccount ()
        let sent = Recorder<CashUpdate>()

        let update expected amount =
            inWork fixture.Connection (fun database ->
                Current.updateCashAccount sent.Send database accountId expected amount)

        update 1 10m |> assertOk

        Assert.Equal(Error(CashError.VersionConflict(expectedVersion, 2)), update expectedVersion 99m)
        Assert.Equal("1000", storedCash accountId)
        Assert.Single sent.Messages |> ignore
        // The refused update did not take a version either.
        update 2 30m |> assertOk

    [<Fact>]
    let ``a first cash update that expects another version than 1 is a conflict`` () =
        let accountId = newCurrentAccount ()

        let outcome =
            inWork fixture.Connection (fun database ->
                Current.updateCashAccount (fun _ _ -> Ok()) database accountId 2 99m)

        Assert.Equal(Error(CashError.VersionConflict(2, 1)), outcome)
        Assert.Equal("0", storedCash accountId)

    [<Fact>]
    let ``the overview of a savings account has the version of the last message`` () =
        let accountId = newAccountId ()

        let versionsAfter update =
            inWork fixture.Connection update |> assertOk
            overviewVersions fixture.Connection accountId

        let written version : TransactionsWritten =
            { AccountId = accountId; Transactions = [ deposit version ]; Version = version }

        // A version no real creation has, so that a stored one is told from the default.
        Assert.Equal((5, 5), versionsAfter (fun database ->
            Overview.registerSavingsAccount database { AccountId = accountId; Currency = SEK; Version = 5 }))
        Assert.Equal((7, 7), versionsAfter (fun database -> Overview.updateSavings database (written 7)))
        Assert.Equal((8, 8), versionsAfter (fun database -> Overview.updateSavings database (written 8)))

    [<Fact>]
    let ``the overview of a current account has the version of the last message`` () =
        let accountId = newAccountId ()

        let versionsAfter update =
            inWork fixture.Connection update |> assertOk
            overviewVersions fixture.Connection accountId

        let updateTo version : CashUpdate =
            { AccountId = accountId; Cash = Valid.money SEK 10m; Version = version }

        // A version no real creation has, so that a stored one is told from the default.
        Assert.Equal((5, 5), versionsAfter (fun database ->
            Overview.registerCurrentAccount database { AccountId = accountId; Currency = SEK; Version = 5 }))
        Assert.Equal((7, 7), versionsAfter (fun database -> Overview.updateCurrent database (updateTo 7)))
        Assert.Equal((8, 8), versionsAfter (fun database -> Overview.updateCurrent database (updateTo 8)))

    [<Fact>]
    let ``transactions the overview refuses leave its version as it was`` () =
        let accountId = newAccountId ()
        fixture.CreateAccount(accountId, SEK)
        OverviewReading.waitFor fixture.ReadDatabase accountId

        let refused: TransactionsWritten =
            {
                AccountId = accountId
                Transactions = [ Deposit(DateOnly(2025, 9, 1), Valid.money USD 1m) ]
                Version = 2
            }

        inWork fixture.Connection (fun database -> Overview.updateSavings database refused)
        |> Result.isError
        |> Assert.True

        Assert.Equal((1, 1), overviewVersions fixture.Connection accountId)

    /// The tables of the two account modules as they were before accounts had a stored version, with
    /// one account of each kind that already has activity.
    let private earlierAccounts =
        [
            """create table ca_cash (
                   user_name    text    not null,
                   account_name text    not null,
                   amount       integer not null,
                   currency     text    not null,
                   primary key (user_name, account_name)
               )"""
            """create table ov_cash (
                   user_name    text    not null,
                   account_name text    not null,
                   kind         text    not null,
                   amount       integer not null,
                   currency     text    not null,
                   primary key (user_name, account_name)
               )"""
            """create table ov_security (
                   user_name      text    not null,
                   account_name   text    not null,
                   isin           text    not null,
                   owned          integer not null,
                   total_cost     integer not null,
                   total_sold     integer not null,
                   dividends      integer not null,
                   currency       text    not null,
                   name           text    not null,
                   price          text,
                   price_currency text,
                   value_security integer not null,
                   value_account  integer not null,
                   primary key (user_name, account_name, isin)
               )"""
            Transactions.schemaScript
            "insert into ca_cash values ('Saver', 'Earlier Current', 75000, 'SEK')"
            """insert into tx_transaction (user_name, account_name, occurred_on, kind, amount, currency, version)
               values ('Saver', 'Earlier Savings', '2025-08-01', 'AccountCreated', 0, 'SEK', 1),
                      ('Saver', 'Earlier Savings', '2025-08-02', 'Deposit', 10000, 'SEK', 2)"""
            """insert into ov_cash values
                   ('Saver', 'Earlier Current', 'current', 75000, 'SEK'),
                   ('Saver', 'Earlier Savings', 'savings', 10000, 'SEK')"""
        ]

    /// Opens the earlier database as the app does at startup, twice as after a restart. Each fact
    /// has a database of its own, because the shared one is created with the current tables.
    let private openEarlierDatabase () : TemporaryDatabase =
        let file = new TemporaryDatabase(earlierAccounts)
        DatabaseSetup.applySchemas file.Connection
        DatabaseSetup.applySchemas file.Connection
        file

    let private newBus (file: TemporaryDatabase) =
        let bus = SqliteBus.create file.Connection
        Subscriptions.register bus
        bus

    [<Fact>]
    let ``accounts from before versions were stored read as version 1`` () =
        use file = openEarlierDatabase ()

        for name in [ "Earlier Current"; "Earlier Savings" ] do
            Assert.Equal((1, 1), overviewVersions file.Connection (TestAccount.named name))

    [<Fact>]
    let ``the cash of an account from before versions were stored can be updated`` () =
        use file = openEarlierDatabase ()
        let accountId = TestAccount.named "Earlier Current"
        let bus = newBus file
        use _ = new RunningBus(bus)

        let update expectedVersion amount =
            inWork file.Connection (fun database ->
                Current.updateCashAccount bus.send database accountId expectedVersion amount)

        update 1 500m |> assertOk

        Waiting.eventually (fun () -> Assert.Equal((2, 2), overviewVersions file.Connection accountId))
        Assert.Equal(Valid.money SEK 500m, cashOf (overviewOf file.Connection accountId))
        Assert.Equal(Error(CashError.VersionConflict(1, 2)), update 1 600m)

    [<Fact>]
    let ``a savings account from before versions were stored catches up at its next write`` () =
        use file = openEarlierDatabase ()
        let accountId = TestAccount.named "Earlier Savings"
        let bus = newBus file
        use _ = new RunningBus(bus)

        inWork file.Connection (fun database -> Transactions.apply bus.send database accountId [ deposit 1 ])
        |> assertOk

        Waiting.eventually (fun () -> Assert.Equal((3, 3), overviewVersions file.Connection accountId))
        Assert.Equal(Valid.money SEK 200m, cashOf (overviewOf file.Connection accountId))
