namespace SavingsTracker.Rates

open System
open System.Globalization
open System.Net.Http
open System.Reflection
open System.Xml.Linq
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Messaging

type ExchangeRates =
    {
        OnDate: DateOnly
        BaseCurrency: Currency
        Convert: Money -> Result<Money, ExchangeRateError>
    }

and ExchangeRateError =
    | NoSnapshot
    | MissingRate of Currency

type RefreshError =
    | FetchFailed of reason: string
    | ParseFailed of reason: string
    | StorageFailed of reason: string

type ExchangeRatesRefreshed =
    {
        OnDate: DateOnly
        Rates: CurrencyTable<ExchangeRates>
    }

module private Sql =
    /// Boxes a value for a SQL parameter. The result is non-null because every caller passes a
    /// value the database can store.
    let value (input: 'a) : obj =
        match box input with
        | null -> (DBNull.Value :> obj)
        | boxed -> boxed

    let dateText (date: DateOnly) = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)

    let date (text: string) = DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture)

    /// Rates are stored as invariant full-precision text so nothing is rounded at the boundary.
    let rateText (rate: decimal) = rate.ToString(CultureInfo.InvariantCulture)

    let rate (text: string) = Decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture)

    let private find (name: string) (row: Row) =
        row |> List.tryFind (fun (field, _) -> field = name)

    let text name (row: Row) =
        match find name row with
        | Some(_, :? DBNull)
        | None -> failwithf "The result row has no %s value" name
        | Some(_, value) ->
            match Convert.ToString(value, CultureInfo.InvariantCulture) with
            | null -> failwithf "The %s column could not be read as text" name
            | text -> text

    let optionalText name (row: Row) =
        match find name row with
        | Some(_, :? DBNull)
        | None -> None
        | Some _ -> Some(text name row)

module Rates =
    let schemaScript: string =
        let assembly = Assembly.GetExecutingAssembly()

        use stream =
            assembly.GetManifestResourceStream("SavingsTracker.Rates.Schema.sql")
            |> Option.ofObj
            |> Option.defaultWith (fun () -> failwith "The Rates schema resource is missing.")

        use reader = new IO.StreamReader(stream)
        reader.ReadToEnd()

    /// Reads the stored snapshot for one date as a map from quote currency to its rate against EUR.
    let private tableOn (database: Query) (onDate: DateOnly) : Map<Currency, decimal> =
        database.query (
            "select quote, rate from er_snapshot where on_date = @date",
            [ "@date", Sql.value (Sql.dateText onDate) ]
        )
        |> List.choose (fun row ->
            match Currency.parse (Sql.text "quote" row) with
            | Ok currency -> Some(currency, Sql.rate (Sql.text "rate" row))
            | Error _ -> None)
        |> Map.ofList

    /// The latest stored snapshot date, or None when nothing has been stored.
    let private latestDate (database: Query) : DateOnly option =
        database.query ("select max(on_date) as on_date from er_snapshot", [])
        |> List.tryHead
        |> Option.bind (fun row -> Sql.optionalText "on_date" row)
        |> Option.map Sql.date

    /// Builds the conversions into baseCurrency from one snapshot table. EUR is the stored base, so
    /// it always resolves to a rate of one and never reports a missing rate itself.
    let private ratesInto (onDate: DateOnly) (baseCurrency: Currency) (table: Map<Currency, decimal>) : Result<ExchangeRates, ExchangeRateError> =
        let rateOf currency =
            match currency with
            | EUR -> Some 1m
            | other -> Map.tryFind other table

        match rateOf baseCurrency with
        | None -> Error(MissingRate baseCurrency)
        | Some baseRate ->
            let convert (money: Money) : Result<Money, ExchangeRateError> =
                let amountCurrency = Money.currency money

                match rateOf amountCurrency with
                | None -> Error(MissingRate amountCurrency)
                | Some amountRate ->
                    let converted = Money.value money * baseRate / amountRate
                    let rounded = Math.Round(converted, 2, MidpointRounding.AwayFromZero)
                    let text = rounded.ToString("0.00", CultureInfo.InvariantCulture)

                    match Money.parse baseCurrency text with
                    | Ok money -> Ok money
                    | Error reason -> invalidOp reason

            Ok { OnDate = onDate; BaseCurrency = baseCurrency; Convert = convert }

    let internal parseFeed (payload: string) : Result<DateOnly * (Currency * decimal) list, string> =
        let localName (element: XElement) = element.Name.LocalName

        let rateOf (element: XElement) =
            match Option.ofObj (element.Attribute(XName.Get "currency")), Option.ofObj (element.Attribute(XName.Get "rate")) with
            | Some currencyAttribute, Some rateAttribute ->
                match Currency.parse currencyAttribute.Value with
                | Error _ -> None
                | Ok currency ->
                    match Decimal.TryParse(rateAttribute.Value, NumberStyles.Number, CultureInfo.InvariantCulture) with
                    | true, rate -> Some(currency, rate)
                    | false, _ -> None
            | _ -> None

        try
            let document = XDocument.Parse payload

            let dated =
                document.Descendants()
                |> Seq.filter (fun element -> localName element = "Cube")
                |> Seq.choose (fun element -> Option.ofObj (element.Attribute(XName.Get "time")))
                |> Seq.tryHead

            match dated with
            | None -> Error "the feed carries no dated cube"
            | Some timeAttribute ->
                match
                    DateOnly.TryParseExact(
                        timeAttribute.Value,
                        "yyyy-MM-dd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None
                    )
                with
                | false, _ -> Error(sprintf "the feed date is not yyyy-MM-dd: %s" timeAttribute.Value)
                | true, date ->
                    let quotes =
                        document.Descendants()
                        |> Seq.filter (fun element -> localName element = "Cube")
                        |> Seq.choose rateOf
                        |> List.ofSeq

                    Ok(date, quotes)
        with error ->
            Error error.Message

    /// The supported currencies, other than the EUR base, that the feed does not quote.
    let private missingQuotes (quotes: (Currency * decimal) list) : Currency list =
        [ USD; SEK; GBP ] |> List.filter (fun currency -> quotes |> List.forall (fun (quoted, _) -> quoted <> currency))

    let exchangeRates (database: Query) (baseCurrency: Currency) : Result<ExchangeRates, ExchangeRateError> =
        match latestDate database with
        | None -> Error NoSnapshot
        | Some date -> ratesInto date baseCurrency (tableOn database date)

    let refreshExchangeRates
        (url: string)
        (send: ExchangeRatesRefreshed ->Result<unit, SendError>)
        (database: Database)
        : Result<ExchangeRates, RefreshError> =
        let today = DateOnly.FromDateTime DateTime.Today

        let storedToday =
            database.query (
                "select quote from er_snapshot where on_date = @date limit 1",
                [ "@date", Sql.value (Sql.dateText today) ]
            )
            |> List.isEmpty
            |> not

        if storedToday then
            // The day's snapshot is already stored, so there is nothing to fetch or publish.
            match ratesInto today EUR (tableOn database today) with
            | Ok rates -> Ok rates
            | Error _ -> Error(StorageFailed "the stored snapshot could not be read")
        else
            let fetched =
                try
                    use client = new HttpClient()
                    client.Timeout <- TimeSpan.FromSeconds 15.0
                    let response = client.GetAsync(url).GetAwaiter().GetResult()

                    if not response.IsSuccessStatusCode then
                        Error(FetchFailed(sprintf "the feed answered %d" (int response.StatusCode)))
                    else
                        Ok(response.Content.ReadAsStringAsync().GetAwaiter().GetResult())
                with error ->
                    Error(FetchFailed error.Message)

            match fetched with
            | Error refreshError -> Error refreshError
            | Ok payload ->
                match parseFeed payload with
                | Error reason -> Error(ParseFailed reason)
                | Ok(_, quotes) when not (List.isEmpty (missingQuotes quotes)) ->
                    let missing = missingQuotes quotes |> List.map Currency.code |> String.concat ", "
                    Error(ParseFailed(sprintf "the feed does not quote %s" missing))
                | Ok(_, quotes) ->
                    let write quoteCurrency rate =
                        database.execute (
                            """insert into er_snapshot (on_date, quote, rate) values (@date, @quote, @rate)
                               on conflict (on_date, quote) do update set rate = @rate""",
                            [
                                "@date", Sql.value (Sql.dateText today)
                                "@quote", Sql.value (Currency.code quoteCurrency)
                                "@rate", Sql.value (Sql.rateText rate)
                            ]
                        )
                        |> ignore

                    let store =
                        try
                            // EUR is the stored base, so its own row is always one.
                            write EUR 1m
                            for (currency, rate) in quotes do
                                write currency rate

                            Ok()
                        with error ->
                            Error(StorageFailed error.Message)

                    match store with
                    | Error refreshError -> Error refreshError
                    | Ok() ->
                        let table = Map.ofList ((EUR, 1m) :: quotes)

                        // The feed is complete, so every currency resolves; an error is unexpected.
                        let into currency =
                            match ratesInto today currency table with
                            | Ok rates -> rates
                            | Error error -> failwithf "the new snapshot has no rates into %s: %A" (Currency.code currency) error

                        match
                            try
                                Ok(CurrencyTable.init into)
                            with error ->
                                Error error.Message
                        with
                        | Error reason -> Error(StorageFailed reason)
                        | Ok rates ->
                            match send { OnDate = today; Rates = rates } with
                            | Ok() -> Ok rates.EUR
                            | Error(HandlerFailed(messageType, _)) ->
                                Error(StorageFailed(sprintf "the rates could not be published to %s" messageType.Name))
