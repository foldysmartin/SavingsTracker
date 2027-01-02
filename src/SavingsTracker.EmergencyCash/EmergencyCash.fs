namespace SavingsTracker.EmergencyCash

open System
open System.Globalization
open System.Reflection
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Overview
open SavingsTracker.Securities

type EmergencyCashError =
    | UnsupportedCurrency of Currency
    | NegativeAmount of Money

module EmergencyCash =
    let schemaScript: string =
        let assembly = Assembly.GetExecutingAssembly()

        use stream =
            assembly.GetManifestResourceStream("SavingsTracker.EmergencyCash.Schema.sql")
            |> Option.ofObj
            |> Option.defaultWith (fun () -> failwith "The EmergencyCash schema resource is missing.")

        use reader = new IO.StreamReader(stream)
        reader.ReadToEnd()

    /// An amount in SEK of at most two decimals.
    let private sek (amount: decimal) : Money =
        Money.parse SEK (amount.ToString(CultureInfo.InvariantCulture))
        |> Result.defaultWith invalidOp

    /// The parameter @user, which names one user.
    let private userParameter (user: NormalizedName) : string * obj = "@user", NormalizedName.value user :> obj

    let save (database: Database) (user: NormalizedName) (amount: Money) : Result<unit, EmergencyCashError> =
        match Money.currency amount with
        | SEK when Money.value amount < 0m -> Error(NegativeAmount amount)
        | SEK ->
            database.execute (
                """insert into ec_emergency_cash (user_name, amount) values (@user, @amount)
                   on conflict (user_name) do update set amount = @amount""",
                [ userParameter user; "@amount", int64 (Money.value amount * 100m) :> obj ]
            )
            |> ignore

            Ok()
        | other -> Error(UnsupportedCurrency other)

    let read (database: Query) (user: NormalizedName) : Money =
        database.querySingle ("select amount from ec_emergency_cash where user_name = @user", [ userParameter user ])
        |> Option.map (fun row -> Convert.ToDecimal(row.["amount"], CultureInfo.InvariantCulture) / 100m)
        |> Option.defaultValue 0m
        |> sek

    /// The part of the emergency cash that the Cash bucket can cover.
    let private excludedFrom (cash: Money) (emergencyCash: Money) : Money =
        sek (min (Money.value emergencyCash) (max (Money.value cash) 0m))

    let adjust (database: Query) (user: NormalizedName) (allocation: Allocation) : Allocation =
        let cash = allocation.Categories.Cash.Value
        let excluded = read database user |> excludedFrom cash

        let withoutExcluded (amount: Money) : Money =
            Money.subtract amount excluded
            |> Result.defaultWith (fun error -> invalidOp (sprintf "The allocation is not in SEK: %A" error))

        let total = withoutExcluded allocation.Total

        let holding (value: Money) : Holding =
            {
                Value = value
                Share = if Money.value total = 0m then 0m else Money.value value / Money.value total
            }

        {
            Categories =
                CategoryTable.init (fun category ->
                    match category with
                    | Cash -> holding (withoutExcluded cash)
                    | other -> holding (CategoryTable.get other allocation.Categories).Value)
            Uncategorised = holding allocation.Uncategorised.Value
            Total = total
        }
