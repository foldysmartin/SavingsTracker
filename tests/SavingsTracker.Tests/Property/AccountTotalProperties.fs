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
    let private fixture = DatabaseFixture()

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

    let private applyIn (database: Database) (accountId: AccountId) (transactions: Transaction list) =
        Transactions.apply (fun written -> fixture.Bus.send database written) database accountId transactions

    let private apply (connection: Connection) (accountId: AccountId) (transactions: Transaction list) =
        inWork connection (fun database -> applyIn database accountId transactions)

    let private newAccount (connection: Connection) : AccountId =
        let accountId = Valid.accountId (Guid.NewGuid().ToString "N")

        inWork connection (fun database ->
            Transactions.create (fun created -> fixture.Bus.send database created) database accountId SEK)
        |> required

        accountId

    let private newSharedAccount () =
        fixture.Resolve History.tradedIsins
        newAccount fixture.Connection

    /// The account's totals as the overview reports them.
    let private totalsOf (database: Query) (accountId: AccountId) : SavingsAccount =
        match Overview.read database accountId with
        | Some(Account.Savings savings) -> savings
        | other -> failwithf "Expected a savings account but the overview reports %A" other

    [<Property(MaxTest = 40)>]
    let ``one batch and two give the same totals`` (ValidHistory transactions) (NonNegativeInt splitAt) =
        let first, second = transactions |> List.splitAt (splitAt % (transactions.Length + 1))

        let totalsAfter batches =
            let accountId = newSharedAccount ()

            for batch in batches do
                apply fixture.Connection accountId batch |> required |> ignore

            let totals = totalsOf fixture.ReadDatabase accountId
            totals.Cash, totals.Securities

        Assert.Equal(totalsAfter [ transactions ], totalsAfter [ first; second ])

    [<Property(MaxTest = 20)>]
    let ``shares held never go below zero`` (AttemptedHistory transactions) =
        let accountId = newSharedAccount ()

        // One batch each, so a refused sell leaves the transactions around it in place.
        for transaction in transactions do
            match apply fixture.Connection accountId [ transaction ] with
            | Ok _
            | Error(Oversell _) -> ()
            | Error other -> failwithf "Expected the transaction to be written or oversold but got %A" other

        let accepted = History.withoutOverselling transactions

        for security in (totalsOf fixture.ReadDatabase accountId).Securities do
            let owned = Quantity.value security.Owned
            Assert.True(owned >= 0)
            Assert.Equal(History.held security.Isin accepted, owned)

    [<Property(MaxTest = 20)>]
    let ``a sell larger than the holding is refused with nothing written``
        (ValidHistory transactions)
        (PositiveInt excess)
        =
        let accountId = newSharedAccount ()
        apply fixture.Connection accountId transactions |> required |> ignore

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

            // Compared before the rollback, which would hide anything the refused sell wrote.
            let work = fixture.Connection.beginTransaction ()

            try
                let stored () = Transactions.read work.Database accountId, totalsOf work.Database accountId
                let before = stored ()

                Assert.Equal(
                    Error(Oversell(isin, Valid.quantity held, excess)),
                    applyIn work.Database accountId [ oversell ]
                )

                Assert.Equal(before, stored ())
            finally
                work.rollback ()

    let private listingService = SecuritiesStub()

    /// Stores each security with its price and category, as resolving and then categorising it does.
    let private store (connection: Connection) (Listings listings) =
        let sources = { OpenFigiUrl = listingService.Url; YahooUrl = listingService.Url }

        for isin, price, category in listings do
            listingService.Quotes(Isin.value isin, Text.ofPrice price)
            Securities.resolve sources fixture.Bus connection isin |> required |> ignore

            match category with
            | None -> ()
            | Some chosen ->
                inWork connection (fun database ->
                    Securities.categorise (fun changed -> fixture.Bus.send database changed) database isin chosen)
                |> required

    // Each case has a database of its own: the allocation adds up every account, so in the shared
    // one the accounts of other tests would be counted too.
    [<Property(MaxTest = 20)>]
    let ``allocation values add up to the overview's values when every price is in SEK``
        (listings: Listings)
        (ValidHistory first)
        (ValidHistory second)
        =
        use database =
            new TemporaryDatabase(
                [ Transactions.schemaScript; Overview.schemaScript; Securities.schemaScript; Allocations.schemaScript ]
            )

        store database.Connection listings
        let query = Connection.readDatabase database.Connection

        let accounts =
            [ first; second ]
            |> List.map (fun transactions ->
                let accountId = newAccount database.Connection
                apply database.Connection accountId transactions |> required |> ignore
                totalsOf query accountId)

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

        let allocation = Allocations.read query
        let valueOf (holding: Holding) = Money.value holding.Value
        let actual = CategoryTable.init (fun category -> CategoryTable.get category allocation.Categories |> valueOf)

        Assert.Equal(expected, actual)
        Assert.Equal(worthOf None, valueOf allocation.Uncategorised)

        Assert.Equal(cash + List.sumBy worth positions, Money.value allocation.Total)
