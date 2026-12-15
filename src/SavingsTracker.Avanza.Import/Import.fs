namespace SavingsTracker.Avanza.Import

open System
open System.Globalization
open SavingsTracker.Securities
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings
open SavingsTracker.Messaging
open SavingsTracker.Rates

type ParseError = { Line: int; Reason: string }

type ImportError =
    | ParseFailed of ParseError list
    | UnattachableAdr of isin: Isin * date: DateOnly
    | RedemptionDisagreement of isin: Isin * date: DateOnly * field: string
    | CurrencyMismatch of MoneyError
    | Oversell of isin: Isin * owned: Quantity * shortfall: int
    | VersionConflict of expected: int * actual: int
    | DuplicatesRemained
    | Storage of string
    | UnresolvedSecurity of isin: Isin * reason: SecurityError
    | ExchangeRate of ExchangeRateError

/// One row of the export with every column located by header name.
type private Row =
    {
        Line: int
        Date: string
        Kind: string
        Quantity: string
        Price: string
        Amount: string
        Currency: string
        Fee: string
        Isin: string
    }

module private Csv =
    let private requiredHeaders =
        [
            "Datum"
            "Typ av transaktion"
            "Antal"
            "Kurs"
            "Belopp"
            "Transaktionsvaluta"
            "Courtage"
            "ISIN"
        ]

    let private splitLines (text: string) =
        text.Replace("\r\n", "\n").Replace('\r', '\n').Split '\n'
        |> Array.toList
        |> List.mapi (fun index line -> index + 1, line)

    let private stripBom (text: string) =
        if text.Length > 0 && text.[0] = '﻿' then text.Substring 1 else text

    let private split (line: string) = line.Split ';'

    let private field (header: Map<string, int>) (fields: string array) (name: string) =
        match Map.tryFind name header with
        | Some index when index < fields.Length -> fields.[index].Trim()
        | _ -> ""

    type Parsed =
        {
            Header: Map<string, int>
            Rows: Row list
            /// The lines whose fields did not number as many as the header names.
            ShortLines: int list
        }

    /// Splits the export into a header map and the data rows it can address.
    let read (text: string) : Result<Parsed, ParseError list> =
        let lines =
            splitLines (stripBom text)
            |> List.filter (fun (_, line) -> not (String.IsNullOrWhiteSpace line))

        match lines with
        | [] -> Ok { Header = Map.empty; Rows = []; ShortLines = [] }
        | (_, headerLine) :: dataLines ->
            let header =
                split headerLine
                |> Array.mapi (fun index name -> name.Trim(), index)
                |> Map.ofArray

            let missing =
                requiredHeaders
                |> List.filter (fun name -> not (Map.containsKey name header))

            if not (List.isEmpty missing) then
                Error [
                    {
                        Line = 1
                        Reason = sprintf "missing required column(s): %s" (String.Join(", ", missing))
                    }
                ]
            else
                let rows, shortLines =
                    dataLines
                    |> List.fold
                        (fun (rows, shortLines) (line, fields) ->
                            let values = split fields

                            if values.Length < header.Count then
                                rows, line :: shortLines
                            else
                                let row = {
                                    Line = line
                                    Date = field header values "Datum"
                                    Kind = field header values "Typ av transaktion"
                                    Quantity = field header values "Antal"
                                    Price = field header values "Kurs"
                                    Amount = field header values "Belopp"
                                    Currency = field header values "Transaktionsvaluta"
                                    Fee = field header values "Courtage"
                                    Isin = field header values "ISIN"
                                }

                                row :: rows, shortLines)
                        ([], [])

                Ok { Header = header; Rows = List.rev rows; ShortLines = List.rev shortLines }

module private Convert =
    let private magnitude (text: string) : Result<decimal, string> =
        let normalised = text.Replace(",", ".")

        match
            Decimal.TryParse(
                normalised,
                NumberStyles.AllowLeadingSign ||| NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture
            )
        with
        | true, value -> Ok(abs value)
        | false, _ -> Error(sprintf "not a number: %s" text)

    let quantity (row: Row) : Result<Quantity, string> =
        if String.IsNullOrWhiteSpace row.Quantity then
            Quantity.parse "0"
        else
            magnitude row.Quantity
            |> Result.bind (fun value -> Quantity.parse (string value))

    let price (row: Row) : Result<Price, string> =
        if String.IsNullOrWhiteSpace row.Price then
            Price.parse "0"
        else
            magnitude row.Price |> Result.bind (Price.parse << string)

    let money (value: string) (currency: Currency) : Result<Money, string> =
        if String.IsNullOrWhiteSpace value then
            Money.parse currency "0"
        else
            magnitude value |> Result.bind (Money.parse currency << string)

    /// A blank courtage is no fee at all, so the option stays meaningful downstream.
    let optionalMoney (value: string) (currency: Currency) : Result<Money option, string> =
        if String.IsNullOrWhiteSpace value then
            Ok None
        else
            magnitude value |> Result.bind (Money.parse currency << string) |> Result.map Some

    let currency (row: Row) : Result<Currency, string> = Currency.parse row.Currency

    let date (row: Row) : Result<DateOnly, string> =
        match DateOnly.TryParseExact(row.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None) with
        | true, value -> Ok value
        | false, _ -> Error(sprintf "not a date (yyyy-MM-dd): %s" row.Date)

/// The domain kind a row contributes to, which is also the group it belongs to.
type private Kind =
    | BuyKind
    | SellKind
    | DividendKind
    | DepositKind
    | LendingInterestKind

/// A row after conversion, before rows sharing a trading event are merged.
type private ParsedRow =
    {
        Line: int
        Date: DateOnly
        Kind: Kind
        Isin: Isin option
        /// The export's own type name, which stays meaningful inside a merged dividend group.
        Source: string
        Quantity: Quantity
        Price: Price
        Amount: Money
        Fee: Money option
        /// Which fields the row actually carried, because a redemption row is often half filled
        /// and its partner carries the other half.
        Present: Set<Field>
    }

and Field =
    | QuantityField
    | PriceField
    | AmountField
    | FeeField

module private Parse =
    /// A redemption's two rows split the columns between them, so a blank currency is filled
    /// from the other row of the same redemption before anything is converted.
    let private withPartnerCurrency (rows: Row list) =
        let currencyFor (row: Row) =
            if not (String.IsNullOrWhiteSpace row.Currency) then
                row.Currency
            else
                rows
                |> List.filter (fun other -> other.Kind = row.Kind && other.Date = row.Date && other.Isin = row.Isin)
                |> List.map (fun other -> other.Currency)
                |> List.tryFind (fun candidate -> not (String.IsNullOrWhiteSpace candidate))
                |> Option.defaultValue row.Currency

        rows |> List.map (fun row -> { row with Currency = currencyFor row })

    let private kindOf (row: Row) =
        match row.Kind with
        | "Köp" -> Ok BuyKind
        | "Sälj" -> Ok SellKind
        | "Inlösen" -> Ok SellKind
        | "Utdelning" | "Utländsk källskatt" | "ADR-avgift" -> Ok DividendKind
        | "Insättning" -> Ok DepositKind
        | "Utlåningsränta" -> Ok LendingInterestKind
        | other -> Error(sprintf "unknown transaction type: %s" other)

    let private build (row: Row) : Result<ParsedRow, ParseError> =
        let fail reason = Error { Line = row.Line; Reason = reason }

        let problems (result: Result<'a, string>) =
            match result with
            | Ok value -> Ok value
            | Error reason -> Error { Line = row.Line; Reason = reason }

        match problems (kindOf row) with
        | Error parseError -> Error parseError
        | Ok kind ->
            let isin =
                if String.IsNullOrWhiteSpace row.Isin then
                    Ok None
                else
                    Isin.parse row.Isin |> Result.map Some |> problems

            let needsIsin =
                match kind with
                | BuyKind
                | SellKind
                | DividendKind -> true
                | DepositKind
                | LendingInterestKind -> false

            match (problems (Convert.date row), problems (Convert.currency row)) with
            | Error parseError, _
            | _, Error parseError -> Error parseError
            | Ok occurred, Ok code ->
                match isin with
                | Error parseError -> Error parseError
                | Ok None when needsIsin -> fail (sprintf "ISIN is required for %s" row.Kind)
                | Ok isin ->
                    match
                        ( problems (Convert.quantity row),
                          problems (Convert.price row),
                          problems (Convert.money row.Amount code),
                          problems (Convert.optionalMoney row.Fee code) )
                    with
                    | Error parseError, _, _, _
                    | _, Error parseError, _, _
                    | _, _, Error parseError, _
                    | _, _, _, Error parseError -> Error parseError
                    | Ok shares, Ok unitPrice, Ok amount, Ok fee ->
                        Ok {
                            Line = row.Line
                            Date = occurred
                            Kind = kind
                            Isin = isin
                            Source = row.Kind
                            Quantity = shares
                            Price = unitPrice
                            Amount = amount
                            Fee = fee
                            Present =
                                [
                                    if not (String.IsNullOrWhiteSpace row.Quantity) then
                                        QuantityField
                                    if not (String.IsNullOrWhiteSpace row.Price) then
                                        PriceField
                                    if not (String.IsNullOrWhiteSpace row.Amount) then
                                        AmountField
                                    if not (String.IsNullOrWhiteSpace row.Fee) then
                                        FeeField
                                ]
                                |> Set.ofList
                        }

    let rows (rows: Row list) : Result<ParsedRow list, ImportError list> =
        let results = rows |> withPartnerCurrency |> List.map build
        let errors = results |> List.choose (function Error error -> Some error | Ok _ -> None)

        if List.isEmpty errors then
            Ok(results |> List.choose (function Ok row -> Some row | Error _ -> None))
        else
            Error [ ParseFailed errors ]

module private Merge =
    let private kindName (kind: Kind) =
        match kind with
        | BuyKind -> "Buy"
        | SellKind -> "Sell"
        | DividendKind -> "Dividend"
        | DepositKind -> "Deposit"
        | LendingInterestKind -> "LendingInterest"

    /// Rows sharing a trading event are merged: same date, same kind and same security. A sale
    /// and a redemption both store as a sell but are separate events, so the export's own type
    /// separates them.
    let private groupKey (row: ParsedRow) =
        let isin =
            match row.Isin with
            | Some value -> Isin.value value
            | None -> ""

        let source =
            match row.Kind with
            | SellKind -> row.Source
            | _ -> ""

        row.Date, kindName row.Kind, isin, source

    let private zero (currency: Currency) : Money =
        match Money.parse currency "0" with
        | Ok money -> money
        | Error reason -> invalidOp reason

    /// Sums money magnitudes, taking the currency from the first amount so an empty list still
    /// yields a usable zero.
    let private addAll (currency: Currency) (amounts: Money list) : Result<Money, MoneyError> =
        amounts
        |> List.fold (fun total next -> total |> Result.bind (fun value -> Money.add value next)) (Ok(zero currency))

    let private mergeGroup (rows: ParsedRow list) : Result<Transaction, ImportError> =
        let head = List.head rows
        let currency = Money.currency head.Amount
        let quantities = rows |> List.map (fun row -> Quantity.value row.Quantity) |> List.sum
        let quantityOf count = Quantity.parse (string count) |> Result.defaultWith (fun _ -> invalidOp "quantity could not be rebuilt")
        let fees = rows |> List.choose (fun row -> row.Fee)
        let prices = rows |> List.map (fun row -> row.Price, row.Quantity)

        let withTotal (amounts: Money list) =
            addAll currency amounts |> Result.mapError CurrencyMismatch

        match head.Kind with
        | BuyKind ->
            match withTotal (rows |> List.map (fun row -> row.Amount)), withTotal fees with
            | Ok cost, Ok totalFee ->
                let fee = if List.isEmpty fees then None else Some totalFee
                Ok(Buy(head.Isin.Value, head.Date, Price.weightedAverage prices, cost, fee, quantityOf quantities))
            | Error error, _
            | _, Error error -> Error error
        | SellKind when head.Source = "Inlösen" ->
            // A redemption arrives as two half-filled rows: one carries the shares, the other
            // the proceeds. Each field is taken from the row that carries it, and two rows
            // carrying different values for one field is a disagreement an operator must settle.
            let isin = head.Isin.Value

            let disagreeing (field: Field, value: ParsedRow -> string) =
                let values =
                    rows
                    |> List.filter (fun row -> Set.contains field row.Present)
                    |> List.map value
                    |> List.distinct

                List.length values > 1

            let fields : (Field * (ParsedRow -> string)) list =
                [
                    QuantityField, (fun row -> Quantity.value row.Quantity |> string)
                    PriceField, (fun row -> Price.value row.Price |> string)
                    AmountField, (fun row -> Money.value row.Amount |> string)
                    FeeField, (fun row -> row.Fee |> Option.map Money.value |> Option.defaultValue 0m |> string)
                ]

            match fields |> List.tryFind disagreeing with
            | Some(field, _) ->
                let name =
                    match field with
                    | QuantityField -> "Antal"
                    | PriceField -> "Kurs"
                    | AmountField -> "Belopp"
                    | FeeField -> "Courtage"

                Error(RedemptionDisagreement(isin, head.Date, name))
            | None ->
                let quantity =
                    rows
                    |> List.filter (fun row -> Set.contains QuantityField row.Present)
                    |> List.sumBy (fun row -> Quantity.value row.Quantity)
                    |> quantityOf

                let unitPrice =
                    rows
                    |> List.filter (fun row -> Set.contains PriceField row.Present)
                    |> List.tryHead
                    |> Option.map (fun row -> row.Price)
                    |> Option.defaultValue head.Price

                let proceeds =
                    rows
                    |> List.filter (fun row -> Set.contains AmountField row.Present)
                    |> List.map (fun row -> row.Amount)
                    |> List.fold (fun total next -> total |> Result.bind (fun value -> Money.add value next)) (Ok(zero currency))

                let totalFee =
                    rows
                    |> List.choose (fun row -> if Set.contains FeeField row.Present then row.Fee else None)
                    |> List.fold (fun total next -> total |> Result.bind (fun value -> Money.add value next)) (Ok(zero currency))

                match proceeds, totalFee with
                | Ok totalProceeds, Ok feeTotal ->
                    let fee =
                        if rows |> List.exists (fun row -> Set.contains FeeField row.Present) then
                            Some feeTotal
                        else
                            None

                    Ok(Sell(isin, head.Date, unitPrice, totalProceeds, fee, quantity))
                | Error error, _
                | _, Error error -> Error(CurrencyMismatch error)
        | SellKind ->
            match withTotal (rows |> List.map (fun row -> row.Amount)), withTotal fees with
            | Ok proceeds, Ok totalFee ->
                let fee = if List.isEmpty fees then None else Some totalFee
                Ok(Sell(head.Isin.Value, head.Date, Price.weightedAverage prices, proceeds, fee, quantityOf quantities))
            | Error error, _
            | _, Error error -> Error error
        | DividendKind ->
            // A dividend group mixes paid dividends, withheld tax and ADR fees. Shares and the
            // paid amount come from the dividend rows only; the other two fold into their own
            // fields instead of adding shares or money.
            let paid =
                rows |> List.filter (fun row -> row.Source = "Utdelning")

            let taxed =
                rows |> List.filter (fun row -> row.Source = "Utländsk källskatt")

            let adrFeed =
                rows |> List.filter (fun row -> row.Source = "ADR-avgift")

            let shares =
                paid |> List.sumBy (fun row -> Quantity.value row.Quantity) |> quantityOf

            match
                withTotal (paid |> List.map (fun row -> row.Amount)),
                withTotal (taxed |> List.map (fun row -> row.Amount)),
                withTotal (adrFeed |> List.map (fun row -> row.Amount))
            with
            | Ok amount, Ok tax, Ok adrFee ->
                Ok(Dividend(head.Isin.Value, head.Date, shares, amount, tax, adrFee))
            | Error error, _, _
            | _, Error error, _
            | _, _, Error error -> Error error
        | DepositKind ->
            withTotal (rows |> List.map (fun row -> row.Amount)) |> Result.map (fun amount -> Deposit(head.Date, amount))
        | LendingInterestKind ->
            withTotal (rows |> List.map (fun row -> row.Amount))
            |> Result.map (fun amount -> LendingInterest(head.Date, amount))

    /// An ADR fee row with no dividend of its own date is attached, in memory, to the dividend
    /// row of the same security dated most recently before it in this file. A same-date fee
    /// needs no attachment because grouping already folds it into that dividend. A fee with no
    /// earlier dividend fails the import, because an operator has to resolve it.
    let private attachAdrFees (rows: ParsedRow list) : Result<ParsedRow list, ImportError> =
        let isDividend (row: ParsedRow) =
            row.Kind = DividendKind && row.Source = "Utdelning"

        let isFee (row: ParsedRow) = row.Kind = DividendKind && row.Source = "ADR-avgift"

        let hasSameDateDividend (fee: ParsedRow) =
            rows
            |> List.exists (fun row -> isDividend row && row.Isin = fee.Isin && row.Date = fee.Date)

        let rec collect remaining =
            match List.tryFindIndex (fun row -> isFee row && not (hasSameDateDividend row)) remaining with
            | None -> Ok remaining
            | Some index ->
                let fee = remaining.[index]
                let rest = List.removeAt index remaining

                let target =
                    rest
                    |> List.indexed
                    |> List.filter (fun (_, row) ->
                        isDividend row
                        && row.Isin = fee.Isin
                        && row.Date < fee.Date)
                    |> List.sortByDescending (fun (_, row) -> row.Date)
                    |> List.tryHead

                match target with
                | None -> Error(UnattachableAdr(fee.Isin.Value, fee.Date))
                | Some(targetIndex, dividend) ->
                    // The fee becomes an ADR-fee row of the dividend's own date, so the existing
                    // grouping folds it into that dividend's adrFee.
                    let moved = { fee with Date = dividend.Date }
                    collect (rest |> List.updateAt targetIndex dividend |> List.append [ moved ])

        collect rows

    /// Groups the rows and merges each group, in a stable order.
    let rows (rows: ParsedRow list) : Result<Transaction list, ImportError list> =
        match attachAdrFees rows with
        | Error error -> Error [ error ]
        | Ok rows ->
            let groups =
                rows
                |> List.groupBy groupKey
                |> List.sortBy (fun (key, _) -> key)
                |> List.map snd

            let results = groups |> List.map mergeGroup
            let errors = results |> List.choose (function Error error -> Some error | Ok _ -> None)

            if List.isEmpty errors then
                Ok(results |> List.choose (function Ok transaction -> Some transaction | Error _ -> None))
            else
                Error errors

module Import =
    /// What a subscriber's refusal means for the import: a missing exchange rate or a currency the
    /// account does not hold is reported as such, anything else as a storage failure.
    let private handlerFailure (HandlerError reported) : ImportError =
        match reported with
        | :? SavingsTracker.Accounts.OverviewError as overview ->
            match overview with
            | SavingsTracker.Accounts.OverviewError.ExchangeRate reason -> ImportError.ExchangeRate reason
            | SavingsTracker.Accounts.OverviewError.CurrencyMismatch mismatch -> ImportError.CurrencyMismatch mismatch
            | _ -> Storage(sprintf "message handler failed: %A" overview)
        | other -> Storage(sprintf "message handler failed: %A" other)

    let private errorOf (error: TransactionError) : ImportError list =
        match error with
        | TransactionError.Duplicates _ -> [ DuplicatesRemained ]
        | TransactionError.VersionConflict(expected, actual) -> [ VersionConflict(expected, actual) ]
        | TransactionError.CurrencyMismatch mismatch -> [ CurrencyMismatch mismatch ]
        | TransactionError.Oversell(isin, owned, shortfall) -> [ Oversell(isin, owned, shortfall) ]
        | TransactionError.UnknownAccount accountId ->
            [ Storage(sprintf "account %s has not been created" (AccountId.value accountId)) ]
        | TransactionError.UnknownSecurity isin -> [ Storage(sprintf "The security %s is not known." (Isin.value isin)) ]
        | TransactionError.BusFailed(_, error) -> [ handlerFailure error ]

    /// The securities the transactions name, each once, in order of first appearance.
    let private securitiesNamed (transactions: Transaction list) : Isin list =
        transactions
        |> List.choose (function
            | Buy(isin, _, _, _, _, _)
            | Sell(isin, _, _, _, _, _)
            | Dividend(isin, _, _, _, _, _) -> Some isin
            | Deposit _
            | LendingInterest _
            | InterestPayment _
            | CapitalGainsTax _ -> None)
        |> List.distinct

    let private unresolved (error: SecurityError) : ImportError =
        match error with
        | SecurityError.NotFound isin
        | SecurityError.UnsupportedCurrency(isin, _)
        | SecurityError.Throttled isin
        | SecurityError.FetchFailed(isin, _)
        | SecurityError.ParseFailed(isin, _)
        | SecurityError.StorageFailed(isin, _) -> UnresolvedSecurity(isin, error)
        | SecurityError.BusFailed(_, error) -> handlerFailure error

    /// Runs the apply on the unit of work. When it throws, the unit is rolled back before the
    /// exception goes on, so a failing subscriber never leaves the write lock held.
    let private applyOrRollBack (work: UnitOfWork) (apply: unit -> Result<int, TransactionError>) : Result<int, TransactionError> =
        try
            apply ()
        with _ ->
            try
                work.rollback ()
            with _ ->
                ()

            reraise ()

    /// Applies the transactions, dropping any the unique index rejected and retrying once on a
    /// fresh unit of work. The failed unit is rolled back before the retry, so nothing of the
    /// rejected attempt survives. Returns the unit the caller commits or rolls back.
    let private applyWithRetry
        (bus: MessageBus)
        (connection: Connection)
        (accountId: AccountId)
        (transactions: Transaction list)
        : Result<int * UnitOfWork, ImportError list> =
        let work = connection.beginTransaction ()
        let send message = bus.send work.Database message

        match applyOrRollBack work (fun () -> Transactions.apply send work.Database accountId transactions) with
        | Ok inserted -> Ok(inserted, work)
        | Error(TransactionError.Duplicates duplicates) ->
            work.rollback ()
            let retry = connection.beginTransaction ()
            let sendRetry message = bus.send retry.Database message

            let remaining = transactions |> List.filter (fun transaction -> not (List.contains transaction duplicates))

            match applyOrRollBack retry (fun () -> Transactions.apply sendRetry retry.Database accountId remaining) with
            | Ok inserted -> Ok(inserted, retry)
            | Error(TransactionError.Duplicates _) ->
                retry.rollback ()
                Error [ DuplicatesRemained ]
            | Error error ->
                retry.rollback ()
                Error(errorOf error)
        | Error error ->
            work.rollback ()
            Error(errorOf error)

    /// Parses, merges and stores the CSV text for the account. The import opens its own units of
    /// work and commits the one it finishes on, or rolls it back when anything failed.
    let parse
        (sources: SecuritySources)
        (bus: MessageBus)
        (connection: Connection)
        (accountId: AccountId)
        (text: string)
        : Result<int, ImportError list> =
        let transactions =
            Csv.read text
            |> Result.mapError (fun errors -> [ ParseFailed errors ])
            |> Result.bind (fun parsed ->
                let shortErrors =
                    parsed.ShortLines
                    |> List.map (fun line ->
                        ParseFailed [
                            {
                                Line = line
                                Reason = "row has fewer fields than the header"
                            }
                        ])

                if not (List.isEmpty shortErrors) then
                    Error shortErrors
                else
                    Parse.rows parsed.Rows)
            |> Result.bind Merge.rows

        match transactions with
        | Error errors -> Error errors
        | Ok transactions ->
            // Resolved before the unit of work begins: each security commits on its own, and what
            // resolved stays stored when the import fails.
            match Securities.resolveMany sources bus connection (securitiesNamed transactions) with
            | Error errors -> Error(List.map unresolved errors)
            | Ok _ ->
                match applyWithRetry bus connection accountId transactions with
                | Ok(inserted, work) ->
                    work.commit ()
                    Ok inserted
                | Error errors -> Error errors
