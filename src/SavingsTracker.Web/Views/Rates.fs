namespace Views

open System.Globalization
open Giraffe.ViewEngine
open SavingsTracker.Rates
open SavingsTracker.Shared

/// The rates page: one row per supported currency with its rate against the stored base, the date
/// of the last refresh, and the form that refreshes on demand.
module Rates =
    /// The currencies the page lists, in the order it shows them.
    let private currencies = [ EUR; USD; GBP; SEK ]

    /// One row: the currency's code and its rate against the base, or a dash when the snapshot has
    /// no rate for it.
    let private rateRow (rates: ExchangeRates option) (currency: Currency) : XmlNode =
        let rateText =
            match rates with
            | None -> "—"
            | Some snapshot ->
                match snapshot.Convert(Money.parse currency "1.00" |> Result.defaultWith (fun reason -> invalidOp reason)) with
                | Ok converted -> (Money.value converted).ToString("N2", CultureInfo.InvariantCulture)
                | Error _ -> "—"

        tr [ _class "border-b border-gray-200" ] [
            td [ _class "py-2 pr-4 font-semibold" ] [ str (Currency.code currency) ]
            td [ _class "py-2 pr-4" ] [ str rateText ]
        ]

    /// The red banner reporting why a refresh failed.
    let refreshFailed (reason: string) : XmlNode =
        div [ _class "mb-6 rounded border border-red-300 bg-red-50 px-4 py-3 text-red-900" ] [ str reason ]

    /// The green banner reporting a refresh that already had the day's snapshot.
    let alreadyUpToDate: XmlNode =
        div [ _class "mb-6 rounded border border-green-300 bg-green-50 px-4 py-3 text-green-900" ] [
            str "Already up to date."
        ]

    /// Renders the rates page. ``rates`` is the stored snapshot, or None when none exists; the
    /// page still offers the refresh form in that case. ``banner`` sits above the table.
    let ratesPage (rates: ExchangeRates option) (token: string) (banner: XmlNode option) : XmlNode =
        let refreshedLine =
            match rates with
            | Some snapshot ->
                p [ _class "mb-6 text-sm text-gray-600" ] [
                    str (sprintf "Last refreshed: %s" (snapshot.OnDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))
                ]
            | None -> p [ _class "mb-6 text-sm text-gray-600" ] [ str "Last refreshed: never" ]

        let table =
            if Option.isNone rates then
                [ p [ _class "text-gray-600" ] [ str "No exchange rates yet. Refresh to fetch them." ] ]
            else
                [
                    table [ _class "w-full border-collapse text-left text-sm" ] [
                        thead [] [
                            tr [ _class "border-b border-gray-300 text-gray-700" ] [
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Currency" ]
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Rate in EUR" ]
                            ]
                        ]
                        tbody [] (currencies |> List.map (rateRow rates))
                    ]
                ]

        let refreshForm =
            form [ _method "post"; _action "/rates/refresh"
                   _class "mb-8 flex flex-col gap-3 rounded border border-gray-300 bg-white p-4" ] [
                input [ _type "hidden"; _name "__RequestVerificationToken"; _value token ]
                button [ _type "submit"
                         _class "self-start rounded bg-gray-900 px-4 py-2 text-sm font-semibold text-white hover:bg-gray-700" ] [
                    str "Refresh now"
                ]
            ]

        Layout.layout "Exchange rates" (
            [ h1 [ _class "mb-6 text-4xl font-extrabold tracking-tight text-gray-900" ] [ str "Exchange rates" ] ]
            @ (banner |> Option.toList)
            @ [ refreshedLine; refreshForm ]
            @ table
        )
