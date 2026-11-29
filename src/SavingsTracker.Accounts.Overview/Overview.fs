namespace SavingsTracker.Accounts

open System
open System.Globalization
open System.Reflection
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings

type Security =
    {
        Isin: Isin
        Owned: Quantity
        TotalCost: Money
        TotalSold: Money
        Dividends: Money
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

type OverviewError = CurrencyMismatch of MoneyError

module Overview =
    let schemaScript: string =
        let assembly = Assembly.GetExecutingAssembly()

        use stream =
            assembly.GetManifestResourceStream("SavingsTracker.Accounts.Overview.Schema.sql")
            |> Option.ofObj
            |> Option.defaultWith (fun () -> failwith "The Overview schema resource is missing.")

        use reader = new IO.StreamReader(stream)
        reader.ReadToEnd()

    let private moneyOfMinor (minor: int) (currency: Currency) =
        match Money.parse currency (string (decimal minor / 100m)) with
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

    let private updateSecurities (database: Database) (name: string) (transactions: Transaction list) =
        transactions
        |> List.iter (fun transaction ->
            match securityEffect transaction with
            | None -> ()
            | Some(isin, owned, cost, sold, dividends) ->
                database.execute (
                    """insert into ov_security (account_id, isin, owned, total_cost, total_sold, dividends, currency)
                       values (@id, @isin, @owned, @cost, @sold, @dividends, @currency)
                       on conflict (account_id, isin) do update set
                           owned = owned + @owned,
                           total_cost = total_cost + @cost,
                           total_sold = total_sold + @sold,
                           dividends = dividends + @dividends""",
                    [
                        "@id", boxed name
                        "@isin", boxed (Isin.value isin)
                        "@owned", boxed owned
                        "@cost", boxed (int (cost * 100m))
                        "@sold", boxed (int (sold * 100m))
                        "@dividends", boxed (int (dividends * 100m))
                        "@currency", boxed (Currency.code (currencyOf transaction))
                    ]
                )
                |> ignore)

    let updateSavings
        (database: Database)
        (accountId: AccountId)
        (transactions: Transaction list)
        : Result<unit, OverviewError> =
        let name = accountName accountId
        let stored = cashRow database name

        let storedCurrency =
            stored
            |> Option.map (fun row ->
                match Currency.parse (Row.text "currency" row) with
                | Ok value -> value
                | Error reason -> invalidOp reason)

        let storedAmount = stored |> Option.map (Row.integer "amount") |> Option.defaultValue 0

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

        match storedCurrency |> Option.bind (fun _ -> mismatched) with
        | Some other -> Error(OverviewError.CurrencyMismatch(MoneyError.CurrencyMismatch(currentCurrency, other)))
        | None ->
            let delta = transactions |> List.sumBy cashEffect
            let total = storedAmount + int (delta * 100m)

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

            updateSecurities database name transactions

            Ok()

    /// The cash a stored account holds, read by the exact account_id text the row carries.
    let private cashOf (database: Query) (name: string) =
        match cashRow database name with
        | Some row ->
            let currency =
                match Currency.parse (Row.text "currency" row) with
                | Ok value -> value
                | Error reason -> invalidOp reason

            moneyOfMinor (Row.integer "amount" row) currency
        | None ->
            match Money.parse SEK "0" with
            | Ok money -> money
            | Error reason -> invalidOp reason

    /// The securities a stored account holds, read by the exact account_id text the row carries.
    let private securitiesOf (database: Query) (name: string) =
        database.query (
            """select isin, owned, total_cost, total_sold, dividends, currency
               from ov_security where account_id = @id order by isin""",
            [ "@id", boxed name ]
        )
            |> List.map (fun row ->
                let currency =
                    match Currency.parse (Row.text "currency" row) with
                    | Ok value -> value
                    | Error reason -> invalidOp reason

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
                    Owned = owned
                    TotalCost = moneyOfMinor (Row.integer "total_cost" row) currency
                    TotalSold = moneyOfMinor (Row.integer "total_sold" row) currency
                    Dividends = moneyOfMinor (Row.integer "dividends" row) currency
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
                "@amount", boxed (int (Money.value update.Cash * 100m))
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
