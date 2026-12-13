namespace SavingsTracker.Securities

open System
open System.Globalization
open System.Net
open System.Net.Http
open System.Reflection
open System.Text.Json
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Messaging

type Security =
    {
        Isin: Isin
        Name: string
        Price: Price
        Currency: Currency
        PricedOn: DateOnly
    }

type PriceUpdated =
    {
        Isin: Isin
        Price: Price
        Currency: Currency
        PricedOn: DateOnly
    }

type SecuritySources =
    {
        OpenFigiUrl: string
        YahooUrl: string
    }

type SecurityError =
    | NotFound of Isin
    | UnsupportedCurrency of isin: Isin * currency: string
    | Throttled of Isin
    | FetchFailed of isin: Isin * reason: string
    | ParseFailed of isin: Isin * reason: string
    | StorageFailed of isin: Isin * reason: string
    | BusFailed of messageType: Type * error: HandlerError

type RefreshReport =
    {
        Updated: Isin list
        Unchanged: Isin list
        AlreadyChecked: Isin list
        NotAttempted: Isin list
        Failed: SecurityError list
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

    /// Prices are stored as invariant text with six decimal places.
    let priceText (price: Price) = (Price.value price).ToString("0.000000", CultureInfo.InvariantCulture)

    let text name (row: Row) =
        match row |> List.tryFind (fun (field, _) -> field = name) with
        | None
        | Some(_, :? DBNull) -> failwithf "The result row has no %s value" name
        | Some(_, value) ->
            match Convert.ToString(value, CultureInfo.InvariantCulture) with
            | null -> failwithf "The %s column could not be read as text" name
            | text -> text

/// The primary listing the listing service reports for an ISIN.
type private Listing =
    {
        Name: string
        Ticker: string
        ExchangeCode: string
    }

/// The primary-listing rule and the two external services.
module private Services =
    /// The home exchange (OpenFIGI code) and Yahoo symbol suffix for an ISIN country prefix.
    let private homeExchanges =
        Map.ofList
            [
                "US", ("US", "")
                "SE", ("SS", ".ST")
                "GB", ("LN", ".L")
                "DE", ("GY", ".DE")
                "FR", ("FP", ".PA")
                "NL", ("NA", ".AS")
                "FI", ("FH", ".HE")
            ]

    let homeExchange (isin: Isin) : (string * string) option =
        Map.tryFind ((Isin.value isin).Substring(0, 2)) homeExchanges

    /// The symbol the quote service knows a listing by.
    let quoteSymbol (suffix: string) (listing: Listing) : string =
        listing.Ticker.Replace('/', '-').Replace(' ', '-') + suffix

    /// Sends one request and returns the body, mapping status codes and transport failures.
    let private send (isin: Isin) (request: HttpRequestMessage) : Result<string, SecurityError> =
        try
            use client = new HttpClient()
            client.Timeout <- TimeSpan.FromSeconds 15.0
            use response = client.SendAsync(request).GetAwaiter().GetResult()

            if response.StatusCode = HttpStatusCode.TooManyRequests then
                Error(Throttled isin)
            elif not response.IsSuccessStatusCode then
                Error(FetchFailed(isin, sprintf "the service answered %d" (int response.StatusCode)))
            else
                Ok(response.Content.ReadAsStringAsync().GetAwaiter().GetResult())
        with error ->
            Error(FetchFailed(isin, error.Message))

    let private tryText (name: string) (element: JsonElement) : string option =
        match element.TryGetProperty name with
        | true, property when property.ValueKind = JsonValueKind.String -> Option.ofObj (property.GetString())
        | _ -> None

    /// Asks the listing service for the ISIN's listing on the home exchange.
    let fetchListing (sources: SecuritySources) (isin: Isin) (exchangeCode: string) : Result<Listing, SecurityError> =
        let body =
            JsonSerializer.Serialize [| {| idType = "ID_ISIN"; idValue = Isin.value isin |} |]

        use request =
            new HttpRequestMessage(HttpMethod.Post, sources.OpenFigiUrl.TrimEnd('/') + "/v3/mapping")

        request.Content <- new StringContent(body, Text.Encoding.UTF8, "application/json")

        send isin request
        |> Result.bind (fun payload ->
            try
                use document = JsonDocument.Parse payload

                let job =
                    if document.RootElement.ValueKind = JsonValueKind.Array && document.RootElement.GetArrayLength() > 0 then
                        Some(document.RootElement[0])
                    else
                        None

                match job with
                | None -> Error(ParseFailed(isin, "the listing answer has no result"))
                | Some job ->
                    match job.TryGetProperty "data" with
                    | true, data when data.ValueKind = JsonValueKind.Array ->
                        data.EnumerateArray()
                        |> Seq.choose (fun entry ->
                            match tryText "exchCode" entry, tryText "name" entry, tryText "ticker" entry with
                            | Some code, Some name, Some ticker when code = exchangeCode ->
                                Some { Name = name; Ticker = ticker; ExchangeCode = code }
                            | _ -> None)
                        |> Seq.tryHead
                        |> function
                            | Some listing -> Ok listing
                            | None -> Error(NotFound isin)
                    | _ -> Error(NotFound isin)
            with error ->
                Error(ParseFailed(isin, error.Message)))

    /// Asks the quote service for a symbol's price, converting pence to pounds. Returns the price
    /// and its supported currency.
    let fetchQuote (sources: SecuritySources) (isin: Isin) (symbol: string) : Result<Price * Currency, SecurityError> =
        use request =
            new HttpRequestMessage(
                HttpMethod.Get,
                sprintf "%s/v8/finance/chart/%s?range=1d&interval=1d" (sources.YahooUrl.TrimEnd('/')) (Uri.EscapeDataString symbol)
            )

        send isin request
        |> Result.bind (fun payload ->
            try
                use document = JsonDocument.Parse payload

                let meta =
                    match document.RootElement.TryGetProperty "chart" with
                    | true, chart ->
                        match chart.TryGetProperty "result" with
                        | true, result when result.ValueKind = JsonValueKind.Array && result.GetArrayLength() > 0 ->
                            match result[0].TryGetProperty "meta" with
                            | true, meta -> Some meta
                            | _ -> None
                        | _ -> None
                    | _ -> None

                let quoted =
                    meta
                    |> Option.bind (fun meta ->
                        match tryText "currency" meta, meta.TryGetProperty "regularMarketPrice" with
                        | Some currency, (true, price) when price.ValueKind = JsonValueKind.Number -> Some(currency, price.GetDecimal())
                        | _ -> None)

                match quoted with
                | None -> Error(ParseFailed(isin, "the quote has no currency or price"))
                | Some(currencyText, rawPrice) ->
                    let currencyAndPrice =
                        if currencyText = "GBp" then
                            Ok(GBP, rawPrice / 100m)
                        else
                            match Currency.parse currencyText with
                            | Ok currency -> Ok(currency, rawPrice)
                            | Error _ -> Error(UnsupportedCurrency(isin, currencyText))

                    currencyAndPrice
                    |> Result.bind (fun (currency, price) ->
                        let rounded = Math.Round(price, 6, MidpointRounding.AwayFromZero)

                        match Price.parse (rounded.ToString("0.000000", CultureInfo.InvariantCulture)) with
                        | Ok parsed -> Ok(parsed, currency)
                        | Error reason -> Error(ParseFailed(isin, reason)))
            with error ->
                Error(ParseFailed(isin, error.Message)))

module Securities =
    let schemaScript: string =
        let assembly = Assembly.GetExecutingAssembly()

        use stream =
            assembly.GetManifestResourceStream("SavingsTracker.Securities.Schema.sql")
            |> Option.ofObj
            |> Option.defaultWith (fun () -> failwith "The Securities schema resource is missing.")

        use reader = new IO.StreamReader(stream)
        reader.ReadToEnd()

    let private ofRow (row: Row) : Security option =
        let isin = Isin.parse (Sql.text "isin" row)
        let price = Price.parse (Sql.text "price" row)
        let currency = Currency.parse (Sql.text "currency" row)

        match isin, price, currency with
        | Ok isin, Ok price, Ok currency ->
            Some
                {
                    Isin = isin
                    Name = Sql.text "name" row
                    Price = price
                    Currency = currency
                    PricedOn = Sql.date (Sql.text "on_date" row)
                }
        | _ -> None

    let read (database: Query) (isin: Isin) : Security option =
        database.query (
            """select s.isin, s.name, s.currency, p.on_date, p.price
               from se_security s
               join se_price p on p.isin = s.isin
               where s.isin = @isin
               order by p.on_date desc
               limit 1""",
            [ "@isin", Sql.value (Isin.value isin) ]
        )
        |> List.tryHead
        |> Option.bind ofRow

    let readMany (database: Query) (isins: Isin list) : Map<Isin, Security> =
        isins
        |> List.distinct
        |> List.choose (fun isin -> read database isin |> Option.map (fun security -> isin, security))
        |> Map.ofList

    /// Reads a stored security on a unit of work that is rolled back straight away, so nothing is
    /// held open while the services are called.
    let private readStored (connection: Connection) (isin: Isin) : Security option =
        let work = connection.beginTransaction ()

        try
            read work.Database isin
        finally
            work.rollback ()

    /// Writes a fetched security and its first price, announces it, and commits.
    let private store
        (bus: MessageBus)
        (connection: Connection)
        (today: DateOnly)
        (isin: Isin)
        (listing: Listing)
        (price: Price)
        (currency: Currency)
        : Result<Security, SecurityError> =
        let work = connection.beginTransaction ()

        let rollBack () =
            try
                work.rollback ()
            with _ ->
                ()

        try
            work.Database.execute (
                """insert into se_security (isin, name, ticker, exch_code, currency, checked_on)
                   values (@isin, @name, @ticker, @exchange, @currency, @today)""",
                [
                    "@isin", Sql.value (Isin.value isin)
                    "@name", Sql.value listing.Name
                    "@ticker", Sql.value listing.Ticker
                    "@exchange", Sql.value listing.ExchangeCode
                    "@currency", Sql.value (Currency.code currency)
                    "@today", Sql.value (Sql.dateText today)
                ]
            )
            |> ignore

            work.Database.execute (
                "insert into se_price (isin, on_date, price) values (@isin, @today, @price)",
                [
                    "@isin", Sql.value (Isin.value isin)
                    "@today", Sql.value (Sql.dateText today)
                    "@price", Sql.value (Sql.priceText price)
                ]
            )
            |> ignore

            let update: PriceUpdated =
                { Isin = isin; Price = price; Currency = currency; PricedOn = today }

            match bus.send work.Database update with
            | Ok() ->
                work.commit ()
                Ok { Isin = isin; Name = listing.Name; Price = price; Currency = currency; PricedOn = today }
            | Error(HandlerFailed(messageType, error)) ->
                rollBack ()
                Error(BusFailed(messageType, error))
        with error ->
            rollBack ()
            Error(StorageFailed(isin, error.Message))

    let resolve (sources: SecuritySources) (bus: MessageBus) (connection: Connection) (isin: Isin) : Result<Security, SecurityError> =
        let stored =
            try
                Ok(readStored connection isin)
            with error ->
                Error(StorageFailed(isin, error.Message))

        match stored with
        | Error error -> Error error
        | Ok(Some security) -> Ok security
        | Ok None ->
            match Services.homeExchange isin with
            | None -> Error(NotFound isin)
            | Some(exchangeCode, suffix) ->
                Services.fetchListing sources isin exchangeCode
                |> Result.bind (fun listing ->
                    Services.fetchQuote sources isin (Services.quoteSymbol suffix listing)
                    |> Result.bind (fun (price, currency) ->
                        store bus connection (DateOnly.FromDateTime DateTime.Today) isin listing price currency))
