namespace SavingsTracker.Broker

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

type TransactionError =
    | Duplicates of Transaction list
    | VersionConflict of expected: int * actual: int
    | CurrencyMismatch of MoneyError

type TransactionOutbound = BrokerId * Transaction list -> unit

module private Units =
    let moneyToMinor (money: Money) = int (Money.value money * 100m)

    let moneyOfMinor (minor: int) (currency: Currency) =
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
        Amount: int
        Currency: Currency
        Fee: int option
        Tax: int option
        AdrFee: int option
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
        | Deposit(date, amount) ->
            {
                Kind = "Deposit"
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
        | LendingInterest(date, amount) ->
            {
                Kind = "LendingInterest"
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

    let toTransaction (row: StoredRow) : Transaction =
        let amount = Units.moneyOfMinor row.Amount row.Currency
        let price = row.UnitPrice |> Option.map Units.price |> Option.defaultValue (Units.price "0")
        let fee = row.Fee |> Option.map (fun minor -> Units.moneyOfMinor minor row.Currency)
        let tax = row.Tax |> Option.map (fun minor -> Units.moneyOfMinor minor row.Currency)
        let adrFee = row.AdrFee |> Option.map (fun minor -> Units.moneyOfMinor minor row.Currency)
        let zero = Units.moneyOfMinor 0 row.Currency
        let shares = row.Quantity |> Option.map Units.quantity |> Option.defaultValue (Units.quantity 0)

        match row.Kind with
        | "Buy" -> Buy(Units.isin row.Isin, row.Date, price, amount, fee, shares)
        | "Sell" -> Sell(Units.isin row.Isin, row.Date, price, amount, fee, shares)
        | "Dividend" ->
            Dividend(Units.isin row.Isin, row.Date, shares, amount, Option.defaultValue zero tax, Option.defaultValue zero adrFee)
        | "Deposit" -> Deposit(row.Date, amount)
        | "LendingInterest" -> LendingInterest(row.Date, amount)
        | other -> invalidOp (sprintf "Unknown stored transaction kind: %s" other)

module private Row =
    let private find (name: string) (row: Row) =
        row |> List.tryFind (fun (field, _) -> field = name)

    let required (name: string) (row: Row) : obj =
        match find name row with
        | Some(_, value) -> value
        | None -> failwithf "The result row has no %s column" name

    let integer name row =
        match required name row with
        | :? DBNull -> failwithf "The %s column is null" name
        | value -> Convert.ToInt32(value, CultureInfo.InvariantCulture)

    let text name row =
        match required name row with
        | :? DBNull -> failwithf "The %s column is null" name
        | value ->
            match Convert.ToString(value, CultureInfo.InvariantCulture) with
            | null -> failwithf "The %s column could not be read as text" name
            | text -> text

    let optionalText name row =
        match find name row with
        | Some(_, :? DBNull)
        | None -> None
        | Some(_, _) -> Some(text name row)

    let optionalInteger name row =
        match find name row with
        | Some(_, :? DBNull)
        | None -> None
        | Some(_, value) -> Some(Convert.ToInt32(value, CultureInfo.InvariantCulture))

module Transactions =
    let schemaScript: string =
        let assembly = Assembly.GetExecutingAssembly()

        use stream =
            assembly.GetManifestResourceStream("SavingsTracker.Broker.Transactions.Schema.sql")
            |> Option.ofObj
            |> Option.defaultWith (fun () -> failwith "The Transactions schema resource is missing.")

        use reader = new IO.StreamReader(stream)
        reader.ReadToEnd()

    let private brokerName (BrokerId.Broker name) = name

    /// Boxes a value for a SQL parameter. The result is non-null because every caller passes a
    /// value the database can store.
    let private value (input: 'a) : obj =
        match box input with
        | null -> (DBNull.Value :> obj)
        | boxed -> boxed

    let private readVersion (database: Database) (brokerId: BrokerId) =
        database.query (
            "select version from tx_broker where broker_id = @id",
            [ "@id", value (brokerName brokerId) ]
        )
        |> List.tryHead
        |> Option.map (Row.integer "version")
        |> Option.defaultValue 0

    let private advanceVersion (database: Database) (brokerId: BrokerId) expected next =
        database.execute (
            "update tx_broker set version = @next where broker_id = @id and version = @expected",
            [
                "@next", value next
                "@id", value (brokerName brokerId)
                "@expected", value expected
            ]
        )

    let private initialiseVersion (database: Database) (brokerId: BrokerId) =
        database.execute (
            "insert into tx_broker (broker_id, version) values (@id, 0)",
            [ "@id", value (brokerName brokerId) ]
        )
        |> ignore

    let private optional (input: int option) : obj =
        match input with
        | Some number -> value number
        | None -> (DBNull.Value :> obj)

    let private optionalText (input: string option) : obj =
        match input with
        | Some text -> value text
        | None -> (DBNull.Value :> obj)

    let private insert (database: Database) (brokerId: BrokerId) version (row: StoredRow) =
        database.execute (
            """insert into tx_transaction
                   (broker_id, occurred_on, kind, isin, quantity, unit_price, amount, currency, fee, tax, adr_fee, version)
               values (@broker, @date, @kind, @isin, @quantity, @price, @amount, @currency, @fee, @tax, @adr, @version)""",
            [
                "@broker", value (brokerName brokerId)
                "@date", value (Units.dateText row.Date)
                "@kind", value row.Kind
                "@isin", value row.Isin
                "@quantity", optional row.Quantity
                "@price", optionalText row.UnitPrice
                "@amount", value row.Amount
                "@currency", value (Units.currencyText row.Currency)
                "@fee", optional row.Fee
                "@tax", optional row.Tax
                "@adr", optional row.AdrFee
                "@version", value version
            ]
        )

    let apply
        (outbound: TransactionOutbound)
        (database: Database)
        (brokerId: BrokerId)
        (transactions: Transaction list)
        : Result<int, TransactionError> =
        let observed = readVersion database brokerId

        if observed = 0 then
            initialiseVersion database brokerId

        let rec write version written rejected remaining =
            match remaining with
            | [] -> version, List.rev written, List.rev rejected
            | transaction :: rest ->
                try
                    insert database brokerId version (StoredRow.ofTransaction transaction) |> ignore
                    write (version + 1) (transaction :: written) rejected rest
                with
                | :? Microsoft.Data.Sqlite.SqliteException as error when error.SqliteErrorCode = 19 ->
                    write version written (transaction :: rejected) rest

        let nextVersion, written, rejected = write (observed + 1) [] [] transactions
        let finalVersion = nextVersion - 1

        if not (List.isEmpty rejected) then
            Error(Duplicates rejected)
        elif advanceVersion database brokerId observed finalVersion = 0 then
            Error(VersionConflict(observed, readVersion database brokerId))
        else
            if not (List.isEmpty written) then
                outbound (brokerId, written)

            Ok(List.length written)

    let read (database: Database) (brokerId: BrokerId) : int * Transaction list =
        let rows =
            database.query (
                """select kind, isin, occurred_on, quantity, unit_price, amount, currency, fee, tax, adr_fee
                   from tx_transaction where broker_id = @id order by id""",
                [ "@id", value (brokerName brokerId) ]
            )
            |> List.map (fun row ->
                {
                    Kind = Row.text "kind" row
                    Isin = Row.text "isin" row
                    Date = Units.date (Row.text "occurred_on" row)
                    Quantity = Row.optionalInteger "quantity" row
                    UnitPrice = Row.optionalText "unit_price" row
                    Amount = Row.integer "amount" row
                    Currency = Units.currency (Row.text "currency" row)
                    Fee = Row.optionalInteger "fee" row
                    Tax = Row.optionalInteger "tax" row
                    AdrFee = Row.optionalInteger "adr_fee" row
                })

        readVersion database brokerId, rows |> List.map StoredRow.toTransaction
