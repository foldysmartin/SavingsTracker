namespace SavingsTracker.Tests

open System.Globalization
open SavingsTracker.Shared
open SavingsTracker.Overview
open SavingsTracker.Securities

/// Reads the lists that scenarios describe allocations with, such as "Stocks 1000, Cash 3000".
module BucketLists =
    let money (currency: string) (amount: string) : Money =
        Currency.parse currency
        |> Result.bind (fun parsed -> Money.parse parsed amount)
        |> Result.defaultWith failwith

    let number (text: string) : decimal =
        System.Decimal.Parse(text, CultureInfo.InvariantCulture)

    /// A share as a decimal or as a fraction, which is exact for thirds.
    let share (text: string) : decimal =
        match text.Split '/' with
        | [| dividend; divisor |] -> number dividend / number divisor
        | _ -> number text

    /// What a list such as "Stocks 1000, Cash 3000" holds for each bucket. A bucket it leaves out is zero.
    let bucketsOf (parse: string -> decimal) (text: string) : string -> decimal =
        let listed =
            text.Split ", "
            |> Array.map (fun entry ->
                match entry.Split ' ' with
                | [| bucket; amount |] -> bucket, parse amount
                | _ -> failwithf "Not a bucket and an amount: %s" entry)
            |> Map.ofArray

        fun bucket -> listed |> Map.tryFind bucket |> Option.defaultValue 0m

    let bucketNames = [ "Cash"; "Bonds"; "Stocks"; "Gold"; "Cta"; "Uncategorised" ]

    /// The full allocation of a user who holds the listed values.
    let allocationIn (currency: string) (values: string) : Allocation =
        let valueOf = bucketsOf number values
        let total = bucketNames |> List.sumBy valueOf

        let holding (bucket: string) : Holding =
            let value = valueOf bucket

            {
                Value = money currency (value.ToString CultureInfo.InvariantCulture)
                Share = Percentage.ofRatio value total
            }

        {
            Categories = CategoryTable.init (fun category -> holding (string category))
            Uncategorised = holding "Uncategorised"
            Total = money currency (total.ToString CultureInfo.InvariantCulture)
        }
