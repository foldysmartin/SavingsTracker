namespace SavingsTracker.Tests.Concurrency

open System
open System.Threading
open System.Threading.Tasks
open global.Xunit
open SavingsTracker.Shared
open SavingsTracker.Savings
open SavingsTracker.Accounts
open SavingsTracker.Web
open SavingsTracker.Tests
open SavingsTracker.Tests.Property

/// The web application on the shared database, with a visitor who is signed in.
type SharedApplication() =
    let web = new WebFixture(SignedIn, Shared.database)

    let token = web.TokenOf(web.Get("/").Result |> snd)

    /// Posts a form to a path and returns the status and the page.
    member _.Post(path: string, fields: (string * string) list) : int * string =
        web.PostForm(path, ("__RequestVerificationToken", token) :: fields).Result

    /// Uploads an export to an account and returns the status and the page.
    member _.Import(path: string, export: string) : int * string =
        web.PostFile(path, "file", "export.csv", export, [ "__RequestVerificationToken", token ]).Result

    interface IDisposable with
        member _.Dispose() = (web :> IDisposable).Dispose()

/// Two writers that save to one account at the same moment. Each round has an account of its own, and
/// checks what each writer was told against what is stored and what the overview shows.
type AccountConcurrencyTests(app: SharedApplication) =
    /// Enough rounds for either writer to come first in some of them.
    let rounds = 15

    let shared = DatabaseFixture()
    let isin = Valid.isin "SE0CONCURR01"
    let day (number: int) = DateOnly(2025, 9, number)
    let deposit number amount = Deposit(day number, Valid.money SEK amount)
    let buy number quantity cost = Buy(isin, day number, Valid.price 100m, Valid.money SEK cost, None, Valid.quantity quantity)
    let sell number quantity proceeds = Sell(isin, day number, Valid.price 100m, Valid.money SEK proceeds, None, Valid.quantity quantity)

    let export =
        """Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
2025-09-01;Insättning;;;5000;SEK;;
2025-09-02;Köp;8;100;-800;SEK;;SE0CONCURR01
2025-09-03;Sälj;3;100;300;SEK;;SE0CONCURR01
"""

    let exported = [ deposit 1 5000m; buy 2 8 800m; sell 3 3 300m ]

    /// Runs both writers on threads of their own, released together, and returns what each was told.
    let together (first: unit -> 'outcome) (second: unit -> 'outcome) : 'outcome * 'outcome =
        use ready = new Barrier(2)

        let start (write: unit -> 'outcome) =
            Task.Factory.StartNew(
                (fun () ->
                    Assert.True(ready.SignalAndWait Waiting.limit, "the other writer did not start")
                    write ()),
                TaskCreationOptions.LongRunning
            )

        let writers = [| start first; start second |]
        Task.WhenAll(writers).WaitAsync(Waiting.limit).GetAwaiter().GetResult() |> ignore
        writers.[0].Result, writers.[1].Result

    let newAccountId () = TestAccount.named (Guid.NewGuid().ToString "N")

    /// The fields of the form that creates the account.
    let creationOf (accountId: AccountId) (currency: Currency) =
        [
            "user", NormalizedName.value accountId.User
            "name", NormalizedName.value accountId.Account
            "currency", Currency.code currency
        ]

    let pathOf (accountId: AccountId) (action: string) =
        AccountPages.addressOf accountId + "/" + action

    /// An account of its own for each of two users, with the same name.
    let newNamesakes () : AccountId * AccountId =
        let name = Guid.NewGuid().ToString "N"
        TestAccount.ownedBy "Anna" name, TestAccount.ownedBy "Erik" name

    let newSavingsAccount () : AccountId =
        let accountId = newAccountId ()
        shared.CreateAccount(accountId, SEK)
        OverviewReading.waitFor shared.ReadDatabase accountId
        accountId

    let newCurrentAccount () : AccountId =
        let accountId = newAccountId ()
        let status, _ = app.Post("/current", creationOf accountId SEK)
        Assert.Equal(200, status)
        OverviewReading.waitFor shared.ReadDatabase accountId
        accountId

    /// Posts the transaction as the manual entry form does, with the fields its kind does not use blank.
    let enter (accountId: AccountId) (transaction: Transaction) : int * string =
        let trade kind (isin, date: DateOnly, price, amount, quantity) =
            kind, Isin.value isin, date, Text.ofQuantity quantity, Text.ofPrice price, amount

        let kind, isin, date, quantity, price, amount =
            match transaction with
            | Buy(isin, date, price, cost, _, quantity) -> trade "Buy" (isin, date, price, cost, quantity)
            | Sell(isin, date, price, proceeds, _, quantity) -> trade "Sell" (isin, date, price, proceeds, quantity)
            | Deposit(date, amount) -> "Deposit", "", date, "", "", amount
            | other -> failwithf "These tests do not enter %A." other

        app.Post(
            pathOf accountId "transactions",
            [
                "kind", kind
                "isin", isin
                "date", date.ToString "yyyy-MM-dd"
                "quantity", quantity
                "price", price
                "amount", Text.ofMoney amount
                "fee", ""
                "tax", ""
                "adrFee", ""
                "currency", Currency.code (Money.currency amount)
            ]
        )

    /// Checks that one writer got a 200 and the other a 409 with the reason, and returns what the first
    /// one wrote.
    let assertOneSaved (reason: string) (first: 'write, second: 'write) (outcomes: (int * string) * (int * string)) : 'write =
        let saved, (refusal: string) =
            match outcomes with
            | (200, _), (409, page) -> first, page
            | (409, page), (200, _) -> second, page
            | (firstStatus, _), (secondStatus, _) ->
                failwithf "Expected a 200 and a 409 but got %d and %d." firstStatus secondStatus

        Assert.Contains(reason, refusal)
        saved

    let cashEffect (transaction: Transaction) : decimal =
        match transaction with
        | Buy(_, _, _, cost, _, _) -> -(Money.value cost)
        | Sell(_, _, _, proceeds, _, _) -> Money.value proceeds
        | Deposit(_, amount) -> Money.value amount
        | other -> failwithf "These tests do not store %A." other

    /// Checks that the account stores exactly the transactions, one version each after its creation, and
    /// that the overview has their cash and shares at that version.
    let assertHolds (accountId: AccountId) (expected: Transaction list) : unit =
        let version, stored = shared.ReadTransactions accountId
        Assert.Equal(expected.Length, stored.Length)

        for transaction in expected do
            Assert.Contains(transaction, stored)

        Assert.Equal(1 + stored.Length, version)

        match OverviewReading.caughtUp shared.ReadDatabase accountId with
        | Account.Current _ -> failwith "The overview has a current account."
        | Account.Savings savings ->
            Assert.Equal(version, savings.Version)
            Assert.Equal(Valid.money SEK (List.sumBy cashEffect stored), savings.Cash)
            let owned = savings.Securities |> List.sumBy (fun security -> Quantity.value security.Owned)
            Assert.Equal(History.held isin stored, owned)

    /// The one value of the column that the account's rows in the table have.
    let storedColumn (table: string) (column: string) (accountId: AccountId) : string =
        shared.ReadDatabase.query (
            sprintf "select %s as value from %s where user_name = @user and account_name = @account" column table,
            TestAccount.parameters accountId
        )
        |> List.exactlyOne
        |> fun row -> string row.["value"]

    /// The app takes one upload per account every five seconds, so these imports call what its handler
    /// calls and classify the errors as it does.
    [<Fact>]
    member _.``two imports of one file store each transaction once``() =
        shared.Resolve [ isin ]

        for _ in 1..rounds do
            let accountId = newSavingsAccount ()

            let import () =
                SavingsTracker.Avanza.Import.Import.parse Shared.sources shared.Bus shared.Connection accountId export
                |> Result.mapError Api.Import.failureOf

            let outcomes = together import import

            let hasOneWinner =
                match outcomes with
                | Ok 3, (Ok 0 | Error Conflict)
                | (Ok 0 | Error Conflict), Ok 3 -> true
                | _ -> false

            Assert.True(hasOneWinner, sprintf "The imports ended with %A." outcomes)
            assertHolds accountId exported

    [<Fact>]
    member _.``an import and a manual entry are both stored, or the loser gets a 409``() =
        shared.Resolve [ isin ]
        let entered = deposit 4 70m

        for _ in 1..rounds do
            let accountId = newSavingsAccount ()

            let (importStatus, _), (entryStatus, _) =
                together (fun () -> app.Import(pathOf accountId "import", export)) (fun () -> enter accountId entered)

            match importStatus, entryStatus with
            | 200, 200 -> entered :: exported
            | 200, 409 -> exported
            | 409, 200 -> [ entered ]
            | _ -> failwithf "The import got a %d and the manual entry a %d." importStatus entryStatus
            |> assertHolds accountId

    [<Fact>]
    member _.``one of two sells that together oversell is stored``() =
        shared.Resolve [ isin ]
        let bought = buy 1 10 1000m
        let sells = sell 2 6 600m, sell 3 7 700m

        for _ in 1..rounds do
            let accountId = newSavingsAccount ()
            Assert.Equal(200, fst (enter accountId bought))

            let stored =
                together (fun () -> enter accountId (fst sells)) (fun () -> enter accountId (snd sells))
                |> assertOneSaved "more shares than the account holds" sells

            assertHolds accountId [ bought; stored ]

    [<Theory>]
    [<InlineData("/savings", "tx_transaction")>]
    [<InlineData("/current", "ca_cash")>]
    member _.``an account created twice is created once``(path: string, table: string) =
        // The currency tells which of the two creations is stored.
        let currencies = SEK, USD

        for _ in 1..rounds do
            let accountId = newAccountId ()

            let create currency () =
                app.Post(path, creationOf accountId currency)

            let created =
                together (create (fst currencies)) (create (snd currencies))
                |> assertOneSaved "That user already has an account with that name." currencies

            Assert.Equal(Currency.code created, storedColumn table "currency" accountId)

            let version, cash =
                match OverviewReading.caughtUp shared.ReadDatabase accountId with
                | Account.Current current -> current.Version, current.Cash
                | Account.Savings savings -> savings.Version, savings.Cash

            Assert.Equal(1, version)
            Assert.Equal(Valid.money created 0m, cash)

    [<Fact>]
    member _.``one of two cash updates from the same version is stored``() =
        let amounts = 100m, 250m

        for _ in 1..rounds do
            let accountId = newCurrentAccount ()

            let setCash (amount: decimal) () =
                app.Post(pathOf accountId "cash", [ "amount", Text.ofDecimal amount; "version", "1" ])

            let saved =
                together (setCash (fst amounts)) (setCash (snd amounts))
                |> assertOneSaved "The account changed while saving; try again." amounts

            // Stored in minor units.
            Assert.Equal(Text.ofDecimal (saved * 100m), storedColumn "ca_cash" "amount" accountId)

            match OverviewReading.caughtUp shared.ReadDatabase accountId with
            | Account.Savings _ -> failwith "The overview has a savings account."
            | Account.Current current ->
                Assert.Equal(2, current.Version)
                Assert.Equal(Valid.money SEK saved, current.Cash)

    [<Fact>]
    member _.``two users' accounts of the same name are created and written to independently``() =
        for _ in 1..rounds do
            let anna, erik = newNamesakes ()
            let create accountId () = app.Post("/savings", creationOf accountId SEK)
            let amounts = 100m, 250m

            for writers in
                [
                    create anna, create erik
                    (fun () -> enter anna (deposit 1 (fst amounts))), (fun () -> enter erik (deposit 1 (snd amounts)))
                ] do
                let (firstStatus, _), (secondStatus, _) = writers ||> together
                Assert.Equal((200, 200), (firstStatus, secondStatus))

            assertHolds anna [ deposit 1 (fst amounts) ]
            assertHolds erik [ deposit 1 (snd amounts) ]

    interface IClassFixture<SharedApplication>
