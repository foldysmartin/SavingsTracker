namespace SavingsTracker.TargetAllocation

open System
open System.Globalization
open System.Reflection
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Securities

type TargetAllocationError = SumNotWhole of sum: Percentage

module TargetAllocation =
    let schemaScript: string =
        let assembly = Assembly.GetExecutingAssembly()

        use stream =
            assembly.GetManifestResourceStream("SavingsTracker.TargetAllocation.Schema.sql")
            |> Option.ofObj
            |> Option.defaultWith (fun () -> failwith "The TargetAllocation schema resource is missing.")

        use reader = new IO.StreamReader(stream)
        reader.ReadToEnd()

    let private categories = [ Cash; Bonds; Stocks; Gold; Cta ]

    /// The text a category is stored as.
    let private codeOf (category: Category) : string =
        match category with
        | Cash -> "Cash"
        | Bonds -> "Bonds"
        | Stocks -> "Stocks"
        | Gold -> "Gold"
        | Cta -> "Cta"

    let private percentageOf (fraction: decimal) : Percentage = Percentage.ofRatio fraction 1m

    let private targetFraction (category: Category) (target: CategoryTable<NonNegative<Percentage>>) : decimal =
        CategoryTable.get category target |> NonNegative.value |> Percentage.fraction

    let save
        (database: Database)
        (target: CategoryTable<NonNegative<Percentage>>)
        : Result<unit, TargetAllocationError> =
        let sum = categories |> List.sumBy (fun category -> targetFraction category target)

        if sum <> 1m then
            Error(SumNotWhole(percentageOf sum))
        else
            for category in categories do
                database.execute (
                    """insert into ta_target (category, share) values (@category, @share)
                       on conflict (category) do update set share = @share""",
                    [
                        "@category", codeOf category :> obj
                        "@share", (targetFraction category target).ToString CultureInfo.InvariantCulture :> obj
                    ]
                )
                |> ignore

            Ok()

    /// Reads back a stored share. Throws when it is not a number or is below zero, because a guess would
    /// hide that the database is damaged.
    let private shareOf (code: string) (stored: string) : NonNegative<Percentage> =
        let unreadable () =
            invalidOp (sprintf "The stored target for %s is not a share: %s" code stored)

        match
            Decimal.TryParse(
                stored,
                NumberStyles.AllowLeadingSign ||| NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture
            )
        with
        | true, fraction ->
            NonNegative.tryCreate (percentageOf fraction)
            |> Result.defaultWith (fun _ -> unreadable ())
        | false, _ -> unreadable ()

    let read (database: Query) : CategoryTable<NonNegative<Percentage>> =
        let stored =
            database.query ("select category, share from ta_target", [])
            |> List.map (fun row -> string row.["category"], string row.["share"])
            |> Map.ofList

        CategoryTable.init (fun category ->
            let code = codeOf category

            match Map.tryFind code stored with
            | Some share -> shareOf code share
            | None -> invalidOp (sprintf "No target is stored for %s." code))
