namespace SavingsTracker.Avanza.Import

open System
open System.Globalization
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Broker

type ParseError = { Line: int; Reason: string }

type ImportError =
    | ParseFailed of ParseError list
    | UnattachableAdr of isin: Isin * date: DateOnly
    | RedemptionDisagreement of isin: Isin * date: DateOnly * field: string
    | CurrencyMismatch of MoneyError
    | VersionConflict of expected: int * actual: int
    | Storage of string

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
        if text.Length > 0 && text.[0] = '\uFEFF' then text.Substring 1 else text

    let private split (line: string) = line.Split ';'

    let private field (header: Map<string, int>) (fields: string array) (name: string) =
        match Map.tryFind name header with
        | Some index when index < fields.Length -> fields.[index].Trim()
        | _ -> ""

    type Parsed =
        {
            Header: Map<string, int>
            Rows: Row list
        }

    /// Splits the export into a header map and the data rows it can address.
    let read (text: string) : Result<Parsed, ParseError list> =
        let lines =
            splitLines (stripBom text)
            |> List.filter (fun (_, line) -> not (String.IsNullOrWhiteSpace line))

        match lines with
        | [] -> Ok { Header = Map.empty; Rows = [] }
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
                dataLines
                |> List.choose (fun (line, fields) ->
                    let values = split fields

                    if values.Length < header.Count then
                        None
                    else
                        Some {
                            Line = line
                            Date = field header values "Datum"
                            Kind = field header values "Typ av transaktion"
                            Quantity = field header values "Antal"
                            Price = field header values "Kurs"
                            Amount = field header values "Belopp"
                            Currency = field header values "Transaktionsvaluta"
                            Fee = field header values "Courtage"
                            Isin = field header values "ISIN"
                        })
                |> fun rows -> Ok { Header = header; Rows = rows }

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

    let currency (row: Row) : Result<Currency, string> = Currency.parse row.Currency

    let date (row: Row) : Result<DateOnly, string> =
        match DateOnly.TryParseExact(row.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None) with
        | true, value -> Ok value
        | false, _ -> Error(sprintf "not a date (yyyy-MM-dd): %s" row.Date)

module private Parse =
    let private zero (currency: Currency) : Money =
        match Money.parse currency "0" with
        | Ok money -> money
        | Error reason -> invalidOp reason

    /// Reads a row's values, collecting the reasons it cannot be turned into a transaction.
    let private values (row: Row) =
        let problems (result: Result<'a, string>) =
            match result with
            | Ok value -> Ok value
            | Error reason -> Error { Line = row.Line; Reason = reason }

        let isin =
            if String.IsNullOrWhiteSpace row.Isin then
                Ok None
            else
                Isin.parse row.Isin |> Result.map Some |> problems

        let date = problems (Convert.date row)
        let currency = problems (Convert.currency row)
        let quantity = problems (Convert.quantity row)
        let price = problems (Convert.price row)

        let amount =
            match Convert.currency row with
            | Ok code -> Convert.money row.Amount code |> problems
            | Error reason -> Error { Line = row.Line; Reason = reason }

        let fee =
            match Convert.currency row with
            | Ok code -> Convert.money row.Fee code |> problems
            | Error reason -> Error { Line = row.Line; Reason = reason }

        isin, date, currency, quantity, price, amount, fee

    let private build (row: Row) : Result<Transaction, ParseError> =
        let fail reason = Error { Line = row.Line; Reason = reason }
        let isin, date, currency, quantity, price, amount, fee = values row

        match currency with
        | Error parseError -> Error parseError
        | Ok code ->
            match date with
            | Error parseError -> Error parseError
            | Ok occurred ->
                match row.Kind with
                | "Köp" ->
                    match (isin, quantity, price, amount, fee) with
                    | Error e, _, _, _, _
                    | _, Error e, _, _, _
                    | _, _, Error e, _, _
                    | _, _, _, Error e, _
                    | _, _, _, _, Error e -> Error e
                    | Ok(Some isin), Ok shares, Ok unitPrice, Ok cost, Ok courtage ->
                        Ok(Buy(isin, occurred, unitPrice, cost, Some courtage, shares))
                    | Ok None, _, _, _, _ -> fail "ISIN is required for a buy"
                | "Sälj" | "Inlösen" ->
                    match (isin, quantity, price, amount, fee) with
                    | Error e, _, _, _, _
                    | _, Error e, _, _, _
                    | _, _, Error e, _, _
                    | _, _, _, Error e, _
                    | _, _, _, _, Error e -> Error e
                    | Ok(Some isin), Ok shares, Ok unitPrice, Ok proceeds, Ok courtage ->
                        Ok(Sell(isin, occurred, unitPrice, proceeds, Some courtage, shares))
                    | Ok None, _, _, _, _ -> fail "ISIN is required for a sell"
                | "Utdelning" | "Utländsk källskatt" | "ADR-avgift" ->
                    match (isin, quantity, amount) with
                    | Error e, _, _
                    | _, Error e, _
                    | _, _, Error e -> Error e
                    | Ok(Some isin), Ok shares, Ok paid ->
                        Ok(Dividend(isin, occurred, shares, paid, zero code, zero code))
                    | Ok None, _, _ -> fail "ISIN is required for a dividend"
                | "Insättning" ->
                    match amount with
                    | Error parseError -> Error parseError
                    | Ok deposit -> Ok(Deposit(occurred, deposit))
                | "Utlåningsränta" ->
                    match amount with
                    | Error parseError -> Error parseError
                    | Ok interest -> Ok(LendingInterest(occurred, interest))
                | other -> fail (sprintf "unknown transaction type: %s" other)

    let rows (rows: Row list) : Result<Transaction list, ImportError list> =
        let results = rows |> List.map build
        let errors = results |> List.choose (function Error error -> Some error | Ok _ -> None)

        if List.isEmpty errors then
            Ok(results |> List.choose (function Ok transaction -> Some transaction | Error _ -> None))
        else
            Error [ ParseFailed errors ]

module Import =
    let parse (connection: Connection) (text: string) : Result<int, ImportError list> =
        let (Connection(database, _transaction)) = connection

        match Csv.read text with
        | Error errors -> Error [ ParseFailed errors ]
        | Ok parsed ->
            match Parse.rows parsed.Rows with
            | Error errors -> Error errors
            | Ok transactions ->
                match Transactions.apply (fun _ -> ()) database (Broker "AVANZA") transactions with
                | Ok inserted -> Ok inserted
                | Error(TransactionError.Duplicates duplicates) ->
                    Error [ Storage(sprintf "%d transaction(s) already exist" (List.length duplicates)) ]
                | Error(TransactionError.VersionConflict(expected, actual)) -> Error [ VersionConflict(expected, actual) ]
                | Error(TransactionError.CurrencyMismatch mismatch) -> Error [ CurrencyMismatch mismatch ]
