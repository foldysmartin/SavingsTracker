namespace SavingsTracker.Accounts

open System
open System.Globalization
open System.Reflection
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings
open SavingsTracker.Securities
open SavingsTracker.Rates

type Valuation =
    {
        InSecurityCurrency: Money
        InAccountCurrency: Money
    }

type Security =
    {
        Isin: Isin
        Name: string
        Owned: Quantity
        TotalCost: Money
        TotalSold: Money
        Dividends: Money
        CurrentValue: Valuation
    }

type SavingsAccount =
    {
        AccountId: AccountId
        Version: int
        Cash: Money
        Securities: Security list
    }

type CurrentAccount =
    {
        AccountId: AccountId
        Version: int
        Cash: Money
    }

type Account =
    | Current of CurrentAccount
    | Savings of SavingsAccount

/// The kind a stored account row carries. Internal: nothing outside the module reads it.
type internal AccountKind =
    | SavingsKind
    | CurrentKind

    member this.Text =
        match this with
        | SavingsKind -> "savings"
        | CurrentKind -> "current"

type OverviewError =
    | CurrencyMismatch of MoneyError
    | UnknownSecurity of Isin

module Overview =
    let schemaScript: string =
        let assembly = Assembly.GetExecutingAssembly()

        use stream =
            assembly.GetManifestResourceStream("SavingsTracker.Accounts.Overview.Schema.sql")
            |> Option.ofObj
            |> Option.defaultWith (fun () -> failwith "The Overview schema resource is missing.")

        use reader = new IO.StreamReader(stream)
        reader.ReadToEnd()

    /// Converts an amount to the 64-bit minor units that are stored.
    let private minorOf (amount: decimal) : int64 = int64 (amount * 100m)

    let private moneyOfMinor (minor: int64) (currency: Currency) =
        match Money.parse currency ((decimal minor / 100m).ToString(CultureInfo.InvariantCulture)) with
        | Ok money -> money
        | Error reason -> invalidOp reason

    /// The parameters @user and @account, which together name one account.
    let private accountParameters (accountId: AccountId) : (string * obj) list =
        [
            "@user", NormalizedName.value accountId.User :> obj
            "@account", NormalizedName.value accountId.Account :> obj
        ]

    /// Boxes a SQL parameter, using DBNull for a null value so the result is never a null obj.
    let private boxed (input: 'a) : obj =
        match box input with
        | null -> (DBNull.Value :> obj)
        | value -> value

    module private Row =
        let text name (row: Row) =
            match Map.tryFind name row with
            | Some(:? DBNull)
            | None -> failwithf "The result row has no %s value" name
            | Some value ->
                match Convert.ToString(value, CultureInfo.InvariantCulture) with
                | null -> failwithf "The %s column could not be read as text" name
                | text -> text

        let integer name (row: Row) =
            match Map.tryFind name row with
            | Some(:? DBNull)
            | None -> failwithf "The result row has no %s value" name
            | Some value -> Convert.ToInt32(value, CultureInfo.InvariantCulture)

        /// An integer column that can exceed 32 bits, as a position's value in minor units can.
        let long name (row: Row) =
            match Map.tryFind name row with
            | Some(:? DBNull)
            | None -> failwithf "The result row has no %s value" name
            | Some value -> Convert.ToInt64(value, CultureInfo.InvariantCulture)

        let optionalText name (row: Row) =
            match Map.tryFind name row with
            | Some(:? DBNull)
            | None -> None
            | Some _ -> Some(text name row)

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

    /// The share and money effect a transaction has on its security, if it has one at all.
    let private securityEffect (transaction: Transaction) =
        match transaction with
        | Buy(isin, _, _, cost, _, quantity) -> Some(isin, Quantity.value quantity, Money.value cost, 0m, 0m)
        | Sell(isin, _, _, proceeds, _, quantity) ->
            Some(isin, -Quantity.value quantity, 0m, Money.value proceeds, 0m)
        | Dividend(isin, _, _, amount, tax, adrFee) ->
            Some(isin, 0, 0m, 0m, Money.value amount - Money.value tax - Money.value adrFee)
        | Deposit _
        | LendingInterest _
        | InterestPayment _
        | CapitalGainsTax _ -> None

    /// The price columns a stored security fills; all null when it has no quote.
    let private quoteParameters (quote: Quote) : (string * obj) list =
        match quote with
        | Priced(price, currency, _) ->
            [
                "@price", boxed ((Price.value price).ToString(CultureInfo.InvariantCulture))
                "@priceCurrency", boxed (Currency.code currency)
            ]
        | Unquoted -> [ for column in [ "@price"; "@priceCurrency" ] -> column, (DBNull.Value :> obj) ]

    let private currencyOfText (text: string) =
        match Currency.parse text with
        | Ok value -> value
        | Error reason -> invalidOp reason

    /// Values one position from its stored shares and price, converting into the account currency
    /// when the price is in another one. A position with no shares or no price is worth nothing in
    /// both currencies.
    let private revalue
        (convert: Currency -> Money -> Money)
        (database: Database)
        (accountId: AccountId)
        (isin: Isin)
        : unit =
        let key = accountParameters accountId @ [ "@isin", boxed (Isin.value isin) ]

        let position =
            database.querySingle (
                """select owned, price, price_currency, currency from ov_security
                   where user_name = @user and account_name = @account and isin = @isin""",
                key
            )
            |> Option.get

        let owned = Row.integer "owned" position
        let accountCurrency = currencyOfText (Row.text "currency" position)

        let worth =
            match Row.optionalText "price" position with
            | Some price ->
                let unit = Decimal.Parse(price, NumberStyles.Number, CultureInfo.InvariantCulture)
                Math.Round(decimal owned * unit, 2, MidpointRounding.AwayFromZero)
            | None -> 0m

        let converted =
            match Row.optionalText "price_currency" position |> Option.map currencyOfText with
            | Some priced when priced <> accountCurrency ->
                convert accountCurrency (moneyOfMinor (minorOf worth) priced) |> Money.value
            | _ -> worth

        database.execute (
            """update ov_security set value_security = @valueSecurity, value_account = @valueAccount
               where user_name = @user and account_name = @account and isin = @isin""",
            key
            @ [
                "@valueSecurity", boxed (minorOf worth)
                "@valueAccount", boxed (minorOf converted)
            ]
        )
        |> ignore

    /// A converter with the latest rates into the account currency. The rates for a target currency
    /// are read when the first amount is converted into it and reused for every later one, so one
    /// update reads them at most once per currency.
    let private latestRates (database: Database) : Currency -> Money -> Money =
        let rates = CurrencyTable.init (fun currency -> lazy (Rates.exchangeRates database currency))
        fun accountCurrency amount -> (CurrencyTable.get accountCurrency rates).Value.Convert amount

    let private revalueEach convert (database: Database) (positions: (AccountId * Isin) list) : unit =
        positions |> List.iter (fun (accountId, isin) -> revalue convert database accountId isin)

    let private updateSecurities
        (database: Database)
        (accountId: AccountId)
        (stored: Map<Isin, SavingsTracker.Securities.Security>)
        (transactions: Transaction list)
        =
        transactions
        |> List.iter (fun transaction ->
            match securityEffect transaction with
            | None -> ()
            | Some(isin, owned, cost, sold, dividends) ->
                let security = stored.[isin]

                database.execute (
                    """insert into ov_security
                           (user_name, account_name, isin, owned, total_cost, total_sold, dividends, currency,
                            name, price, price_currency, value_security, value_account)
                       values (@user, @account, @isin, @owned, @cost, @sold, @dividends, @currency,
                               @name, @price, @priceCurrency, 0, 0)
                       on conflict (user_name, account_name, isin) do update set
                           owned = owned + @owned,
                           total_cost = total_cost + @cost,
                           total_sold = total_sold + @sold,
                           dividends = dividends + @dividends,
                           name = @name,
                           price = @price,
                           price_currency = @priceCurrency""",
                    accountParameters accountId
                    @ [
                        "@isin", boxed (Isin.value isin)
                        "@owned", boxed owned
                        "@cost", boxed (minorOf cost)
                        "@sold", boxed (minorOf sold)
                        "@dividends", boxed (minorOf dividends)
                        "@currency", boxed (Currency.code (currencyOf transaction))
                        "@name", boxed security.Name
                    ]
                    @ quoteParameters security.Quote
                )
                |> ignore)

    /// Stores the version of the message being applied, in the unit of work that applies it.
    let private saveVersion (database: Database) (accountId: AccountId) (version: int) : unit =
        database.execute (
            """insert into ov_version (user_name, account_name, version) values (@user, @account, @version)
               on conflict (user_name, account_name) do update set version = @version""",
            accountParameters accountId @ [ "@version", boxed version ]
        )
        |> ignore

    let updateSavings
        (database: Database)
        (written: TransactionsWritten)
        : Result<unit, OverviewError> =
        let accountId = written.AccountId
        let transactions = written.Transactions

        let stored =
            database.querySingle (
                "select amount, currency from ov_cash where user_name = @user and account_name = @account",
                accountParameters accountId
            )

        let named =
            transactions
            |> List.choose (securityEffect >> Option.map (fun (isin, _, _, _, _) -> isin))

        let securities = Securities.readMany database named
        let unknown = named |> List.tryFind (fun isin -> not (securities.ContainsKey isin))

        let storedAmount = stored |> Option.map (Row.long "amount") |> Option.defaultValue 0L

        let currentCurrency =
            stored
            |> Option.map (Row.text "currency" >> currencyOfText)
            |> Option.orElse (transactions |> List.tryHead |> Option.map currencyOf)
            |> Option.defaultValue SEK

        let mismatched =
            transactions
            |> List.map currencyOf
            |> List.tryFind (fun currency -> currency <> currentCurrency)

        match mismatched, unknown with
        | Some other, _ -> Error(OverviewError.CurrencyMismatch(MoneyError.CurrencyMismatch(currentCurrency, other)))
        | None, Some isin -> Error(OverviewError.UnknownSecurity isin)
        | None, None ->
            let delta = transactions |> List.sumBy cashEffect
            let total = storedAmount + minorOf delta

            database.execute (
                """insert into ov_cash (user_name, account_name, kind, amount, currency)
                   values (@user, @account, @kind, @amount, @currency)
                   on conflict (user_name, account_name) do update set amount = @amount""",
                accountParameters accountId
                @ [
                    "@kind", boxed AccountKind.SavingsKind.Text
                    "@amount", boxed total
                    "@currency", boxed (Currency.code currentCurrency)
                ]
            )
            |> ignore

            saveVersion database accountId written.Version
            updateSecurities database accountId securities transactions

            named
            |> List.map (fun isin -> accountId, isin)
            |> revalueEach (latestRates database) database

            Ok()

    let updatePrice (database: Database) (update: PriceUpdated) : unit =
        let key = [ "@isin", boxed (Isin.value update.Isin) ]

        database.execute (
            """update ov_security set price = @price, price_currency = @priceCurrency
               where isin = @isin""",
            key @ quoteParameters (Priced(update.Price, update.Currency, update.PricedOn))
        )
        |> ignore

        database.query (
            "select user_name, account_name from ov_security where isin = @isin order by user_name, account_name",
            key
        )
        |> List.map (fun row -> accountOf row, update.Isin)
        |> revalueEach (latestRates database) database

    let updateRates (database: Database) (_: ExchangeRatesRefreshed) : unit =
        database.query (
            """select user_name, account_name, isin from ov_security
               where price_currency <> currency order by user_name, account_name, isin""",
            []
        )
        |> List.map (fun row ->
            let isin =
                match Isin.parse (Row.text "isin" row) with
                | Ok value -> value
                | Error reason -> invalidOp reason

            accountOf row, isin)
        |> revalueEach (latestRates database) database

    /// The securities an account has traded.
    let private securitiesOf (database: Query) (accountId: AccountId) =
        database.query (
            """select isin, name, owned, total_cost, total_sold, dividends, currency,
                      price_currency, value_security, value_account
               from ov_security where user_name = @user and account_name = @account order by isin""",
            accountParameters accountId
        )
            |> List.map (fun row ->
                let currency = currencyOfText (Row.text "currency" row)

                // Without a price the security has no currency of its own.
                let securityCurrency =
                    Row.optionalText "price_currency" row
                    |> Option.map currencyOfText
                    |> Option.defaultValue currency

                let isin =
                    match Isin.parse (Row.text "isin" row) with
                    | Ok value -> value
                    | Error reason -> invalidOp reason

                let owned =
                    match Quantity.parse (string (Row.integer "owned" row)) with
                    | Ok value -> value
                    | Error reason -> invalidOp reason

                {
                    Isin = isin
                    Name = Row.text "name" row
                    Owned = owned
                    TotalCost = moneyOfMinor (Row.long "total_cost" row) currency
                    TotalSold = moneyOfMinor (Row.long "total_sold" row) currency
                    Dividends = moneyOfMinor (Row.long "dividends" row) currency
                    CurrentValue =
                        {
                            InSecurityCurrency = moneyOfMinor (Row.long "value_security" row) securityCurrency
                            InAccountCurrency = moneyOfMinor (Row.long "value_account" row) currency
                        }
                })

    /// Reads the kind a stored account row carries, defaulting to savings when absent.
    let private kindOf (row: Row) =
        match Row.text "kind" row with
        | "current" -> AccountKind.CurrentKind
        | _ -> AccountKind.SavingsKind

    let private registerAs (kind: AccountKind) (database: Database) (accountId: AccountId) (currency: Currency) (version: int) : Result<unit, OverviewError> =
        database.execute (
            """insert into ov_cash (user_name, account_name, kind, amount, currency)
               values (@user, @account, @kind, 0, @currency)
               on conflict (user_name, account_name) do update set kind = @kind""",
            accountParameters accountId
            @ [
                "@kind", boxed kind.Text
                "@currency", boxed (Currency.code currency)
            ]
        )
        |> ignore

        saveVersion database accountId version
        Ok()

    let registerSavingsAccount
        (database: Database)
        (created: SavingsAccountCreated)
        : Result<unit, OverviewError> =
        registerAs AccountKind.SavingsKind database created.AccountId created.Currency created.Version

    let registerCurrentAccount
        (database: Database)
        (created: SavingsTracker.Accounts.CurrentAccountCreated)
        : Result<unit, OverviewError> =
        registerAs AccountKind.CurrentKind database created.AccountId created.Currency created.Version

    let updateCurrent
        (database: Database)
        (update: SavingsTracker.Accounts.CashUpdate)
        : Result<unit, OverviewError> =
        database.execute (
            """insert into ov_cash (user_name, account_name, kind, amount, currency)
               values (@user, @account, @kind, @amount, @currency)
               on conflict (user_name, account_name) do update set amount = @amount""",
            accountParameters update.AccountId
            @ [
                "@kind", boxed AccountKind.CurrentKind.Text
                "@amount", boxed (minorOf (Money.value update.Cash))
                "@currency", boxed (Currency.code (Money.currency update.Cash))
            ]
        )
        |> ignore

        saveVersion database update.AccountId update.Version
        Ok()

    /// Builds the account a stored cash row belongs to.
    let private readRow (database: Query) (row: Row) : Account =
        let accountId = accountOf row
        let cash = moneyOfMinor (Row.long "amount" row) (currencyOfText (Row.text "currency" row))
        let version = Row.integer "version" row

        match kindOf row with
        | AccountKind.CurrentKind -> Account.Current { AccountId = accountId; Version = version; Cash = cash }
        | AccountKind.SavingsKind ->
            Account.Savings { AccountId = accountId; Version = version; Cash = cash; Securities = securitiesOf database accountId }

    /// Every account with its cash and version, the columns readRow reads.
    let private selectAccounts =
        """select c.user_name as user_name, c.account_name as account_name, c.kind as kind, c.amount as amount,
                  c.currency as currency, coalesce(v.version, 1) as version
           from ov_cash c
           left join ov_version v on v.user_name = c.user_name and v.account_name = c.account_name"""

    let read (database: Query) (accountId: AccountId) : Account option =
        database.querySingle (
            selectAccounts + " where c.user_name = @user and c.account_name = @account",
            accountParameters accountId
        )
        |> Option.map (readRow database)

    let list (database: Query) (user: NormalizedName) : Account list =
        database.query (
            selectAccounts + " where c.user_name = @user order by c.account_name",
            [ "@user", boxed (NormalizedName.value user) ]
        )
        |> List.map (readRow database)
