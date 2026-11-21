namespace SavingsTracker.Broker

open System
open System.Globalization
open System.Reflection
open SavingsTracker.Shared
open SavingsTracker.Persistence

type Security =
    {
        Isin: Isin
        Owned: Quantity
        TotalCost: Money
        TotalSold: Money
        Dividends: Money
    }

type Broker =
    {
        Broker: BrokerId
        Cash: Money
        Securities: Security list
    }

type OverviewError = CurrencyMismatch of MoneyError

module Overview =
    let schemaScript: string =
        let assembly = Assembly.GetExecutingAssembly()

        use stream =
            assembly.GetManifestResourceStream("SavingsTracker.Broker.Overview.Schema.sql")
            |> Option.ofObj
            |> Option.defaultWith (fun () -> failwith "The Overview schema resource is missing.")

        use reader = new IO.StreamReader(stream)
        reader.ReadToEnd()

    let private moneyOfMinor (minor: int) (currency: Currency) =
        match Money.parse currency (string (decimal minor / 100m)) with
        | Ok money -> money
        | Error reason -> invalidOp reason

    let private brokerName (BrokerId.Broker name) = name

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
    let private cashEffect (transaction: SavingsTracker.Broker.Transaction) =
        match transaction with
        | Buy(_, _, _, cost, _, _) -> -Money.value cost
        | Sell(_, _, _, proceeds, _, _) -> Money.value proceeds
        | Dividend(_, _, _, amount, tax, adrFee) ->
            Money.value amount - Money.value tax - Money.value adrFee
        | Deposit(_, amount) -> Money.value amount
        | LendingInterest(_, amount) -> -Money.value amount

    let private currencyOf (transaction: SavingsTracker.Broker.Transaction) =
        match transaction with
        | Buy(_, _, _, cost, _, _) -> Money.currency cost
        | Sell(_, _, _, proceeds, _, _) -> Money.currency proceeds
        | Dividend(_, _, _, amount, _, _) -> Money.currency amount
        | Deposit(_, amount) -> Money.currency amount
        | LendingInterest(_, amount) -> Money.currency amount

    let private cashRow (database: Database) (name: string) =
        database.query (
            "select amount, currency from ov_cash where broker_id = @id",
            [ "@id", boxed name ]
        )
        |> List.tryHead

    let update
        (database: Database)
        (brokerId: BrokerId)
        (transactions: SavingsTracker.Broker.Transaction list)
        : Result<unit, OverviewError> =
        let name = brokerName brokerId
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
                """insert into ov_cash (broker_id, amount, currency) values (@id, @amount, @currency)
                   on conflict (broker_id) do update set amount = @amount""",
                [
                    "@id", boxed name
                    "@amount", boxed total
                    "@currency", boxed (Currency.code currentCurrency)
                ]
            )
            |> ignore

            Ok()

    let read (database: Database) (brokerId: BrokerId) : Broker =
        let name = brokerName brokerId

        let cash =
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

        let securities =
            database.query (
                """select isin, owned, total_cost, total_sold, dividends, currency
                   from ov_security where broker_id = @id order by isin""",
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

        { Broker = brokerId; Cash = cash; Securities = securities }
