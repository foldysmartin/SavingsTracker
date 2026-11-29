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
                [ sprintf "The sell of %s takes %d more shares than the account holds (%d)." (Isin.value isin) shortfall (Quantity.value owned) ]
            | VersionConflict(expected, actual) ->
                [ sprintf "The account changed during the import (expected %d, found %d)." expected actual ]
            | Storage reason -> [ reason ])

/// The banner above the securities table reporting how the last import went.
module Banner =
    /// The green banner carrying one line of text.
    let success (message: string) : XmlNode =
        div [ _class "mb-6 rounded border border-green-300 bg-green-50 px-4 py-3 text-green-900" ] [ str message ]

    /// The banner for a finished import: the inserted count, why nothing was inserted, or the
    /// failures with their reasons. ``accountExists`` says whether the account had rows already,
    /// which is what separates "nothing new" from "the account was never created".
    let importOutcome (accountExists: bool) (outcome: Result<int, ImportError list>) : XmlNode =
        match outcome with
        | Ok inserted when inserted > 0 -> success (sprintf "Imported %d transactions." inserted)
        | Ok _ when accountExists -> success "No new transactions."
        | Ok _ -> success "No transactions were imported, so the account was not created."
        | Error errors ->
            div [ _class "mb-6 rounded border border-red-300 bg-red-50 px-4 py-3 text-red-900" ] (
                [ p [ _class "font-semibold" ] [ str "Import failed." ] ]
                @ [ ul [ _class "mt-2 list-disc pl-5" ] (errors |> ImportText.failureLines |> List.map (fun line -> li [] [ str line ])) ]
            )
