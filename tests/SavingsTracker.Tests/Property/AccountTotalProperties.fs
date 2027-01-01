namespace SavingsTracker.Tests.Property

open System
open global.Xunit
open FsCheck
open FsCheck.Xunit
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Messaging
open SavingsTracker.Savings
open SavingsTracker.Accounts
open SavingsTracker.Overview
open SavingsTracker.Securities
open SavingsTracker.Tests

/// Properties of the totals the account overview and the allocation derive from transactions.
[<Properties(Arbitrary = [| typeof<HistoryGenerators> |])>]
module AccountTotalProperties =
    let private shared = DatabaseFixture()

    let private required (outcome: Result<'a, 'e>) : 'a =
        outcome |> Result.defaultWith (fun error -> failwithf "%A" error)

    /// Runs the action in a unit of work of its own, committing when it succeeds. An exception rolls
    /// it back too, because an open one would lock the shared database for every other test.
    let private inWork (connection: Connection) (action: Database -> Result<'a, 'e>) : Result<'a, 'e> =
        let work = connection.beginTransaction ()

        let outcome =
            try
                action work.Database
            with _ ->
                work.rollback ()
                reraise ()

        match outcome with
        | Ok _ -> work.commit ()
        | Error _ -> work.rollback ()

        outcome

    let private apply (fixture: DatabaseFixture) (accountId: AccountId) (transactions: Transaction list) =
        inWork fixture.Connection (fun database ->
            Transactions.apply fixture.Bus.send database accountId transactions)

    let private newAccount (fixture: DatabaseFixture) : AccountId =
        let accountId = TestAccount.named (Guid.NewGuid().ToString "N")
        fixture.CreateAccount(accountId, SEK)
        accountId

    let private newSharedAccount () =
        shared.Resolve History.tradedIsins
        newAccount shared

    /// The account's totals as the overview reports them once it has followed every save.
    let private totalsOf (fixture: DatabaseFixture) (accountId: AccountId) : SavingsAccount =
        match OverviewReading.caughtUp fixture.ReadDatabase accountId with
        | Account.Savings savings -> savings
        | Account.Current _ -> failwith "Expected a savings account but the overview reports a current one."

    [<Property(MaxTest = 40)>]
    let ``one batch and two give the same totals`` (ValidHistory transactions) (NonNegativeInt splitAt) =
        let first, second = transactions |> List.splitAt (splitAt % (transactions.Length + 1))

        let totalsAfter batches =
            let accountId = newSharedAccount ()

            for batch in batches do
                apply shared accountId batch |> required |> ignore

            let totals = totalsOf shared accountId
            totals.Cash, totals.Securities

        Assert.Equal(totalsAfter [ transactions ], totalsAfter [ first; second ])

    [<Property(MaxTest = 20)>]
    let ``shares held never go below zero`` (AttemptedHistory transactions) =
        let accountId = newSharedAccount ()

        // One batch each, so a refused sell leaves the transactions around it in place.
        for transaction in transactions do
            match apply shared accountId [ transaction ] with
            | Ok _
            | Error(Oversell _) -> ()
            | Error other -> failwithf "Expected the transaction to be written or oversold but got %A" other

        let accepted = History.withoutOverselling transactions

        for security in (totalsOf shared accountId).Securities do
            let owned = Quantity.value security.Owned
            Assert.True(owned >= 0)
            Assert.Equal(History.held security.Isin accepted, owned)

    [<Property(MaxTest = 20)>]
    let ``a sell larger than the holding is refused with nothing written``
        (ValidHistory transactions)
        (PositiveInt excess)
        =
        let accountId = newSharedAccount ()
        apply shared accountId transactions |> required |> ignore

        for isin in History.tradedIsins do
            let held = History.held isin transactions

            let oversell =
                Sell(
                    isin,
                    History.firstDay.AddDays -1,
                    Valid.price 1m,
                    Valid.money SEK 1m,
                    None,
                    Valid.quantity (held + excess)
                )

            let stored () = shared.ReadTransactions accountId, totalsOf shared accountId
            let before = stored ()

            // Committed although it is refused, so that anything the refused sell wrote is found.
            let work = shared.Connection.beginTransaction ()

            let outcome =
                try
                    Transactions.apply shared.Bus.send work.Database accountId [ oversell ]
                finally
                    work.commit ()

            Assert.Equal(Error(Oversell(isin, Valid.quantity held, excess)), outcome)
            Assert.Equal(before, stored ())

    let private listingService = SecuritiesStub()

    /// Stores each security with its price and category, as resolving and then categorising it does.
    let private store (fixture: DatabaseFixture) (Listings listings) =
        let sources = SecurityServices.sourcesAt listingService.Url

        for isin, price, category in listings do
            listingService.Quotes(Isin.value isin, Text.ofPrice price)
            Securities.resolve sources fixture.Bus fixture.Connection isin |> required |> ignore

            match category with
            | None -> ()
            | Some chosen ->
                inWork fixture.Connection (fun database ->
                    Securities.categorise fixture.Bus.send database isin chosen)
                |> required

    // Each case has a database of its own: it gives the traded securities prices and categories, which
    // the accounts of every test share.
    [<Property(MaxTest = 20)>]
    let ``allocation values add up to the overview's values when every price is in SEK``
        (listings: Listings)
        (ValidHistory first)
        (ValidHistory second)
        =
        use database = new TrackerDatabase()
        let fixture = DatabaseFixture(lazy database)
        store fixture listings

        let accounts =
            [ first; second ]
            |> List.map (fun transactions ->
                let accountId = newAccount fixture
                apply fixture accountId transactions |> required |> ignore
                totalsOf fixture accountId)

        let cash = accounts |> List.sumBy (fun account -> Money.value account.Cash)
        let (Listings listed) = listings
        let categoryOf = listed |> List.map (fun (isin, _, category) -> isin, category) |> Map.ofList

        let positions = accounts |> List.collect _.Securities
        let worth position = Money.value position.CurrentValue.InAccountCurrency

        let worthOf category =
            positions |> List.filter (fun position -> categoryOf.[position.Isin] = category) |> List.sumBy worth

        let expected =
            CategoryTable.init (fun category ->
                match category with
                | Category.Cash -> cash + worthOf (Some category)
                | _ -> worthOf (Some category))

        // The allocation follows a message together with the overview, which has caught up by now.
        let allocation = Allocations.read fixture.ReadDatabase (TestAccount.userNamed TestAccount.defaultUser)
        let valueOf (holding: Holding) = Money.value holding.Value
        let actual = CategoryTable.init (fun category -> CategoryTable.get category allocation.Categories |> valueOf)

        Assert.Equal(expected, actual)
        Assert.Equal(worthOf None, valueOf allocation.Uncategorised)

        Assert.Equal(cash + List.sumBy worth positions, Money.value allocation.Total)
