namespace Views

open System.Globalization
open Giraffe.ViewEngine
open SavingsTracker.Broker
open SavingsTracker.Shared

/// The home page.
module Home =
    /// An amount with two decimals, matching the copy the page has always shown.
    let amountText (money: Money) : string =
        (Money.value money).ToString("N2", CultureInfo.GetCultureInfo "sv-SE")

    /// The cash figure with its currency code.
    let cashText (money: Money) : string =
        sprintf "%s %s" (amountText money) (Currency.code (Money.currency money))

    /// One securities table row. A fully exited position is greyed out.
    let private securityRow (security: Security) : XmlNode =
        let owned = Quantity.value security.Owned

        let rowClass =
            if owned = 0 then
                "border-b border-gray-200 text-gray-400"
            else
                "border-b border-gray-200"

        tr [ _class rowClass ] [
            td [ _class "py-2 pr-4 font-mono" ] [ str (Isin.value security.Isin) ]
            td [ _class "py-2 pr-4" ] [ str (string owned) ]
            td [ _class "py-2 pr-4" ] [ str (amountText security.TotalCost) ]
            td [ _class "py-2 pr-4" ] [ str (amountText security.TotalSold) ]
            td [ _class "py-2 pr-4" ] [ str (amountText security.Dividends) ]
        ]

    /// The antiforgery field every form carries. Giraffe's csrfTokenHtml writes the header name
    /// rather than the form field name, so the input is rendered here instead.
    let private csrfField (token: string) : XmlNode =
        input [ _type "hidden"; _name "__RequestVerificationToken"; _value token ]

    /// The form that uploads a broker export.
    let private importForm (token: string) : XmlNode =
        form [ _method "post"; _enctype "multipart/form-data"; _action "/import"
               _class "mb-8 flex flex-col gap-3 rounded border border-gray-300 bg-white p-4 sm:flex-row sm:items-end" ] [
            csrfField token
            label [ _class "flex flex-col gap-1 text-sm text-gray-700" ] [
                span [] [ str "Transaktionsexport" ]
                input [ _type "file"; _name "file"; _accept ".csv,text/csv"
                        _class "rounded border border-gray-300 px-2 py-1" ]
            ]
            button [ _type "submit"
                     _class "rounded bg-gray-900 px-4 py-2 text-sm font-semibold text-white hover:bg-gray-700" ] [
                str "Importera"
            ]
        ]

    /// Renders the home page: the heading, any import banner, the import form, the broker's cash
    /// and its securities.
    let homePage (token: string) (banner: XmlNode option) (overview: Broker) : XmlNode =
        let securities =
            if List.isEmpty overview.Securities then
                [ p [ _class "text-gray-600" ] [ str "Inga värdepapper ännu." ] ]
            else
                [
                    table [ _class "w-full border-collapse text-left text-sm" ] [
                        thead [] [
                            tr [ _class "border-b border-gray-300 text-gray-700" ] [
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "ISIN" ]
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Owned" ]
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Total Cost" ]
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Total Sold" ]
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Dividends" ]
                            ]
                        ]
                        tbody [] (overview.Securities |> List.map securityRow)
                    ]
                ]

        Layout.layout "SavingsTracker" (
            [
                h1 [ _class "mb-6 text-4xl font-extrabold tracking-tight text-gray-900" ] [ str "SavingsTracker" ]
            ]
            @ (banner |> Option.toList)
            @ [
                importForm token
                div [ _class "mb-6 text-lg" ] [
                    span [ _class "font-semibold" ] [ str "Kassa:" ]
                    str (cashText overview.Cash)
                ]
            ]
            @ securities
        )
