namespace SavingsTracker.Securities

open System
open System.Globalization
open System.Reflection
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
