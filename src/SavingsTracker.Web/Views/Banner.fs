namespace Views

open System
open System.Globalization
open Giraffe.ViewEngine
open SavingsTracker.Securities
open SavingsTracker.Avanza.Import
open SavingsTracker.Shared

/// The English text shown when a security cannot be resolved.
module SecurityText =
    let private reason (error: SecurityError) =
        match error with
        | SecurityError.NotFound _ -> "no listing was found for it"
        | SecurityError.UnsupportedCurrency(_, currency) -> sprintf "it is quoted in %s, which is not supported" currency
        | SecurityError.Throttled _ -> "the service is limiting requests"
        | SecurityError.FetchFailed(_, detail)
        | SecurityError.ParseFailed(_, detail) -> detail
        | SecurityError.StorageFailed(_, detail) -> sprintf "it could not be stored: %s" detail

    /// One line naming the security and why its price could not be refreshed. A refresh reports
    /// NotFound for a security that is not stored.
    let unrefreshedLine (isin: Isin) (error: SecurityError) : string =
        let why =
            match error with
            | SecurityError.NotFound _ -> "it is not known"
            | _ -> (reason error).TrimEnd '.'

        sprintf "The security %s could not be refreshed: %s." (Isin.value isin) why

    /// One line naming the security and why it could not be resolved.
    let unresolvedLine (isin: Isin) (error: SecurityError) : string =
        sprintf "The security %s could not be resolved: %s." (Isin.value isin) ((reason error).TrimEnd '.')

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
            | DuplicatesRemained -> [ "Some of these transactions already exist and could not be skipped." ]
            | Storage reason -> [ reason ]
            | UnresolvedSecurity(isin, error) -> [ SecurityText.unresolvedLine isin error ])

/// The banner above the securities table reporting how the last import went.
module Banner =
    /// The green banner carrying one line of text.
    let success (message: string) : XmlNode =
        div [ _class "mb-6 rounded border border-green-300 bg-green-50 px-4 py-3 text-green-900" ] [ str message ]

    /// The red banner carrying one line of text.
    let failure (message: string) : XmlNode =
        div [ _class "mb-6 rounded border border-red-300 bg-red-50 px-4 py-3 text-red-900" ] [ str message ]

    /// The banner for a change that is saved while the overview has not followed it yet.
    let stillUpdating: XmlNode =
        div [ _class "mb-6 rounded border border-amber-300 bg-amber-50 px-4 py-3 text-amber-900" ] [
            str "Saved. Totals are still updating; reload to see them."
        ]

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
