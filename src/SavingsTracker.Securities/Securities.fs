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

type Quote =
    | Priced of price: Price * currency: Currency * pricedOn: DateOnly
    | Unquoted

type Category =
    | Cash
    | Bonds
    | Stocks
    | Gold
    | Cta

type CategoryTable<'a> =
    {
        Cash: 'a
        Bonds: 'a
        Stocks: 'a
        Gold: 'a
        Cta: 'a
    }

module CategoryTable =
    let get (category: Category) (table: CategoryTable<'a>) : 'a =
        match category with
        | Cash -> table.Cash
        | Bonds -> table.Bonds
        | Stocks -> table.Stocks
        | Gold -> table.Gold
        | Cta -> table.Cta

    let init (create: Category -> 'a) : CategoryTable<'a> =
        {
            Cash = create Cash
            Bonds = create Bonds
            Stocks = create Stocks
            Gold = create Gold
            Cta = create Cta
        }

type Security =
    {
        Isin: Isin
        Name: string
        Quote: Quote
        Category: Category option
    }

type PriceUpdated =
    {
        Isin: Isin
        Price: Price
        Currency: Currency
        PricedOn: DateOnly
    }

type SecurityCategorised = { Isin: Isin; Category: Category }

type SecuritySources =
    {
        OpenFigiUrl: string
        YahooUrl: string
        Timeout: TimeSpan
    }

type CategoryError =
    | UnknownSecurity of Isin
    | MessageNotStored of DatabaseError

type SecurityError =
    | NotFound of Isin
    | UnsupportedCurrency of isin: Isin * currency: string
    | Throttled of Isin
    | FetchFailed of isin: Isin * reason: string
    | ParseFailed of isin: Isin * reason: string
    | StorageFailed of isin: Isin * reason: string

type RefreshReport =
    {
        Updated: Isin list
        Unchanged: Isin list
        AlreadyChecked: Isin list
        Unquoted: Isin list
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

    /// The column's text, or None when the row holds no value for it.
    let optionalText name (row: Row) : string option =
        match Map.tryFind name row with
        | None
        | Some(:? DBNull) -> None
        | Some value ->
            match Convert.ToString(value, CultureInfo.InvariantCulture) with
            | null -> failwithf "The %s column could not be read as text" name
            | text -> Some text

    let text name (row: Row) =
        match optionalText name row with
        | Some text -> text
        | None -> failwithf "The result row has no %s value" name

/// The primary listing the listing service reports for an ISIN.
type private Listing =
    {
        Name: string
        Ticker: string
        ExchangeCode: string
        /// The listing service's security type, when it reports one.
        SecurityType: string option
    }

/// The primary-listing rule and the two external services.
module private Services =
    /// The exchanges (OpenFIGI codes) a primary listing is taken from for the ISIN's country prefix,
    /// most preferred first.
    let exchangesFor (isin: Isin) : string list option =
        match (Isin.value isin).Substring(0, 2) with
        | "US"
        | "CA"
        | "KY" -> Some [ "US" ]
        | "IE"
        | "LU"
        | "XS" -> Some [ "LN"; "GR"; "IM" ]
        | "NL" -> Some [ "NA"; "SM" ]
        | "SE" -> Some [ "SS" ]
        | "GB" -> Some [ "LN" ]
        | "DE" -> Some [ "GY" ]
        | "FR" -> Some [ "FP" ]
        | "FI" -> Some [ "FH" ]
        | _ -> None

    /// The Yahoo symbol suffix for an OpenFIGI exchange code a listing is taken from.
    let quoteSuffix (exchangeCode: string) : string option =
        match exchangeCode with
        | "US" -> Some ""
        | "LN" -> Some ".L"
        | "GR"
        | "GY" -> Some ".DE"
        | "IM" -> Some ".MI"
        | "NA" -> Some ".AS"
        | "SM" -> Some ".MC"
        | "SS" -> Some ".ST"
        | "FP" -> Some ".PA"
        | "FH" -> Some ".HE"
        | _ -> None

    /// The symbol the quote service knows a listing by.
    let quoteSymbol (suffix: string) (ticker: string) : string =
        ticker.Replace('/', '-').Replace(' ', '-') + suffix

    /// Sends one request and returns the body, mapping status codes and transport failures to the
    /// error of whichever ISIN the caller names.
    let private send (timeout: TimeSpan) (request: HttpRequestMessage) : Result<string, Isin -> SecurityError> =
        try
            request.Headers.UserAgent.ParseAdd "price-client/1.0"
            use client = new HttpClient()
            client.Timeout <- timeout
            use response = client.SendAsync(request).GetAwaiter().GetResult()

            if response.StatusCode = HttpStatusCode.TooManyRequests then
                Error Throttled
            elif not response.IsSuccessStatusCode then
                Error(fun isin -> FetchFailed(isin, sprintf "the service answered %d" (int response.StatusCode)))
            else
                Ok(response.Content.ReadAsStringAsync().GetAwaiter().GetResult())
        with error ->
            Error(fun isin -> FetchFailed(isin, error.Message))

    let private tryText (name: string) (element: JsonElement) : string option =
        match element.TryGetProperty name with
        | true, property when property.ValueKind = JsonValueKind.String -> Option.ofObj (property.GetString())
        | _ -> None

    /// The most jobs the listing service accepts in one request.
    let listingBatchSize = 10

    /// Reads one job's answer from the listing service: its first entry on the most preferred
    /// exchange that has one.
    let private listingOf (isin: Isin) (exchangeCodes: string list) (job: JsonElement) : Result<Listing, SecurityError> =
        match job.TryGetProperty "data" with
        | true, data when data.ValueKind = JsonValueKind.Array ->
            let listings =
                data.EnumerateArray()
                |> Seq.choose (fun entry ->
                    match tryText "exchCode" entry, tryText "name" entry, tryText "ticker" entry with
                    | Some code, Some name, Some ticker -> Some { Name = name; Ticker = ticker; ExchangeCode = code; SecurityType = tryText "securityType" entry }
                    | _ -> None)
                |> List.ofSeq

            exchangeCodes
            |> List.tryPick (fun code -> listings |> List.tryFind (fun listing -> listing.ExchangeCode = code))
            |> function
                | Some listing -> Ok listing
                | None -> Error(NotFound isin)
        | _ -> Error(NotFound isin)

    /// Asks the listing service for up to listingBatchSize ISINs at once, each with the exchange
    /// codes its listing may be taken from. Returns one result per job, in order.
    let fetchListings (sources: SecuritySources) (jobs: (Isin * string list) list) : Result<Listing, SecurityError> list =
        let body =
            JsonSerializer.Serialize(
                jobs |> List.map (fun (isin, _) -> {| idType = "ID_ISIN"; idValue = Isin.value isin |}) |> Array.ofList
            )

        use request =
            new HttpRequestMessage(HttpMethod.Post, sources.OpenFigiUrl.TrimEnd('/') + "/v3/mapping")

        request.Content <- new StringContent(body, Text.Encoding.UTF8, "application/json")

        let failAll (error: Isin -> SecurityError) = jobs |> List.map (fun (isin, _) -> Error(error isin))

        match send sources.Timeout request with
        | Error error -> failAll error
        | Ok payload ->
            try
                use document = JsonDocument.Parse payload
                let root = document.RootElement

                if root.ValueKind <> JsonValueKind.Array || root.GetArrayLength() < jobs.Length then
                    failAll (fun isin -> ParseFailed(isin, "the listing answer does not match the request"))
                else
                    jobs |> List.mapi (fun index (isin, exchangeCodes) -> listingOf isin exchangeCodes root[index])
            with error ->
                failAll (fun isin -> ParseFailed(isin, error.Message))
    /// Whether the quote's field is left out or null.
    let private isBlank (name: string) (meta: JsonElement) =
        match meta.TryGetProperty name with
        | true, property -> property.ValueKind = JsonValueKind.Null
        | _ -> true

    /// Converts a quoted price to its supported currency, turning pence into pounds.
    let private priceOf (isin: Isin) (currencyText: string) (rawPrice: decimal) : Result<Price * Currency, SecurityError> =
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

            match Price.parse (rounded.ToString(CultureInfo.InvariantCulture)) with
            | Ok parsed -> Ok(parsed, currency)
            | Error reason -> Error(ParseFailed(isin, reason)))

    /// The last daily close in the chart result. Days without a trade have a null close.
    let private latestClose (result: JsonElement) : decimal option =
        match result.TryGetProperty "indicators" with
        | true, indicators ->
            match indicators.TryGetProperty "quote" with
            | true, quotes when quotes.ValueKind = JsonValueKind.Array && quotes.GetArrayLength() > 0 ->
                match quotes[0].TryGetProperty "close" with
                | true, closes when closes.ValueKind = JsonValueKind.Array ->
                    closes.EnumerateArray()
                    |> Seq.filter (fun close -> close.ValueKind = JsonValueKind.Number)
                    |> Seq.map (fun close -> close.GetDecimal())
                    |> Seq.tryLast
                | _ -> None
            | _ -> None
        | _ -> None

    /// Asks the quote service for a symbol's price. Returns the price and its supported currency,
    /// or None when the service knows the symbol but has neither a price nor a currency for it,
    /// together with the long name the service reports, when it reports one.
    let fetchQuoteAndName
        (sources: SecuritySources)
        (isin: Isin)
        (symbol: string)
        : Result<(Price * Currency) option * string option, SecurityError> =
        use request =
            new HttpRequestMessage(
                HttpMethod.Get,
                sprintf "%s/v8/finance/chart/%s?range=1mo&interval=1d" (sources.YahooUrl.TrimEnd('/')) (Uri.EscapeDataString symbol)
            )

        send sources.Timeout request
        |> Result.mapError (fun error -> error isin)
        |> Result.bind (fun payload ->
            try
                use document = JsonDocument.Parse payload

                let quoted =
                    match document.RootElement.TryGetProperty "chart" with
                    | true, chart ->
                        match chart.TryGetProperty "result" with
                        | true, result when result.ValueKind = JsonValueKind.Array && result.GetArrayLength() > 0 ->
                            match result[0].TryGetProperty "meta" with
                            | true, meta when meta.ValueKind = JsonValueKind.Object -> Some(meta, latestClose result[0])
                            | _ -> None
                        | _ -> None
                    | _ -> None

                let incomplete = Error(ParseFailed(isin, "the quote has no currency or price"))

                match quoted with
                | Some(meta, close) ->
                    let longName = tryText "longName" meta

                    match tryText "currency" meta, close with
                    | Some currency, Some price ->
                        priceOf isin currency price |> Result.map (fun quoted -> Some quoted, longName)
                    | None, None when isBlank "currency" meta -> Ok(None, longName)
                    | _ -> incomplete
                | None -> incomplete
            with error ->
                Error(ParseFailed(isin, error.Message)))

    /// Asks the quote service for a symbol's price, as fetchQuoteAndName does without the name.
    let fetchQuote (sources: SecuritySources) (isin: Isin) (symbol: string) : Result<(Price * Currency) option, SecurityError> =
        fetchQuoteAndName sources isin symbol |> Result.map fst

    /// Guesses a category from the listing's security type and the quote's long name. Keywords
    /// are matched as whole words, without regard to case, only for exchange-traded products, so a stock named
    /// for gold stays a stock. The first matching rule wins.
    let guessCategory (securityType: string option) (longName: string option) : Category option =
        let has (words: string list) =
            longName
            |> Option.exists (fun name ->
                words
                |> List.exists (fun word ->
                    Text.RegularExpressions.Regex.IsMatch(
                        name,
                        @"\b" + Text.RegularExpressions.Regex.Escape word + @"\b",
                        Text.RegularExpressions.RegexOptions.IgnoreCase ||| Text.RegularExpressions.RegexOptions.CultureInvariant
                    )))

        match securityType with
        | Some("Common Stock" | "ADR" | "Depositary Receipt") -> Some Stocks
        | Some "ETP" when has [ "Bond"; "Govt"; "Treasury" ] -> Some Bonds
        | Some "ETP" when has [ "Gold" ] -> Some Gold
        | Some "ETP" when has [ "Managed Futures"; "Trend" ] -> Some Cta
        | Some "ETP" when has [ "Money Market"; "Liquidity" ] -> Some Cash
        | Some "ETP" -> Some Stocks
        | _ -> None

module Securities =
    let schemaScript: string =
        let assembly = Assembly.GetExecutingAssembly()

        use stream =
            assembly.GetManifestResourceStream("SavingsTracker.Securities.Schema.sql")
            |> Option.ofObj
            |> Option.defaultWith (fun () -> failwith "The Securities schema resource is missing.")

        use reader = new IO.StreamReader(stream)
        reader.ReadToEnd()

    /// The category a stored code names; None for a missing or unknown code.
    let private categoryOfCode (code: string) : Category option =
        match code with
        | "Cash" -> Some Cash
        | "Bonds" -> Some Bonds
        | "Stocks" -> Some Stocks
        | "Gold" -> Some Gold
        | "Cta" -> Some Cta
        | _ -> None

    /// The code a category is stored as.
    let private categoryCode (category: Category) : string =
        match category with
        | Cash -> "Cash"
        | Bonds -> "Bonds"
        | Stocks -> "Stocks"
        | Gold -> "Gold"
        | Cta -> "Cta"

    let private ofRow (row: Row) : Security option =
        let quote =
            match Sql.optionalText "currency" row with
            | None -> Some Unquoted
            | Some currencyText ->
                match Sql.optionalText "price" row, Currency.parse currencyText with
                | Some priceText, Ok currency ->
                    match Price.parse priceText with
                    | Ok price -> Some(Priced(price, currency, Sql.date (Sql.text "on_date" row)))
                    | Error _ -> None
                | _ -> None

        match Isin.parse (Sql.text "isin" row), quote with
        | Ok isin, Some quote ->
            Some
                {
                    Isin = isin
                    Name = Sql.text "name" row
                    Quote = quote
                    Category = Sql.optionalText "category" row |> Option.bind categoryOfCode
                }
        | _ -> None

    let read (database: Query) (isin: Isin) : Security option =
        database.querySingle (
            """select s.isin, s.name, s.currency, s.category, p.on_date, p.price
               from se_security s
               left join se_price p on p.isin = s.isin
               where s.isin = @isin
               order by p.on_date desc
               limit 1""",
            [ "@isin", Sql.value (Isin.value isin) ]
        )
        |> Option.bind ofRow

    let readMany (database: Query) (isins: Isin list) : Map<Isin, Security> =
        isins
        |> List.choose (fun isin -> read database isin |> Option.map (fun security -> isin, security))
        |> Map.ofList

    let list (database: Query) : Security list =
        database.query (
            """select s.isin, s.name, s.currency, s.category, p.on_date, p.price
               from se_security s
               left join se_price p
                 on p.isin = s.isin
                and p.on_date = (select max(latest.on_date) from se_price latest where latest.isin = s.isin)
               order by s.name, s.isin""",
            []
        )
        |> List.choose ofRow

    let categorise
        (send: Database -> SecurityCategorised -> Result<unit, DatabaseError>)
        (database: Database)
        (isin: Isin)
        (category: Category)
        : Result<unit, CategoryError> =
        match
            database.querySingle (
                "select category from se_security where isin = @isin",
                [ "@isin", Sql.value (Isin.value isin) ]
            )
        with
        | None -> Error(UnknownSecurity isin)
        | Some row ->
            if Sql.optionalText "category" row |> Option.bind categoryOfCode = Some category then
                Ok()
            else
                database.execute (
                    "update se_security set category = @category where isin = @isin",
                    [
                        "@category", Sql.value (categoryCode category)
                        "@isin", Sql.value (Isin.value isin)
                    ]
                )
                |> ignore

                match send database { Isin = isin; Category = category } with
                | Ok() -> Ok()
                | Error error -> Error(CategoryError.MessageNotStored error)

    /// Writes a fetched security and commits. A quoted one gets its first price, which is
    /// announced first. When another caller stored the security during the fetch, that one is returned
    /// and nothing is written or announced.
    let private store
        (bus: MessageBus)
        (connection: Connection)
        (today: DateOnly)
        (isin: Isin)
        (listing: Listing)
        (quoted: (Price * Currency) option)
        (category: Category option)
        : Result<Security, SecurityError> =
        let work = connection.beginTransaction ()

        let rollBack () =
            try
                work.rollback ()
            with _ ->
                ()

        let insert () : Result<Security, DatabaseError> =
            work.Database.execute (
                """insert into se_security (isin, name, ticker, exch_code, currency, checked_on, category)
                   values (@isin, @name, @ticker, @exchange, @currency, @today, @category)""",
                [
                    "@isin", Sql.value (Isin.value isin)
                    "@name", Sql.value listing.Name
                    "@ticker", Sql.value listing.Ticker
                    "@exchange", Sql.value listing.ExchangeCode
                    "@currency", Sql.value (quoted |> Option.map (snd >> Currency.code) |> Option.toObj)
                    "@today", Sql.value (Sql.dateText today)
                    "@category", Sql.value (category |> Option.map categoryCode |> Option.toObj)
                ]
            )
            |> ignore

            let announced =
                match quoted with
                | None -> Ok Unquoted
                | Some(price, currency) ->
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

                    bus.send work.Database update |> Result.map (fun () -> Priced(price, currency, today))

            let announcedWithCategory =
                announced
                |> Result.bind (fun quote ->
                    match category with
                    | None -> Ok quote
                    | Some guessed ->
                        let categorised: SecurityCategorised = { Isin = isin; Category = guessed }
                        bus.send work.Database categorised |> Result.map (fun () -> quote))

            announcedWithCategory
            |> Result.map (fun quote -> { Isin = isin; Name = listing.Name; Quote = quote; Category = category })

        try
            match read work.Database isin with
            | Some stored ->
                rollBack ()
                Ok stored
            | None ->
                match insert () with
                | Ok security ->
                    work.commit ()
                    Ok security
                | Error(DatabaseError reason) ->
                    rollBack ()
                    Error(StorageFailed(isin, reason))
        with error ->
            rollBack ()
            Error(StorageFailed(isin, error.Message))

    /// Fetches and stores every given ISIN that is not stored yet, each in its own unit of work,
    /// and returns one result per distinct ISIN in order of first appearance.
    let private resolveEach
        (sources: SecuritySources)
        (bus: MessageBus)
        (connection: Connection)
        (isins: Isin list)
        : (Isin * Result<Security, SecurityError>) list =
        let distinct = List.distinct isins

        let stored =
            distinct
            |> List.map (fun isin ->
                isin,
                try
                    Ok(read (Connection.readDatabase connection) isin)
                with error ->
                    Error(StorageFailed(isin, error.Message)))

        // The unstored ISINs whose prefix has an exchange list are looked up, ten per request.
        let listings =
            stored
            |> List.choose (fun (isin, found) ->
                match found, Services.exchangesFor isin with
                | Ok None, Some exchangeCodes -> Some(isin, exchangeCodes)
                | _ -> None)
            |> List.chunkBySize Services.listingBatchSize
            |> List.collect (fun batch ->
                List.zip (List.map fst batch) (Services.fetchListings sources batch))
            |> Map.ofList

        let today = DateOnly.FromDateTime DateTime.Today

        stored
        |> List.map (fun (isin, found) ->
            let outcome =
                match found with
                | Error error -> Error error
                | Ok(Some security) -> Ok security
                | Ok None ->
                    match Map.tryFind isin listings with
                    | None -> Error(NotFound isin)
                    | Some(Error error) -> Error error
                    | Some(Ok listing) ->
                        match Services.quoteSuffix listing.ExchangeCode with
                        | None -> Error(NotFound isin)
                        | Some suffix ->
                            Services.fetchQuoteAndName sources isin (Services.quoteSymbol suffix listing.Ticker)
                            |> Result.bind (fun (quoted, longName) ->
                                store bus connection today isin listing quoted (Services.guessCategory listing.SecurityType longName))

            isin, outcome)

    let resolve (sources: SecuritySources) (bus: MessageBus) (connection: Connection) (isin: Isin) : Result<Security, SecurityError> =
        resolveEach sources bus connection [ isin ] |> List.exactlyOne |> snd

    let resolveMany
        (sources: SecuritySources)
        (bus: MessageBus)
        (connection: Connection)
        (isins: Isin list)
        : Result<Security list, SecurityError list> =
        let outcomes = resolveEach sources bus connection isins |> List.map snd

        match List.choose (function Error error -> Some error | Ok _ -> None) outcomes with
        | [] -> Ok(List.choose (function Ok security -> Some security | Error _ -> None) outcomes)
        | errors -> Error errors

    /// What a refresh needs to know about a stored security.
    type private StoredQuote =
        {
            Isin: Isin
            Ticker: string
            ExchangeCode: string
            Currency: Currency
            CheckedOn: DateOnly
        }

    /// A stored security as a refresh sees it: one with a price to refresh, or one without a quote.
    type private Stored =
        | Refreshable of StoredQuote
        | NeverQuoted of Isin

    let private storedQuote (connection: Connection) (isin: Isin) : Stored option =
        (Connection.readDatabase connection).querySingle (
            "select ticker, exch_code, currency, checked_on from se_security where isin = @isin",
            [ "@isin", Sql.value (Isin.value isin) ]
        )
        |> Option.bind (fun row ->
            match Sql.optionalText "currency" row with
            | None -> Some(NeverQuoted isin)
            | Some currencyText ->
                match Currency.parse currencyText with
                | Ok currency ->
                    Some(
                        Refreshable
                            {
                                Isin = isin
                                Ticker = Sql.text "ticker" row
                                ExchangeCode = Sql.text "exch_code" row
                                Currency = currency
                                CheckedOn = Sql.date (Sql.text "checked_on" row)
                            }
                    )
                | Error _ -> None)

    /// Records a fetched price: moves checked_on to today and, when the price changed, writes the
    /// price row and announces it, all in one unit of work. Returns whether the price changed. The
    /// comparison is made here, because another refresh may have stored a price during the download.
    let private recordQuote
        (bus: MessageBus)
        (connection: Connection)
        (today: DateOnly)
        (stored: StoredQuote)
        (price: Price)
        : Result<bool, SecurityError> =
        let work = connection.beginTransaction ()

        let rollBack () =
            try
                work.rollback ()
            with _ ->
                ()

        let latestStored () : string option =
            work.Database.querySingle (
                "select price from se_price where isin = @isin order by on_date desc limit 1",
                [ "@isin", Sql.value (Isin.value stored.Isin) ]
            )
            |> Option.map (Sql.text "price")

        try
            work.Database.execute (
                "update se_security set checked_on = @today where isin = @isin",
                [ "@today", Sql.value (Sql.dateText today); "@isin", Sql.value (Isin.value stored.Isin) ]
            )
            |> ignore

            if latestStored () = Some(Sql.priceText price) then
                work.commit ()
                Ok false
            else
                work.Database.execute (
                    """insert into se_price (isin, on_date, price) values (@isin, @today, @price)
                       on conflict (isin, on_date) do update set price = @price""",
                    [
                        "@isin", Sql.value (Isin.value stored.Isin)
                        "@today", Sql.value (Sql.dateText today)
                        "@price", Sql.value (Sql.priceText price)
                    ]
                )
                |> ignore

                let update: PriceUpdated =
                    { Isin = stored.Isin; Price = price; Currency = stored.Currency; PricedOn = today }

                match bus.send work.Database update with
                | Ok() ->
                    work.commit ()
                    Ok true
                | Error(DatabaseError reason) ->
                    rollBack ()
                    Error(StorageFailed(stored.Isin, reason))
        with error ->
            rollBack ()
            Error(StorageFailed(stored.Isin, error.Message))

    let refreshPrices
        (sources: SecuritySources)
        (bus: MessageBus)
        (connection: Connection)
        (today: DateOnly)
        (isins: Isin list)
        : RefreshReport =
        let lookups =
            List.distinct isins
            |> List.map (fun isin ->
                isin,
                try
                    Ok(storedQuote connection isin)
                with error ->
                    Error(StorageFailed(isin, error.Message)))

        let unknown =
            lookups
            |> List.choose (fun (isin, lookup) ->
                match lookup with
                | Ok None -> Some(NotFound isin)
                | Error error -> Some error
                | Ok(Some _) -> None)

        let known =
            lookups
            |> List.choose (fun (_, lookup) ->
                match lookup with
                | Ok(Some(Refreshable stored)) -> Some stored
                | _ -> None)

        let unquoted =
            lookups
            |> List.choose (fun (_, lookup) ->
                match lookup with
                | Ok(Some(NeverQuoted isin)) -> Some isin
                | _ -> None)

        let alreadyChecked, due = known |> List.partition (fun stored -> stored.CheckedOn >= today)

        // The securities checked longest ago go first, so a run cut short by throttling leaves the
        // freshest ones for last.
        let ordered = due |> List.sortBy (fun stored -> stored.CheckedOn, Isin.value stored.Isin)

        let refreshOne (stored: StoredQuote) : Result<bool, SecurityError> =
            match Services.quoteSuffix stored.ExchangeCode with
            | None -> Error(NotFound stored.Isin)
            | Some suffix ->
                Services.fetchQuote sources stored.Isin (Services.quoteSymbol suffix stored.Ticker)
                |> Result.bind (function
                    | None -> Error(ParseFailed(stored.Isin, "the quote has no currency or price"))
                    | Some(_, currency) when currency <> stored.Currency ->
                        Error(
                            ParseFailed(
                                stored.Isin,
                                sprintf "the quote currency %s differs from the stored %s" (Currency.code currency) (Currency.code stored.Currency)
                            )
                        )
                    | Some(price, _) -> recordQuote bus connection today stored price)

        let rec run (remaining: StoredQuote list) (report: RefreshReport) : RefreshReport =
            match remaining with
            | [] -> report
            | stored :: rest ->
                match refreshOne stored with
                | Ok true -> run rest { report with Updated = report.Updated @ [ stored.Isin ] }
                | Ok false -> run rest { report with Unchanged = report.Unchanged @ [ stored.Isin ] }
                | Error(Throttled isin) ->
                    // The quote service is limiting requests, so the rest wait for the next run.
                    {
                        report with
                            Failed = report.Failed @ [ Throttled isin ]
                            NotAttempted = rest |> List.map (fun other -> other.Isin)
                    }
                | Error error -> run rest { report with Failed = report.Failed @ [ error ] }

        run
            ordered
            {
                Updated = []
                Unchanged = []
                AlreadyChecked = alreadyChecked |> List.map (fun stored -> stored.Isin)
                Unquoted = unquoted
                NotAttempted = []
                Failed = unknown
            }
