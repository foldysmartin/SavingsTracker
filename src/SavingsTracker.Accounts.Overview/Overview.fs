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
        Cash: Money
        Securities: Security list
    }

type CurrentAccount =
    {
        AccountId: AccountId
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
    | ExchangeRate of ExchangeRateError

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

    let private accountName (accountId: AccountId) = AccountId.value accountId

    /// Boxes a SQL parameter, using DBNull for a null value so the result is never a null obj.
    let private boxed (input: 'a) : obj =
        match box input with
        | null -> (DBNull.Value :> obj)
        | value -> value

    module private Row =
        let private find name (row: Row) =
            row |> List.tryFind (fun (field, _) -> field = name)

        let text name row =
            match find name row with
            | Some(_, :? DBNull)
            | None -> failwithf "The result row has no %s value" name
            | Some(_, value) ->
                match Convert.ToString(value, CultureInfo.InvariantCulture) with
                | null -> failwithf "The %s column could not be read as text" name
                | text -> text

        let integer name row =
            match find name row with
            | Some(_, :? DBNull)
            | None -> failwithf "The result row has no %s value" name
            | Some(_, value) -> Convert.ToInt32(value, CultureInfo.InvariantCulture)

        /// An integer column that can exceed 32 bits, as a position's value in minor units can.
        let long name row =
            match find name row with
            | Some(_, :? DBNull)
            | None -> failwithf "The result row has no %s value" name
            | Some(_, value) -> Convert.ToInt64(value, CultureInfo.InvariantCulture)

        let optionalText name row =
            match find name row with
            | Some(_, :? DBNull)
            | None -> None
            | Some _ -> Some(text name row)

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

    let private cashRow (database: Query) (name: string) =
        database.query (
            "select amount, currency from ov_cash where account_id = @id",
            [ "@id", boxed name ]
        )
        |> List.tryHead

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
        | Priced(price, currency, pricedOn) ->
            [
                "@price", boxed ((Price.value price).ToString(CultureInfo.InvariantCulture))
                "@priceCurrency", boxed (Currency.code currency)
                "@pricedOn", boxed (pricedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            ]
        | Unquoted -> [ for column in [ "@price"; "@priceCurrency"; "@pricedOn" ] -> column, (DBNull.Value :> obj) ]

    let private currencyOfText (text: string) =
        match Currency.parse text with
        | Ok value -> value
        | Error reason -> invalidOp reason

    /// Values one position from its stored shares and price, converting into the account currency
    /// when the price is in another one. A position with no shares or no price is worth nothing in
    /// both currencies and needs no rate.
    let private revalue
        (convert: Currency -> Money -> Result<Money, ExchangeRateError>)
        (database: Database)
        (name: string)
        (isin: Isin)
        : Result<unit, OverviewError> =
        let key = [ "@id", boxed name; "@isin", boxed (Isin.value isin) ]

        let position =
            database.query (
                """select owned, price, price_currency, currency from ov_security
                   where account_id = @id and isin = @isin""",
                key
            )
            |> List.exactlyOne

        let owned = Row.integer "owned" position
        let accountCurrency = currencyOfText (Row.text "currency" position)

        let worth =
            match Row.optionalText "price" position with
            | Some price when owned > 0 ->
                let unit = Decimal.Parse(price, NumberStyles.Number, CultureInfo.InvariantCulture)
                Math.Round(decimal owned * unit, 2, MidpointRounding.AwayFromZero)
            | _ -> 0m

        let toAccount =
            match Row.optionalText "price_currency" position |> Option.map currencyOfText with
            | Some priced when priced <> accountCurrency && worth <> 0m ->
                convert accountCurrency (moneyOfMinor (minorOf worth) priced)
                |> Result.map Money.value
                |> Result.mapError OverviewError.ExchangeRate
            | _ -> Ok worth

        toAccount
        |> Result.map (fun converted ->
            database.execute (
                """update ov_security set value_security = @valueSecurity, value_account = @valueAccount
                   where account_id = @id and isin = @isin""",
                key
                @ [
                    "@valueSecurity", boxed (minorOf worth)
                    "@valueAccount", boxed (minorOf converted)
                ]
            )
            |> ignore)

    /// A converter with the latest stored rates into the account currency. The rates for a target
    /// currency are read when the first amount is converted into it and reused for every later
    /// one, so one update reads them at most once per currency and an update that converts
    /// nothing needs no stored rates.
    let private storedRates (database: Database) : Currency -> Money -> Result<Money, ExchangeRateError> =
        let read = System.Collections.Generic.Dictionary<Currency, Result<ExchangeRates, ExchangeRateError>>()

        fun accountCurrency amount ->
            let rates =
                match read.TryGetValue accountCurrency with
                | true, found -> found
                | _ ->
                    let fresh = Rates.exchangeRates database accountCurrency
                    read.[accountCurrency] <- fresh
                    fresh

            rates |> Result.bind (fun converter -> converter.Convert amount)

    /// Values each position in turn, stopping at the first that cannot be valued.
    let private revalueEach convert (database: Database) (positions: (string * Isin) list) =
        positions
        |> List.fold
            (fun valued (name, isin) -> valued |> Result.bind (fun () -> revalue convert database name isin))
            (Ok())

    let private updateSecurities
        (database: Database)
        (name: string)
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
                           (account_id, isin, owned, total_cost, total_sold, dividends, currency,
                            name, price, price_currency, priced_on, value_security, value_account)
                       values (@id, @isin, @owned, @cost, @sold, @dividends, @currency,
                               @name, @price, @priceCurrency, @pricedOn, 0, 0)
                       on conflict (account_id, isin) do update set
                           owned = owned + @owned,
                           total_cost = total_cost + @cost,
                           total_sold = total_sold + @sold,
                           dividends = dividends + @dividends,
                           name = @name,
                           price = @price,
                           price_currency = @priceCurrency,
                           priced_on = @pricedOn""",
                    [
                        "@id", boxed name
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

    let updateSavings
        (database: Database)
        (accountId: AccountId)
        (transactions: Transaction list)
        : Result<unit, OverviewError> =
        let name = accountName accountId
        let stored = cashRow database name

        let named =
            transactions
            |> List.choose (securityEffect >> Option.map (fun (isin, _, _, _, _) -> isin))
            |> List.distinct

        let securities = Securities.readMany database named
        let unknown = named |> List.tryFind (fun isin -> not (securities.ContainsKey isin))

        let storedCurrency =
            stored
            |> Option.map (fun row ->
                match Currency.parse (Row.text "currency" row) with
                | Ok value -> value
                | Error reason -> invalidOp reason)

        let storedAmount = stored |> Option.map (Row.long "amount") |> Option.defaultValue 0L

        let currentCurrency =
            match storedCurrency with
            | Some currency -> currency
            | None ->
                match transactions |> List.tryHead with
                | Some transaction -> currencyOf transaction
                | None ->
                    match Currency.parse (Currency.code Currency.SEK) with
                    | Ok value -> value
                    | Error reason -> invalidOp reason

        let mismatched =
            transactions
            |> List.map currencyOf
            |> List.filter (fun currency -> currency <> currentCurrency)
            |> List.tryHead

        match storedCurrency |> Option.bind (fun _ -> mismatched), unknown with
        | Some other, _ -> Error(OverviewError.CurrencyMismatch(MoneyError.CurrencyMismatch(currentCurrency, other)))
        | None, Some isin -> Error(OverviewError.UnknownSecurity isin)
        | None, None ->
            let delta = transactions |> List.sumBy cashEffect
            let total = storedAmount + minorOf delta

            database.execute (
                """insert into ov_cash (account_id, kind, amount, currency) values (@id, @kind, @amount, @currency)
                   on conflict (account_id) do update set amount = @amount""",
                [
                    "@id", boxed name
                    "@kind", boxed AccountKind.SavingsKind.Text
                    "@amount", boxed total
                    "@currency", boxed (Currency.code currentCurrency)
                ]
            )
            |> ignore

            updateSecurities database name securities transactions
            named
            |> List.map (fun isin -> name, isin)
            |> revalueEach (storedRates database) database

    let updatePrice (database: Database) (update: PriceUpdated) : Result<unit, OverviewError> =
        let key = [ "@isin", boxed (Isin.value update.Isin) ]

        database.execute (
            """update ov_security set price = @price, price_currency = @priceCurrency, priced_on = @pricedOn
               where isin = @isin""",
            key @ quoteParameters (Priced(update.Price, update.Currency, update.PricedOn))
        )
        |> ignore

        database.query ("select account_id from ov_security where isin = @isin order by account_id", key)
        |> List.map (fun row -> Row.text "account_id" row, update.Isin)
        |> revalueEach (storedRates database) database

    let updateRates (database: Database) (rates: ExchangeRatesRefreshed) : Result<unit, OverviewError> =
        let convert (accountCurrency: Currency) (amount: Money) =
            (CurrencyTable.get accountCurrency rates.Rates).Convert amount

        database.query (
            """select account_id, isin from ov_security
               where price_currency <> currency order by account_id, isin""",
            []
        )
        |> List.map (fun row ->
            let isin =
                match Isin.parse (Row.text "isin" row) with
                | Ok value -> value
                | Error reason -> invalidOp reason

            Row.text "account_id" row, isin)
        |> revalueEach convert database

    /// The cash a stored account holds, read by the exact account_id text the row carries.
    let private cashOf (database: Query) (name: string) =
        match cashRow database name with
        | Some row ->
            let currency =
                match Currency.parse (Row.text "currency" row) with
                | Ok value -> value
                | Error reason -> invalidOp reason

            moneyOfMinor (Row.long "amount" row) currency
        | None ->
            match Money.parse SEK "0" with
            | Ok money -> money
            | Error reason -> invalidOp reason

    /// The securities a stored account holds, read by the exact account_id text the row carries.
    let private securitiesOf (database: Query) (name: string) =
        database.query (
            """select isin, name, owned, total_cost, total_sold, dividends, currency,
                      price_currency, value_security, value_account
               from ov_security where account_id = @id order by isin""",
            [ "@id", boxed name ]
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

    let private registerAs (kind: AccountKind) (database: Database) (accountId: AccountId) (currency: Currency) : Result<unit, OverviewError> =
        database.execute (
            """insert into ov_cash (account_id, kind, amount, currency) values (@id, @kind, 0, @currency)
               on conflict (account_id) do update set kind = @kind""",
            [
                "@id", boxed (accountName accountId)
                "@kind", boxed kind.Text
                "@currency", boxed (Currency.code currency)
            ]
        )
        |> ignore

        Ok()

    let registerSavingsAccount
        (database: Database)
        (accountId: AccountId)
        (currency: Currency)
        : Result<unit, OverviewError> =
        registerAs AccountKind.SavingsKind database accountId currency

    let registerCurrentAccount
        (database: Database)
        (accountId: AccountId)
        (currency: Currency)
        : Result<unit, OverviewError> =
        registerAs AccountKind.CurrentKind database accountId currency

    let updateCurrent
        (database: Database)
        (update: SavingsTracker.Accounts.CashUpdate)
        : Result<unit, OverviewError> =
        database.execute (
            """insert into ov_cash (account_id, kind, amount, currency) values (@id, @kind, @amount, @currency)
               on conflict (account_id) do update set amount = @amount""",
            [
                "@id", boxed (accountName update.AccountId)
                "@kind", boxed AccountKind.CurrentKind.Text
                "@amount", boxed (minorOf (Money.value update.Cash))
                "@currency", boxed (Currency.code (Money.currency update.Cash))
            ]
        )
        |> ignore

        Ok()

    /// Builds the account the stored row names, or None when no cash row exists.
    let private readRow (database: Query) (row: Row) : Account option =
        match AccountId.parse (Row.text "account_id" row) with
        | Error _ -> None
        | Ok accountId ->
            let name = accountName accountId
            let cash = cashOf database name

            match kindOf row with
            | AccountKind.CurrentKind -> Some(Account.Current { AccountId = accountId; Cash = cash })
            | AccountKind.SavingsKind ->
                Some(Account.Savings { AccountId = accountId; Cash = cash; Securities = securitiesOf database name })

    let read (database: Query) (accountId: AccountId) : Account option =
        let name = accountName accountId

        database.query ("select account_id, kind from ov_cash where account_id = @id", [ "@id", boxed name ])
        |> List.tryHead
        |> Option.bind (readRow database)

    /// Lists the accounts that have activity. Every row is read by the account_id text it stores and
    /// reported under that text's normalized form, so a row written under a non-canonical spelling
    /// is reported as the account it names rather than as a second account.
    let list (database: Query) : Account list =
        database.query ("select distinct account_id, kind from ov_cash order by account_id", [])
        |> List.choose (readRow database)
