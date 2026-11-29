namespace Views

open Giraffe.ViewEngine
open SavingsTracker.Broker
open SavingsTracker.Shared

/// The list of brokers that have activity.
module Brokers =
    /// The form that opens a broker by name.
    let private newBrokerForm: XmlNode =
        form [ _method "get"; _action "/brokers"
               _class "mb-8 flex flex-col gap-3 rounded border border-gray-300 bg-white p-4 sm:flex-row sm:items-end" ] [
            label [ _class "flex flex-col gap-1 text-sm text-gray-700" ] [
                span [] [ str "New broker" ]
                input [ _type "text"; _name "new"; _placeholder "New broker name"
                        _class "rounded border border-gray-300 px-2 py-1" ]
            ]
            button [ _type "submit"
                     _class "rounded bg-gray-900 px-4 py-2 text-sm font-semibold text-white hover:bg-gray-700" ] [
                str "Open"
            ]
        ]

    /// One row of the list: the broker's name, its cash and how many securities it holds.
    let private brokerRow (broker: Broker) : XmlNode =
        tr [ _class "border-b border-gray-200" ] [
            td [ _class "py-2 pr-4" ] [
                a [ _href (sprintf "/brokers/%s" (System.Uri.EscapeDataString(AccountId.value broker.Broker)))
                    _class "font-semibold underline" ] [
                    str (AccountId.value broker.Broker)
                ]
            ]
            td [ _class "py-2 pr-4" ] [ str (Labels.cashText broker.Cash) ]
            td [ _class "py-2 pr-4" ] [ str (string (List.length broker.Securities)) ]
        ]

    /// Renders the brokers list, with an optional error above the new-broker form.
    let brokersPage (brokers: Broker list) (error: string option) : XmlNode =
        let table =
            if List.isEmpty brokers then
                [
                    p [ _class "text-gray-600" ] [
                        str "No brokers yet. Import a file or add a transaction to create one."
                    ]
                ]
            else
                [
                    table [ _class "w-full border-collapse text-left text-sm" ] [
                        thead [] [
                            tr [ _class "border-b border-gray-300 text-gray-700" ] [
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Broker" ]
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Cash" ]
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Securities" ]
                            ]
                        ]
                        tbody [] (brokers |> List.map brokerRow)
                    ]
                ]

        let errorLine =
            error
            |> Option.map (fun message ->
                div [ _class "mb-4 rounded border border-red-300 bg-red-50 px-4 py-3 text-red-900" ] [ str message ])
            |> Option.toList

        Layout.layout "SavingsTracker" (
            [ h1 [ _class "mb-6 text-4xl font-extrabold tracking-tight text-gray-900" ] [ str "SavingsTracker" ] ]
            @ errorLine
            @ [ newBrokerForm ]
            @ table
        )
