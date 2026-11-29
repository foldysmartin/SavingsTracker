namespace Views

open Giraffe.ViewEngine
open SavingsTracker.Accounts
open SavingsTracker.Shared

/// The list of accounts that have activity.
module Accounts =
    /// One row of the list: the account's name, its cash and how many securities it holds.
    let private accountRow (account: Broker) : XmlNode =
        tr [ _class "border-b border-gray-200" ] [
            td [ _class "py-2 pr-4" ] [
                a [ _href (sprintf "/accounts/%s" (System.Uri.EscapeDataString(AccountId.value account.Broker)))
                    _class "font-semibold underline" ] [
                    str (AccountId.value account.Broker)
                ]
            ]
            td [ _class "py-2 pr-4" ] [ str (Labels.cashText account.Cash) ]
            td [ _class "py-2 pr-4" ] [ str (string (List.length account.Securities)) ]
        ]

    /// Renders the accounts list, with an optional error above the table.
    let accountsPage (accounts: Broker list) (error: string option) : XmlNode =
        let table =
            if List.isEmpty accounts then
                [
                    p [ _class "text-gray-600" ] [
                        str "No accounts yet. Create one to get started."
                    ]
                ]
            else
                [
                    table [ _class "w-full border-collapse text-left text-sm" ] [
                        thead [] [
                            tr [ _class "border-b border-gray-300 text-gray-700" ] [
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Account" ]
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Cash" ]
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Securities" ]
                            ]
                        ]
                        tbody [] (accounts |> List.map accountRow)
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
            @ table
        )
