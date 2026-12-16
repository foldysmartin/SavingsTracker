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

type AllocationError = ExchangeRate of ExchangeRateError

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

        let optionalText name row =
            match find name row with
            | Some(_, :? DBNull)
            | None -> None
            | Some _ -> Some(text name row)

        let long name row =
            match find name row with
            | Some(_, :? DBNull)
            | None -> failwithf "The result row has no %s value" name
            | Some(_, value) -> Convert.ToInt64(value, CultureInfo.InvariantCulture)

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

    /// A converter into SEK with the latest stored exchange rates. The rates are read when the
    /// first amount is converted and reused for every later one, so one update reads them at most
    /// once and an update that converts nothing needs no stored rates.
    let private storedRates (database: Query) : Money -> Result<Money, ExchangeRateError> =
        let rates = lazy (Rates.exchangeRates database SEK)
        fun amount -> rates.Value |> Result.bind (fun converter -> converter.Convert amount)

    /// The SEK worth of an amount in minor units of the given currency, rounded half away from
    /// zero to two decimals. An amount in SEK needs no rate.
    let private sekOf
        (convert: Money -> Result<Money, ExchangeRateError>)
        (currency: Currency)
        (minor: int64)
        : Result<int64, AllocationError> =
        match currency with
        | SEK -> Ok minor
        | other ->
            convert (moneyOfMinor minor other)
            |> Result.map (fun converted -> minorOf (Math.Round(Money.value converted, 2, MidpointRounding.AwayFromZero)))
            |> Result.mapError ExchangeRate

    /// Stores an account's cash and its worth in SEK.
    let private saveCash
        (convert: Money -> Result<Money, ExchangeRateError>)
        (database: Database)
        (name: string)
        (currency: Currency)
        (minor: int64)
        =
        sekOf convert currency minor
        |> Result.map (fun worth ->
            database.execute (
                """insert into al_cash (account_id, amount, currency, value_sek)
                   values (@id, @amount, @currency, @worth)
                   on conflict (account_id) do update set
                       amount = @amount, currency = @currency, value_sek = @worth""",
                [
                    "@id", boxed name
                    "@amount", boxed minor
                    "@currency", boxed (Currency.code currency)
                    "@worth", boxed worth
                ]
            )
            |> ignore)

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
    /// no price is worth nothing and needs no rate.
    let private revalue
        (convert: Money -> Result<Money, ExchangeRateError>)
        (database: Database)
        (name: string)
        (isin: string)
        : Result<unit, AllocationError> =
        let key = [ "@id", boxed name; "@isin", boxed isin ]

        let owned =
            database.query ("select owned from al_position where account_id = @id and isin = @isin", key)
            |> List.exactlyOne
            |> Row.long "owned"

        let priced =
            database.query ("select price, price_currency from al_security where isin = @isin", [ "@isin", boxed isin ])
            |> List.tryHead
            |> Option.bind (fun row ->
                Row.optionalText "price" row
                |> Option.map (fun price ->
                    Decimal.Parse(price, NumberStyles.Number, CultureInfo.InvariantCulture),
                    currencyOfText (Row.text "price_currency" row)))

        let worth =
            match priced with
            | Some(price, currency) when owned > 0L ->
                sekOf convert currency (minorOf (Math.Round(decimal owned * price, 2, MidpointRounding.AwayFromZero)))
            | _ -> Ok 0L

        worth
        |> Result.map (fun minor ->
            database.execute (
                "update al_position set value_sek = @worth where account_id = @id and isin = @isin",
                key @ [ "@worth", boxed minor ]
            )
            |> ignore)

    /// Values each position in turn, stopping at the first that cannot be valued.
    let private revalueEach convert (database: Database) (positions: (string * string) list) =
        positions
        |> List.fold
            (fun valued (name, isin) -> valued |> Result.bind (fun () -> revalue convert database name isin))
            (Ok())

    /// Adds the shares a transaction moves to the account's position, creating it when absent.
    let private moveShares (database: Database) (name: string) (isin: Isin) (shares: int) =
        database.execute (
            """insert into al_position (account_id, isin, owned, value_sek) values (@id, @isin, @owned, 0)
               on conflict (account_id, isin) do update set owned = owned + @owned""",
            [ "@id", boxed name; "@isin", boxed (Isin.value isin); "@owned", boxed shares ]
        )
        |> ignore

    let updateSavings (database: Database) (written: TransactionsWritten) : Result<unit, AllocationError> =
        match written.Transactions with
        | [] -> Ok()
        | first :: _ ->
            let name = AccountId.value written.AccountId
            let currency = currencyOf first

            let stored =
                database.query ("select amount from al_cash where account_id = @id", [ "@id", boxed name ])
                |> List.tryHead
                |> Option.map (Row.long "amount")
                |> Option.defaultValue 0L

            let delta = written.Transactions |> List.sumBy cashEffect

            let touched =
                written.Transactions
                |> List.choose quantityEffect

            for isin, shares in touched do
                moveShares database name isin shares

            let convert = storedRates database

            saveCash convert database name currency (stored + minorOf delta)
            |> Result.bind (fun () ->
                touched
                |> List.map (fun (isin, _) -> name, Isin.value isin)
                |> List.distinct
                |> revalueEach convert database)

    let updateCurrent (database: Database) (update: CashUpdate) : Result<unit, AllocationError> =
        saveCash
            (storedRates database)
            database
            (AccountId.value update.AccountId)
            (Money.currency update.Cash)
            (minorOf (Money.value update.Cash))

    let updatePrice (database: Database) (update: PriceUpdated) : Result<unit, AllocationError> =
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

        database.query ("select account_id from al_position where isin = @isin order by account_id", [ "@isin", boxed isin ])
        |> List.map (fun row -> Row.text "account_id" row, isin)
        |> revalueEach (storedRates database) database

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
        [ Cash; Bonds; Stocks; Gold; Cta ] |> List.tryFind (fun category -> categoryCode category = code)

    let updateRates (database: Database) (rates: ExchangeRatesRefreshed) : Result<unit, AllocationError> =
        let convert (amount: Money) = (CurrencyTable.get SEK rates.Rates).Convert amount

        let cash =
            database.query ("select account_id, amount, currency from al_cash where currency <> 'SEK' order by account_id", [])
            |> List.fold
                (fun valued row ->
                    valued
                    |> Result.bind (fun () ->
                        saveCash
                            convert
                            database
                            (Row.text "account_id" row)
                            (currencyOfText (Row.text "currency" row))
                            (Row.long "amount" row)))
                (Ok())

        cash
        |> Result.bind (fun () ->
            database.query (
                """select p.account_id as account_id, p.isin as isin
                   from al_position p join al_security s on s.isin = p.isin
                   where s.price_currency <> 'SEK' order by p.account_id, p.isin""",
                []
            )
            |> List.map (fun row -> Row.text "account_id" row, Row.text "isin" row)
            |> revalueEach convert database)

    let updateCategory (database: Database) (categorised: SecurityCategorised) : Result<unit, AllocationError> =
        database.execute (
            """insert into al_security (isin, category) values (@isin, @category)
               on conflict (isin) do update set category = @category""",
            [
                "@isin", boxed (Isin.value categorised.Isin)
                "@category", boxed (categoryCode categorised.Category)
            ]
        )
        |> ignore

        Ok()

    let read (database: Query) : Allocation =
        let cash =
            database.query ("select coalesce(sum(value_sek), 0) as worth from al_cash", [])
            |> List.exactlyOne
            |> Row.long "worth"

        // A position whose security has no row or no category lands in the null group.
        let valued =
            database.query (
                """select s.category as category, sum(p.value_sek) as worth
                   from al_position p left join al_security s on s.isin = p.isin
                   group by s.category""",
                []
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
