namespace SavingsTracker.Rates

open System
open System.Globalization
open System.Net.Http
open System.Reflection
open System.Xml.Linq
open SavingsTracker.Shared
open SavingsTracker.Persistence

type ExchangeRates =
    {
        OnDate: DateOnly
        BaseCurrency: Currency
        Convert: Money -> Money
    }

type RefreshError =
    | FetchFailed of reason: string
    | ParseFailed of reason: string
    | StorageFailed of reason: string

type ExchangeRatesRefreshed = { OnDate: DateOnly }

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

    let text name (row: Row) =
        match Map.tryFind name row with
        | Some(:? DBNull)
        | None -> failwithf "The result row has no %s value" name
        | Some value ->
            match Convert.ToString(value, CultureInfo.InvariantCulture) with
            | null -> failwithf "The %s column could not be read as text" name
            | text -> text

/// One day's rates against EUR, with a rate for every supported currency.
type private Snapshot =
    {
        Day: DateOnly
        RatesToEuro: CurrencyTable<decimal>
    }

module Rates =
    let schemaScript: string =
        let assembly = Assembly.GetExecutingAssembly()

        use stream =
            assembly.GetManifestResourceStream("SavingsTracker.Rates.Schema.sql")
            |> Option.ofObj
            |> Option.defaultWith (fun () -> failwith "The Rates schema resource is missing.")

        use reader = new IO.StreamReader(stream)
        reader.ReadToEnd()

    /// The rates used until a complete snapshot is stored. Their old date lets the first refresh
    /// still download.
    let private defaults: Snapshot =
        {
            Day = DateOnly(2000, 1, 1)
            RatesToEuro = { SEK = 11.00m; USD = 1.10m; EUR = 1m; GBP = 0.85m }
        }

    /// The latest stored snapshot that has a rate for every supported currency. The inner joins
    /// pass over a day that lacks one.
    let private latestSnapshot (database: Query) : Snapshot option =
        database.querySingle (
            """select sek.on_date as on_date, sek.rate as sek, usd.rate as usd, eur.rate as eur, gbp.rate as gbp
               from er_snapshot sek
               join er_snapshot usd on usd.on_date = sek.on_date and usd.quote = 'USD'
               join er_snapshot eur on eur.on_date = sek.on_date and eur.quote = 'EUR'
               join er_snapshot gbp on gbp.on_date = sek.on_date and gbp.quote = 'GBP'
               where sek.quote = 'SEK'
               order by sek.on_date desc limit 1""",
            []
        )
        |> Option.map (fun row ->
            let rate name = Sql.rate (Sql.text name row)

            {
                Day = Sql.date (Sql.text "on_date" row)
                RatesToEuro = { SEK = rate "sek"; USD = rate "usd"; EUR = rate "eur"; GBP = rate "gbp" }
            })

    /// Builds the conversions into baseCurrency from one snapshot.
    let private ratesInto (snapshot: Snapshot) (baseCurrency: Currency) : ExchangeRates =
        let rateOf currency = CurrencyTable.get currency snapshot.RatesToEuro

        let convert (money: Money) : Money =
            let converted = Money.value money * rateOf baseCurrency / rateOf (Money.currency money)
            let rounded = Math.Round(converted, 2, MidpointRounding.AwayFromZero)

            Money.parse baseCurrency (rounded.ToString CultureInfo.InvariantCulture)
            |> Result.defaultWith (fun reason -> invalidOp reason)

        { OnDate = snapshot.Day; BaseCurrency = baseCurrency; Convert = convert }

    let private parseFeed (payload: string) : Result<(Currency * decimal) list, string> =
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
                | true, _ ->
                    let quotes =
                        document.Descendants()
                        |> Seq.filter (fun element -> localName element = "Cube")
                        |> Seq.choose rateOf
                        |> List.ofSeq

                    Ok quotes
        with error ->
            Error error.Message

    /// The feed's quotes as a rate for every supported currency, or ParseFailed naming the ones it
    /// does not quote. The feed quotes against EUR, so it carries no EUR rate of its own.
    let private completeRates (quotes: (Currency * decimal) list) : Result<CurrencyTable<decimal>, RefreshError> =
        let quoted = Map.ofList quotes

        match quoted.TryFind USD, quoted.TryFind SEK, quoted.TryFind GBP with
        | Some usd, Some sek, Some gbp -> Ok { SEK = sek; USD = usd; EUR = 1m; GBP = gbp }
        | _ ->
            [ USD; SEK; GBP ]
            |> List.filter (fun currency -> not (quoted.ContainsKey currency))
            |> List.map Currency.code
            |> String.concat ", "
            |> sprintf "the feed does not quote %s"
            |> ParseFailed
            |> Error

    let private download (url: string) : Result<string, RefreshError> =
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

    let private store (database: Database) (snapshot: Snapshot) : unit =
        for currency in [ EUR; USD; SEK; GBP ] do
            database.execute (
                """insert into er_snapshot (on_date, quote, rate) values (@date, @quote, @rate)
                   on conflict (on_date, quote) do update set rate = @rate""",
                [
                    "@date", Sql.value (Sql.dateText snapshot.Day)
                    "@quote", Sql.value (Currency.code currency)
                    "@rate", Sql.value (Sql.rateText (CurrencyTable.get currency snapshot.RatesToEuro))
                ]
            )
            |> ignore

    /// The latest complete snapshot, when it is the given day's.
    let private snapshotOf (day: DateOnly) (database: Query) : Snapshot option =
        latestSnapshot database |> Option.filter (fun stored -> stored.Day = day)

    /// Stores the snapshot, sends the message and commits, in one unit of work. When another refresh
    /// has stored the day's snapshot meanwhile, returns that one and stores and sends nothing.
    /// Anything thrown is raised again once the unit of work is rolled back.
    let private publish
        (send: Database -> ExchangeRatesRefreshed -> Result<unit, DatabaseError>)
        (connection: Connection)
        (snapshot: Snapshot)
        : Result<Snapshot, RefreshError> =
        let work = connection.beginTransaction ()

        // A rollback that fails must not replace the failure being reported.
        let rollBack () =
            try
                work.rollback ()
            with _ ->
                ()

        try
            match snapshotOf snapshot.Day work.Database with
            | Some stored ->
                rollBack ()
                Ok stored
            | None ->
                store work.Database snapshot

                match send work.Database { OnDate = snapshot.Day } with
                | Ok() ->
                    work.commit ()
                    Ok snapshot
                | Error(DatabaseError reason) ->
                    rollBack ()
                    Error(StorageFailed reason)
        with _ ->
            rollBack ()
            reraise ()

    let exchangeRates (database: Query) (baseCurrency: Currency) : ExchangeRates =
        let snapshot = latestSnapshot database |> Option.defaultValue defaults
        ratesInto snapshot baseCurrency

    let refreshExchangeRates
        (url: string)
        (send: Database -> ExchangeRatesRefreshed -> Result<unit, DatabaseError>)
        (connection: Connection)
        : Result<ExchangeRates, RefreshError> =
        let today = DateOnly.FromDateTime DateTime.Today

        // The download and the parsing report their own failures, so what is caught here comes from
        // the database or from the send.
        try
            match snapshotOf today (Connection.readDatabase connection) with
            // The day's snapshot is already stored, so there is nothing to fetch or publish.
            | Some stored -> Ok(ratesInto stored EUR)
            | None ->
                download url
                |> Result.bind (parseFeed >> Result.mapError ParseFailed)
                |> Result.bind completeRates
                |> Result.bind (fun rates -> publish send connection { Day = today; RatesToEuro = rates })
                |> Result.map (fun snapshot -> ratesInto snapshot EUR)
        with error ->
            Error(StorageFailed error.Message)
