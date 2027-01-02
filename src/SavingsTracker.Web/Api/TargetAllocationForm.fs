namespace Api

open System
open System.Globalization
open Microsoft.AspNetCore.Http
open SavingsTracker.Securities
open SavingsTracker.Shared

/// Reads the target allocation form, whose shares are typed in percent.
module TargetAllocationForm =
    /// The text posted for each category. A field the form does not carry is empty.
    let postedTexts (form: IFormCollection) : CategoryTable<string> =
        CategoryTable.init (fun category -> string form[Views.TargetAllocation.fieldName category])

    /// The number a field holds, or None for text that is not one. A blank field is zero, and a comma is
    /// a decimal point.
    let private parsePercent (text: string) : decimal option =
        if String.IsNullOrWhiteSpace text then
            Some 0m
        else
            match
                Decimal.TryParse(
                    text.Trim().Replace(',', '.'),
                    NumberStyles.AllowLeadingSign ||| NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture
                )
            with
            | true, percent -> Some percent
            | false, _ -> None

    let private parseShare (category: Category) (text: string) : Result<NonNegative<Percentage>, string> =
        let label = Views.Securities.categoryLabel category

        match parsePercent text with
        | None -> Error(sprintf "The target for %s is not a number: %s" label text)
        | Some percent ->
            NonNegative.tryCreate (Percentage.ofRatio percent 100m)
            |> Result.mapError (fun _ -> sprintf "The target for %s cannot be less than zero." label)

    /// The target the texts describe, or why the first bad field in the order of the form cannot be used.
    let parse (texts: CategoryTable<string>) : Result<CategoryTable<NonNegative<Percentage>>, string> =
        let addShare shares category =
            CategoryTable.get category texts
            |> parseShare category
            |> Result.map (fun share -> Map.add category share shares)

        Views.TargetAllocation.categories
        |> List.fold (fun read category -> read |> Result.bind (fun shares -> addShare shares category)) (Ok Map.empty)
        |> Result.map (fun shares -> CategoryTable.init (fun category -> Map.find category shares))
