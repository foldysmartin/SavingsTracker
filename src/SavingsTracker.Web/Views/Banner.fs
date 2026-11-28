namespace Views

open System
open System.Globalization
open Giraffe.ViewEngine
open SavingsTracker.Avanza.Import
open SavingsTracker.Shared

/// The text the import banner shows, in the wording the page has always used.
module ImportText =
    /// One line per failure.
    let failureLines (errors: ImportError list) : string list =
        errors
        |> List.collect (function
            | ParseFailed parseErrors ->
                parseErrors |> List.map (fun error -> sprintf "rad %d: %s" error.Line error.Reason)
            | UnattachableAdr(isin, date) ->
                [ sprintf "ADR-avgift utan utdelning för %s den %s" (Isin.value isin) (date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) ]
            | RedemptionDisagreement(isin, date, field) ->
                [ sprintf "Inlösen stämmer inte för %s den %s (%s)" (Isin.value isin) (date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) field ]
            | ImportError.CurrencyMismatch _ -> [ "Valutorna stämmer inte överens" ]
            | Oversell(isin, owned, shortfall) ->
                [ sprintf "Försäljningen av %s överstiger innehavet med %d aktier (innehav %d)" (Isin.value isin) shortfall (Quantity.value owned) ]
            | VersionConflict(expected, actual) ->
                [ sprintf "Importen krockade med en annan ändring (%d mot %d)" expected actual ]
            | Storage reason -> [ reason ])

/// The banner above the securities table reporting how the last import went.
module Banner =
    /// The banner for a finished import: the inserted count, or the failures with their reasons.
    let importOutcome (outcome: Result<int, ImportError list>) : XmlNode =
        match outcome with
        | Ok inserted ->
            div [ _class "mb-6 rounded border border-green-300 bg-green-50 px-4 py-3 text-green-900" ] [
                str (sprintf "Importerade %d transaktioner." inserted)
            ]
        | Error errors ->
            div [ _class "mb-6 rounded border border-red-300 bg-red-50 px-4 py-3 text-red-900" ] (
                [ p [ _class "font-semibold" ] [ str "Importen misslyckades." ] ]
                @ [ ul [ _class "mt-2 list-disc pl-5" ] (errors |> ImportText.failureLines |> List.map (fun line -> li [] [ str line ])) ]
            )
