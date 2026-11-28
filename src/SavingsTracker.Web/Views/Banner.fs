namespace Views

open System
open System.Globalization
open Giraffe.ViewEngine
open SavingsTracker.Avanza.Import
open SavingsTracker.Shared

/// The English text the import banner shows for each failure.
module ImportText =
    /// One line per failure.
    let failureLines (errors: ImportError list) : string list =
        errors
        |> List.collect (function
            | ParseFailed parseErrors ->
                parseErrors |> List.map (fun error -> sprintf "Line %d: %s" error.Line error.Reason)
            | UnattachableAdr(isin, date) ->
                [ sprintf "ADR fee without a dividend for %s on %s" (Isin.value isin) (date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) ]
            | RedemptionDisagreement(isin, date, field) ->
                [ sprintf "Redemption mismatch for %s on %s (%s)" (Isin.value isin) (date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) field ]
            | ImportError.CurrencyMismatch _ -> [ "Currencies do not match." ]
            | Oversell(isin, owned, shortfall) ->
                [ sprintf "The sell of %s takes %d more shares than the broker holds (%d)." (Isin.value isin) shortfall (Quantity.value owned) ]
            | VersionConflict(expected, actual) ->
                [ sprintf "The broker changed during the import (expected %d, found %d)." expected actual ]
            | Storage reason -> [ reason ])

/// The banner above the securities table reporting how the last import went.
module Banner =
    /// The banner for a finished import: the inserted count, or the failures with their reasons.
    let importOutcome (outcome: Result<int, ImportError list>) : XmlNode =
        match outcome with
        | Ok inserted ->
            div [ _class "mb-6 rounded border border-green-300 bg-green-50 px-4 py-3 text-green-900" ] [
                str (sprintf "Imported %d transactions." inserted)
            ]
        | Error errors ->
            div [ _class "mb-6 rounded border border-red-300 bg-red-50 px-4 py-3 text-red-900" ] (
                [ p [ _class "font-semibold" ] [ str "Import failed." ] ]
                @ [ ul [ _class "mt-2 list-disc pl-5" ] (errors |> ImportText.failureLines |> List.map (fun line -> li [] [ str line ])) ]
            )
