namespace SavingsTracker.Overview

open System
open System.Globalization
open System.Reflection
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings
open SavingsTracker.Accounts
open SavingsTracker.Securities
open SavingsTracker.Rates

type Holding =
    {
        Value: Money
        Share: decimal
    }

type Allocation =
    {
        Categories: CategoryTable<Holding>
        Uncategorised: Holding
        Total: Money
    }

module Allocations =
    let schemaScript: string =
        let assembly = Assembly.GetExecutingAssembly()

        use stream =
            assembly.GetManifestResourceStream("SavingsTracker.Overview.Allocations.Schema.sql")
            |> Option.ofObj
            |> Option.defaultWith (fun () -> failwith "The Allocations schema resource is missing.")

        use reader = new IO.StreamReader(stream)
        reader.ReadToEnd()

    /// An amount in SEK from its minor units.
    let private sekOfMinor (minor: int64) : Money =
        match Money.parse SEK ((decimal minor / 100m).ToString(CultureInfo.InvariantCulture)) with
        | Ok money -> money
        | Error reason -> invalidOp reason

    /// Converts an amount to the 64-bit minor units that are stored.
    let private minorOf (amount: decimal) : int64 = int64 (amount * 100m)

    /// Boxes a SQL parameter, using DBNull for a null value so the result is never a null obj.
    let private boxed (input: 'a) : obj =
        match box input with
        | null -> (DBNull.Value :> obj)
        | value -> value

    /// The parameter @user, which names one user.
    let private userParameter (user: NormalizedName) : string * obj = "@user", boxed (NormalizedName.value user)

    /// The parameters @user and @account, which together name one account.
    let private accountParameters (accountId: AccountId) : (string * obj) list =
        [
            userParameter accountId.User
            "@account", boxed (NormalizedName.value accountId.Account)
        ]

    module private Row =
        let text name (row: Row) =
            match Map.tryFind name row with
            | Some(:? DBNull)
            | None -> failwithf "The result row has no %s value" name
            | Some value ->
                match Convert.ToString(value, CultureInfo.InvariantCulture) with
                | null -> failwithf "The %s column could not be read as text" name
                | text -> text

        let optionalText name (row: Row) =
            match Map.tryFind name row with
            | Some(:? DBNull)
            | None -> None
            | Some _ -> Some(text name row)

        let long name (row: Row) =
            match Map.tryFind name row with
            | Some(:? DBNull)
            | None -> failwithf "The result row has no %s value" name
            | Some value -> Convert.ToInt64(value, CultureInfo.InvariantCulture)

    /// The account a stored row belongs to.
    let private accountOf (row: Row) : AccountId =
        {
            User = NormalizedName.parse (Row.text "user_name" row) |> Result.defaultWith invalidOp
            Account = NormalizedName.parse (Row.text "account_name" row) |> Result.defaultWith invalidOp
        }

    /// The cash a transaction adds. Amounts are magnitudes, so the direction comes from the case.
    let private cashEffect (transaction: Transaction) =
        match transaction with
        | Buy(_, _, _, cost, _, _) -> -Money.value cost
        | Sell(_, _, _, proceeds, _, _) -> Money.value proceeds
        | Dividend(_, _, _, amount, tax, adrFee) ->
            Money.value amount - Money.value tax - Money.value adrFee
        | Deposit(_, amount) -> Money.value amount
        | LendingInterest(_, amount) -> -Money.value amount
        | InterestPayment(_, amount) -> Money.value amount
        | CapitalGainsTax(_, amount) -> -Money.value amount

    let private currencyOf (transaction: Transaction) =
        match transaction with
        | Buy(_, _, _, cost, _, _) -> Money.currency cost
        | Sell(_, _, _, proceeds, _, _) -> Money.currency proceeds
        | Dividend(_, _, _, amount, _, _) -> Money.currency amount
        | Deposit(_, amount) -> Money.currency amount
        | LendingInterest(_, amount) -> Money.currency amount
        | InterestPayment(_, amount) -> Money.currency amount
        | CapitalGainsTax(_, amount) -> Money.currency amount

    let private moneyOfMinor (minor: int64) (currency: Currency) : Money =
        match Money.parse currency ((decimal minor / 100m).ToString(CultureInfo.InvariantCulture)) with
        | Ok money -> money
        | Error reason -> invalidOp reason

    /// A converter into SEK with the latest exchange rates. The rates are read when the first amount
    /// is converted and reused for every later one, so one update reads them at most once.
    let private latestRates (database: Query) : Money -> Money =
        let rates = lazy (Rates.exchangeRates database SEK)
        fun amount -> rates.Value.Convert amount

    /// The SEK worth of an amount in minor units of the given currency, rounded half away from
    /// zero to two decimals. An amount in SEK is not converted.
    let private sekOf (convert: Money -> Money) (currency: Currency) (minor: int64) : int64 =
        match currency with
        | SEK -> minor
        | other -> convert (moneyOfMinor minor other) |> Money.value |> minorOf

    /// Stores an account's cash and its worth in SEK.
    let private saveCash
        (convert: Money -> Money)
        (database: Database)
        (accountId: AccountId)
        (currency: Currency)
        (minor: int64)
        : unit =
        database.execute (
            """insert into al_cash (user_name, account_name, amount, currency, value_sek)
               values (@user, @account, @amount, @currency, @worth)
               on conflict (user_name, account_name) do update set
                   amount = @amount, currency = @currency, value_sek = @worth""",
            accountParameters accountId
            @ [
                "@amount", boxed minor
                "@currency", boxed (Currency.code currency)
                "@worth", boxed (sekOf convert currency minor)
            ]
        )
        |> ignore

    /// The shares a transaction adds to or removes from a security, if it moves any.
    let private quantityEffect (transaction: Transaction) =
        match transaction with
        | Buy(isin, _, _, _, _, quantity) -> Some(isin, Quantity.value quantity)
        | Sell(isin, _, _, _, _, quantity) -> Some(isin, -Quantity.value quantity)
        | Dividend _
        | Deposit _
        | LendingInterest _
        | InterestPayment _
        | CapitalGainsTax _ -> None

    let private currencyOfText (text: string) =
        match Currency.parse text with
        | Ok value -> value
        | Error reason -> invalidOp reason

    /// Values one position from its shares and its security's price. A position with no shares or
    /// no price is worth nothing.
    let private revalue
        (convert: Money -> Money)
        (database: Database)
        (accountId: AccountId)
        (isin: string)
        : unit =
        let key = accountParameters accountId @ [ "@isin", boxed isin ]

        let owned =
            database.querySingle (
                "select owned from al_position where user_name = @user and account_name = @account and isin = @isin",
                key
            )
            |> Option.get
            |> Row.long "owned"

        let priced =
            database.querySingle ("select price, price_currency from al_security where isin = @isin", [ "@isin", boxed isin ])
            |> Option.bind (fun row ->
                Row.optionalText "price" row
                |> Option.map (fun price ->
                    Decimal.Parse(price, NumberStyles.Number, CultureInfo.InvariantCulture),
                    currencyOfText (Row.text "price_currency" row)))

        let worth =
            match priced with
            | Some(price, currency) ->
                sekOf convert currency (minorOf (Math.Round(decimal owned * price, 2, MidpointRounding.AwayFromZero)))
            | None -> 0L

        database.execute (
            "update al_position set value_sek = @worth where user_name = @user and account_name = @account and isin = @isin",
            key @ [ "@worth", boxed worth ]
        )
        |> ignore

    let private revalueEach convert (database: Database) (positions: (AccountId * string) list) : unit =
        positions |> List.iter (fun (accountId, isin) -> revalue convert database accountId isin)

    /// Adds the shares a transaction moves to the account's position, creating it when absent.
    let private moveShares (database: Database) (accountId: AccountId) (isin: Isin) (shares: int) =
        database.execute (
            """insert into al_position (user_name, account_name, isin, owned, value_sek)
               values (@user, @account, @isin, @owned, 0)
               on conflict (user_name, account_name, isin) do update set owned = owned + @owned""",
            accountParameters accountId @ [ "@isin", boxed (Isin.value isin); "@owned", boxed shares ]
        )
        |> ignore

    let updateSavings (database: Database) (written: TransactionsWritten) : unit =
        match written.Transactions with
        | [] -> ()
        | first :: _ ->
            let accountId = written.AccountId
            let currency = currencyOf first

            let stored =
                database.querySingle (
                    "select amount from al_cash where user_name = @user and account_name = @account",
                    accountParameters accountId
                )
                |> Option.map (Row.long "amount")
                |> Option.defaultValue 0L

            let delta = written.Transactions |> List.sumBy cashEffect

            let touched =
                written.Transactions
                |> List.choose quantityEffect

            for isin, shares in touched do
                moveShares database accountId isin shares

            let convert = latestRates database

            saveCash convert database accountId currency (stored + minorOf delta)

            touched
            |> List.map (fun (isin, _) -> accountId, Isin.value isin)
            |> revalueEach convert database

    let updateCurrent (database: Database) (update: CashUpdate) : unit =
        saveCash
            (latestRates database)
            database
            update.AccountId
            (Money.currency update.Cash)
            (minorOf (Money.value update.Cash))

    let updatePrice (database: Database) (update: PriceUpdated) : unit =
        let isin = Isin.value update.Isin

        database.execute (
            """insert into al_security (isin, price, price_currency) values (@isin, @price, @currency)
               on conflict (isin) do update set price = @price, price_currency = @currency""",
            [
                "@isin", boxed isin
                "@price", boxed ((Price.value update.Price).ToString(CultureInfo.InvariantCulture))
                "@currency", boxed (Currency.code update.Currency)
            ]
        )
        |> ignore

        database.query (
            "select user_name, account_name from al_position where isin = @isin order by user_name, account_name",
            [ "@isin", boxed isin ]
        )
        |> List.map (fun row -> accountOf row, isin)
        |> revalueEach (latestRates database) database

    /// The code a category is stored as.
    let private categoryCode (category: Category) : string =
        match category with
        | Cash -> "Cash"
        | Bonds -> "Bonds"
        | Stocks -> "Stocks"
        | Gold -> "Gold"
        | Cta -> "Cta"

    /// The category a stored code names; None for a missing or unknown code.
    let private categoryOfCode (code: string) : Category option =
        [ Cash; Bonds; Stocks; Gold; Cta ]
        |> List.map (fun category -> categoryCode category, category)
        |> Map.ofList
        |> Map.tryFind code

    let updateRates (database: Database) (_: ExchangeRatesRefreshed) : unit =
        let convert = latestRates database

        database.query (
            """select user_name, account_name, amount, currency from al_cash
               where currency <> 'SEK' order by user_name, account_name""",
            []
        )
        |> List.iter (fun row ->
            saveCash
                convert
                database
                (accountOf row)
                (currencyOfText (Row.text "currency" row))
                (Row.long "amount" row))

        database.query (
            """select p.user_name as user_name, p.account_name as account_name, p.isin as isin
               from al_position p join al_security s on s.isin = p.isin
               where s.price_currency <> 'SEK' order by p.user_name, p.account_name, p.isin""",
            []
        )
        |> List.map (fun row -> accountOf row, Row.text "isin" row)
        |> revalueEach convert database

    let updateCategory (database: Database) (categorised: SecurityCategorised) : unit =
        database.execute (
            """insert into al_security (isin, category) values (@isin, @category)
               on conflict (isin) do update set category = @category""",
            [
                "@isin", boxed (Isin.value categorised.Isin)
                "@category", boxed (categoryCode categorised.Category)
            ]
        )
        |> ignore

    let read (database: Query) (user: NormalizedName) : Allocation =
        let owner = [ userParameter user ]

        let cash =
            database.querySingle ("select coalesce(sum(value_sek), 0) as worth from al_cash where user_name = @user", owner)
            |> Option.get
            |> Row.long "worth"

        // A position whose security has no row or no category lands in the null group.
        let valued =
            database.query (
                """select s.category as category, sum(p.value_sek) as worth
                   from al_position p left join al_security s on s.isin = p.isin
                   where p.user_name = @user
                   group by s.category""",
                owner
            )
            |> List.map (fun row ->
                Row.optionalText "category" row |> Option.bind categoryOfCode, Row.long "worth" row)

        let worthOf (category: Category option) =
            valued |> List.filter (fun (found, _) -> found = category) |> List.sumBy snd

        let total = cash + (valued |> List.sumBy snd)
        // Every share is zero when nothing is held in total, so a zero total never divides.
        let holding minor =
            {
                Value = sekOfMinor minor
                Share = if total = 0L then 0m else decimal minor / decimal total
            }

        {
            Categories =
                CategoryTable.init (fun category ->
                    match category with
                    | Cash -> holding (cash + worthOf (Some Cash))
                    | other -> holding (worthOf (Some other)))
            Uncategorised = holding (worthOf None)
            Total = sekOfMinor total
        }
