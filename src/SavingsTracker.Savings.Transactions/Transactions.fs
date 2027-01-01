namespace SavingsTracker.Savings

open System
open System.Globalization
open System.Reflection
open SavingsTracker.Shared
open SavingsTracker.Persistence

type Transaction =
    | Buy of
        isin: Isin *
        date: DateOnly *
        price: Price *
        cost: Money *
        fee: Money option *
        quantity: Quantity
    | Sell of
        isin: Isin *
        date: DateOnly *
        price: Price *
        proceeds: Money *
        fee: Money option *
        quantity: Quantity
    | Dividend of
        isin: Isin *
        date: DateOnly *
        quantity: Quantity *
        amount: Money *
        tax: Money *
        adrFee: Money
    | Deposit of date: DateOnly * amount: Money
    | LendingInterest of date: DateOnly * amount: Money
    | InterestPayment of date: DateOnly * amount: Money
    | CapitalGainsTax of date: DateOnly * amount: Money

type TransactionError =
    | Duplicates of Transaction list
    | VersionConflict of expected: int * actual: int
    | CurrencyMismatch of MoneyError
    | Oversell of isin: Isin * owned: Quantity * shortfall: int
    | UnknownAccount of AccountId
    | UnknownSecurity of Isin
    | MessageNotStored of DatabaseError

type SavingsAccountCreated = { AccountId: AccountId; Currency: Currency; Version: int }

type CreateError =
    | AlreadyExists of AccountId
    | MessageNotStored of DatabaseError

type TransactionsWritten = { AccountId: AccountId; Transactions: Transaction list; Version: int }

module private Units =
    let moneyToMinor (money: Money) = int64 (Money.value money * 100m)

    let moneyOfMinor (minor: int64) (currency: Currency) =
        match Money.parse currency (string (decimal minor / 100m)) with
        | Ok money -> money
        | Error reason -> invalidOp reason

    /// Prices are stored as text so no precision is lost between the source and a stored row.
    let priceText (price: Price) =
        (Price.value price).ToString(CultureInfo.InvariantCulture)

    let price (text: string) =
        match Price.parse text with
        | Ok price -> price
        | Error reason -> invalidOp reason

    let dateText (date: DateOnly) = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)

    let date (text: string) = DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture)

    let currencyText (currency: Currency) = Currency.code currency

    let currency (text: string) =
        match Currency.parse text with
        | Ok value -> value
        | Error reason -> invalidOp reason

    let quantity (count: int) =
        match Quantity.parse (string count) with
        | Ok value -> value
        | Error reason -> invalidOp reason

    let isin (text: string) =
        match Isin.parse text with
        | Ok value -> value
        | Error reason -> invalidOp reason

/// A transaction flattened to the shape of the tx_transaction row.
type private StoredRow =
    {
        Kind: string
        Isin: string
        Date: DateOnly
        Quantity: int option
        UnitPrice: string option
        Amount: int64
        Currency: Currency
        Fee: int64 option
        Tax: int64 option
        AdrFee: int64 option
    }

module private StoredRow =
    let ofTransaction (transaction: Transaction) : StoredRow =
        let sellLike kind isin date price amount fee quantity =
            {
                Kind = kind
                Isin = Isin.value isin
                Date = date
                Quantity = Some(Quantity.value quantity)
                UnitPrice = Some(Units.priceText price)
                Amount = Units.moneyToMinor amount
                Currency = Money.currency amount
                Fee = fee |> Option.map Units.moneyToMinor
                Tax = None
                AdrFee = None
            }

        // Cash-only kinds share the Deposit row shape: the amount and currency carry the value and
        // every security column stays empty.
        let cashOnly kind date amount =
            {
                Kind = kind
                Isin = ""
                Date = date
                Quantity = None
                UnitPrice = None
                Amount = Units.moneyToMinor amount
                Currency = Money.currency amount
                Fee = None
                Tax = None
                AdrFee = None
            }

        match transaction with
        | Buy(isin, date, price, cost, fee, quantity) ->
            sellLike "Buy" isin date price cost fee quantity
        | Sell(isin, date, price, proceeds, fee, quantity) ->
            sellLike "Sell" isin date price proceeds fee quantity
        | Dividend(isin, date, quantity, amount, tax, adrFee) ->
            {
                Kind = "Dividend"
                Isin = Isin.value isin
                Date = date
                Quantity = Some(Quantity.value quantity)
                UnitPrice = None
                Amount = Units.moneyToMinor amount
                Currency = Money.currency amount
                Fee = None
                Tax = Some(Units.moneyToMinor tax)
                AdrFee = Some(Units.moneyToMinor adrFee)
            }
        | Deposit(date, amount) -> cashOnly "Deposit" date amount
        | LendingInterest(date, amount) -> cashOnly "LendingInterest" date amount
        | InterestPayment(date, amount) -> cashOnly "InterestPayment" date amount
        | CapitalGainsTax(date, amount) -> cashOnly "CapitalGainsTax" date amount

    let toTransaction (row: StoredRow) : Transaction =
        let amount = Units.moneyOfMinor row.Amount row.Currency
        let price = row.UnitPrice |> Option.map Units.price |> Option.defaultValue (Units.price "0")
        let fee = row.Fee |> Option.map (fun minor -> Units.moneyOfMinor minor row.Currency)
        let tax = row.Tax |> Option.map (fun minor -> Units.moneyOfMinor minor row.Currency)
        let adrFee = row.AdrFee |> Option.map (fun minor -> Units.moneyOfMinor minor row.Currency)
        let zero = Units.moneyOfMinor 0L row.Currency
        let shares = row.Quantity |> Option.map Units.quantity |> Option.defaultValue (Units.quantity 0)

        match row.Kind with
        | "Buy" -> Buy(Units.isin row.Isin, row.Date, price, amount, fee, shares)
        | "Sell" -> Sell(Units.isin row.Isin, row.Date, price, amount, fee, shares)
        | "Dividend" ->
            Dividend(Units.isin row.Isin, row.Date, shares, amount, Option.defaultValue zero tax, Option.defaultValue zero adrFee)
        | "Deposit" -> Deposit(row.Date, amount)
        | "LendingInterest" -> LendingInterest(row.Date, amount)
        | "InterestPayment" -> InterestPayment(row.Date, amount)
        | "CapitalGainsTax" -> CapitalGainsTax(row.Date, amount)
        | other -> invalidOp (sprintf "Unknown stored transaction kind: %s" other)

module private Row =
    let required (name: string) (row: Row) : obj =
        match Map.tryFind name row with
        | Some value -> value
        | None -> failwithf "The result row has no %s column" name

    let integer name (row: Row) =
        match required name row with
        | :? DBNull -> failwithf "The %s column is null" name
        | value -> Convert.ToInt32(value, CultureInfo.InvariantCulture)

    let text name (row: Row) =
        match required name row with
        | :? DBNull -> failwithf "The %s column is null" name
        | value ->
            match Convert.ToString(value, CultureInfo.InvariantCulture) with
            | null -> failwithf "The %s column could not be read as text" name
            | text -> text

    let optionalText name (row: Row) =
        match Map.tryFind name row with
        | Some(:? DBNull)
        | None -> None
        | Some _ -> Some(text name row)

    /// An integer column read at 64 bits, as money in minor units needs.
    let long name (row: Row) =
        match required name row with
        | :? DBNull -> failwithf "The %s column is null" name
        | value -> Convert.ToInt64(value, CultureInfo.InvariantCulture)

    let optionalLong name (row: Row) =
        match Map.tryFind name row with
        | Some(:? DBNull)
        | None -> None
        | Some value -> Some(Convert.ToInt64(value, CultureInfo.InvariantCulture))

    let optionalInteger name (row: Row) =
        match Map.tryFind name row with
        | Some(:? DBNull)
        | None -> None
        | Some value -> Some(Convert.ToInt32(value, CultureInfo.InvariantCulture))

module Transactions =
    let schemaScript: string =
        let assembly = Assembly.GetExecutingAssembly()

        use stream =
            assembly.GetManifestResourceStream("SavingsTracker.Savings.Transactions.Schema.sql")
            |> Option.ofObj
            |> Option.defaultWith (fun () -> failwith "The Transactions schema resource is missing.")

        use reader = new IO.StreamReader(stream)
        reader.ReadToEnd()

    /// The parameters @user and @account, which together name one account.
    let private accountParameters (accountId: AccountId) : (string * obj) list =
        [
            "@user", NormalizedName.value accountId.User :> obj
            "@account", NormalizedName.value accountId.Account :> obj
        ]

    /// Boxes a value for a SQL parameter. The result is non-null because every caller passes a
    /// value the database can store.
    let private value (input: 'a) : obj =
        match box input with
        | null -> (DBNull.Value :> obj)
        | boxed -> boxed

    /// The version an account is at is the highest version stamped on one of its rows; zero
    /// when it has none, because versions are stamped contiguously from one.
    let private readVersion (database: Query) (accountId: AccountId) =
        database.querySingle (
            "select coalesce(max(version), 0) as version from tx_transaction where user_name = @user and account_name = @account",
            accountParameters accountId
        )
        |> Option.map (Row.integer "version")
        |> Option.defaultValue 0

    /// Classifies a unique-index failure. When the row's natural key is already stored the
    /// insert failed as a duplicate; otherwise it collided on the account's version, meaning
    /// another writer advanced the account past the version this apply started from.
    let private existsWithNaturalKey (database: Database) (accountId: AccountId) (row: StoredRow) =
        database.querySingle (
            """select id from tx_transaction
               where user_name = @user and account_name = @account
                 and occurred_on = @date and kind = @kind and isin = @isin""",
            accountParameters accountId
            @ [
                "@date", value (Units.dateText row.Date)
                "@kind", value row.Kind
                "@isin", value row.Isin
            ]
        )
        |> Option.isSome

    let private optional (input: int option) : obj =
        match input with
        | Some number -> value number
        | None -> (DBNull.Value :> obj)

    let private optionalMinor (input: int64 option) : obj =
        match input with
        | Some number -> value number
        | None -> (DBNull.Value :> obj)

    let private optionalText (input: string option) : obj =
        match input with
        | Some text -> value text
        | None -> (DBNull.Value :> obj)

    let private insert (database: Database) (accountId: AccountId) version (row: StoredRow) =
        database.execute (
            """insert into tx_transaction
                   (user_name, account_name, occurred_on, kind, isin, quantity, unit_price, amount, currency, fee, tax, adr_fee, version)
               values (@user, @account, @date, @kind, @isin, @quantity, @price, @amount, @currency, @fee, @tax, @adr, @version)""",
            accountParameters accountId
            @ [
                "@date", value (Units.dateText row.Date)
                "@kind", value row.Kind
                "@isin", value row.Isin
                "@quantity", optional row.Quantity
                "@price", optionalText row.UnitPrice
                "@amount", value row.Amount
                "@currency", value (Units.currencyText row.Currency)
                "@fee", optionalMinor row.Fee
                "@tax", optionalMinor row.Tax
                "@adr", optionalMinor row.AdrFee
                "@version", value version
            ]
        )

    /// The kind marker of the row that brings an account into existence.
    [<Literal>]
    let private CreationKind = "AccountCreated"

    /// The version the creation row occupies, which is the version of a new account.
    let private creationVersion = 1

    /// The currency on the account's creation row, which every transaction of the account must use.
    /// None when the account was never created, so nothing may be written to it.
    let private accountCurrency (database: Query) (accountId: AccountId) : Currency option =
        database.querySingle (
            "select currency from tx_transaction where user_name = @user and account_name = @account and kind = @kind",
            accountParameters accountId @ [ "@kind", value CreationKind ]
        )
        |> Option.map (Row.text "currency" >> Units.currency)

    let create
        (send: Database -> SavingsAccountCreated -> Result<unit, DatabaseError>)
        (database: Database)
        (accountId: AccountId)
        (currency: Currency)
        : Result<unit, CreateError> =
        if (accountCurrency database accountId).IsSome then
            Error(CreateError.AlreadyExists accountId)
        else
            database.execute (
                """insert into tx_transaction
                       (user_name, account_name, occurred_on, kind, isin, quantity, unit_price, amount, currency, fee, tax, adr_fee, version)
                   values (@user, @account, @date, @kind, '', null, null, 0, @currency, null, null, null, @version)""",
                accountParameters accountId
                @ [
                    "@date", value (Units.dateText (DateOnly.FromDateTime DateTime.Today))
                    "@kind", value CreationKind
                    "@currency", value (Currency.code currency)
                    "@version", value creationVersion
                ]
            )
            |> ignore

            match send database { AccountId = accountId; Currency = currency; Version = creationVersion } with
            | Ok() -> Ok()
            | Error error -> Error(CreateError.MessageNotStored error)

    let private applyCreated
        (send: Database -> TransactionsWritten -> Result<unit, DatabaseError>)
        (database: Database)
        (accountId: AccountId)
        (transactions: Transaction list)
        : Result<int, TransactionError> =
        let observed = readVersion database accountId

        // Shares held per security before this write, derived from this module's own rows so the
        // guard needs no other module's tables. A sell may only take what the accountroker owns, so the
        // position can never go negative; buys earlier in the same batch count for later sells in
        // that batch.
        let positions =
            database.query (
                """select isin, sum(case kind when 'Buy' then quantity when 'Sell' then -quantity else 0 end) as owned
                   from tx_transaction where user_name = @user and account_name = @account group by isin""",
                accountParameters accountId
            )
            |> List.map (fun row -> Row.text "isin" row, Row.integer "owned" row)
            |> Map.ofList

        /// The share change a transaction makes to its security, if it has one.
        let shareEffect transaction =
            match transaction with
            | Buy(isin, _, _, _, _, quantity) -> Some(isin, Quantity.value quantity)
            | Sell(isin, _, _, _, _, quantity) -> Some(isin, -Quantity.value quantity)
            | _ -> None

        let rec write position version written rejected remaining =
            match remaining with
            | [] -> Ok(List.rev written, List.rev rejected)
            | transaction :: rest ->
                let advanced =
                    match shareEffect transaction with
                    | None -> Ok position
                    | Some(isin, change) ->
                        let owned = position |> Map.tryFind (Isin.value isin) |> Option.defaultValue 0
                        let left = owned + change

                        if left < 0 then
                            Error(Oversell(isin, Units.quantity owned, -left))
                        else
                            Ok(position |> Map.add (Isin.value isin) left)

                match advanced with
                | Error oversell -> Error oversell
                | Ok advanced ->
                    try
                        insert database accountId version (StoredRow.ofTransaction transaction) |> ignore
                        write advanced (version + 1) (transaction :: written) rejected rest
                    with
                    | :? Microsoft.Data.Sqlite.SqliteException as error when error.SqliteErrorCode = 19 ->
                        if existsWithNaturalKey database accountId (StoredRow.ofTransaction transaction) then
                            // A duplicate changes nothing, so the position is unchanged too.
                            write position version written (transaction :: rejected) rest
                        else
                            // The account already has a row with this version, so another writer
                            // advanced the account between this apply's read and its insert.
                            Error(VersionConflict(observed, readVersion database accountId))

        match write positions (observed + 1) [] [] transactions with
        | Ok(written, rejected) ->
            if List.isEmpty rejected then
                if List.isEmpty written then
                    Ok 0
                else
                    // Each written transaction took the next version.
                    let version = observed + List.length written

                    match send database { AccountId = accountId; Transactions = written; Version = version } with
                    | Ok() -> Ok(List.length written)
                    | Error error -> Error(TransactionError.MessageNotStored error)
            else
                Error(TransactionError.Duplicates rejected)
        | Error conflict -> Error conflict

    /// Every amount of money a transaction carries: its own amount first, then any fee or tax.
    let private moneyIn (transaction: Transaction) : Money list =
        match transaction with
        | Buy(_, _, _, amount, fee, _)
        | Sell(_, _, _, amount, fee, _) -> amount :: Option.toList fee
        | Dividend(_, _, _, amount, tax, adrFee) -> [ amount; tax; adrFee ]
        | Deposit(_, amount)
        | LendingInterest(_, amount)
        | InterestPayment(_, amount)
        | CapitalGainsTax(_, amount) -> [ amount ]

    /// The first currency a transaction uses that is not the one the account holds, if any. A stored
    /// row has one currency, so a fee or tax in another one could not be read back as it was.
    let private firstOtherCurrency (held: Currency) (transactions: Transaction list) : Currency option =
        transactions
        |> List.collect moneyIn
        |> List.map Money.currency
        |> List.tryFind (fun currency -> currency <> held)

    /// The first security a buy, sell or dividend names that is not stored, if any.
    let private firstUnknownSecurity (database: Query) (transactions: Transaction list) : Isin option =
        transactions
        |> List.choose (function
            | Buy(isin, _, _, _, _, _)
            | Sell(isin, _, _, _, _, _)
            | Dividend(isin, _, _, _, _, _) -> Some isin
            | Deposit _
            | LendingInterest _
            | InterestPayment _
            | CapitalGainsTax _ -> None)
        |> List.tryFind (fun isin -> SavingsTracker.Securities.Securities.read database isin |> Option.isNone)

    let apply
        (send: Database -> TransactionsWritten -> Result<unit, DatabaseError>)
        (database: Database)
        (accountId: AccountId)
        (transactions: Transaction list)
        : Result<int, TransactionError> =
        match accountCurrency database accountId with
        | None -> Error(TransactionError.UnknownAccount accountId)
        | Some held ->
            match firstOtherCurrency held transactions, firstUnknownSecurity database transactions with
            | Some other, _ -> Error(TransactionError.CurrencyMismatch(MoneyError.CurrencyMismatch(held, other)))
            | None, Some isin -> Error(TransactionError.UnknownSecurity isin)
            | None, None -> applyCreated send database accountId transactions

    let read (database: Query) (accountId: AccountId) : int * Transaction list =
        let rows =
            database.query (
                """select kind, isin, occurred_on, quantity, unit_price, amount, currency, fee, tax, adr_fee
                   from tx_transaction
                   where user_name = @user and account_name = @account and kind <> @creation
                   order by id""",
                accountParameters accountId @ [ "@creation", value CreationKind ]
            )
            |> List.map (fun row ->
                {
                    Kind = Row.text "kind" row
                    Isin = Row.text "isin" row
                    Date = Units.date (Row.text "occurred_on" row)
                    Quantity = Row.optionalInteger "quantity" row
                    UnitPrice = Row.optionalText "unit_price" row
                    Amount = Row.long "amount" row
                    Currency = Units.currency (Row.text "currency" row)
                    Fee = Row.optionalLong "fee" row
                    Tax = Row.optionalLong "tax" row
                    AdrFee = Row.optionalLong "adr_fee" row
                })

        readVersion database accountId, rows |> List.map StoredRow.toTransaction
