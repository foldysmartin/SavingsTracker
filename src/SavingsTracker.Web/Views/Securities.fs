namespace Views

open Giraffe.ViewEngine
open SavingsTracker.Securities
open SavingsTracker.Shared

/// The securities page: every stored security with the category it is counted as.
module Securities =
    /// Every category in the order the select lists them.
    let private categories = [ Cash; Bonds; Stocks; Gold; Cta ]

    /// The name the category is shown by.
    let categoryLabel (category: Category) : string =
        match category with
        | Cash -> "Cash"
        | Bonds -> "Bonds"
        | Stocks -> "Stocks"
        | Gold -> "Gold"
        | Cta -> "CTA"

    /// The value the category is posted as.
    let categoryValue (category: Category) : string =
        match category with
        | Cash -> "Cash"
        | Bonds -> "Bonds"
        | Stocks -> "Stocks"
        | Gold -> "Gold"
        | Cta -> "Cta"

    /// The category a posted value names, or None for anything else.
    let parseCategory (value: string) : Category option =
        categories |> List.tryFind (fun category -> categoryValue category = value)

    /// The form that sets one security's category: the five categories, with a disabled,
    /// selected placeholder while the security has none.
    let private categoryForm (token: string) (security: Security) : XmlNode =
        let isin = Isin.value security.Isin

        let placeholder =
            match security.Category with
            | None -> [ option [ _value ""; _disabled; _selected ] [ str "Uncategorised" ] ]
            | Some _ -> []

        let choices =
            categories
            |> List.map (fun category ->
                let attributes =
                    [ _value (categoryValue category) ]
                    @ (if security.Category = Some category then [ _selected ] else [])

                option attributes [ str (categoryLabel category) ])

        form [ _method "post"
               _action (sprintf "/securities/%s/category" (System.Uri.EscapeDataString isin))
               _class "flex gap-2" ] [
            input [ _type "hidden"; _name "__RequestVerificationToken"; _value token ]
            select [ _name "category"; _class "rounded border border-gray-300 px-2 py-1" ] (placeholder @ choices)
            button [ _type "submit"
                     _class "rounded border border-gray-900 px-3 py-1 text-sm font-semibold text-gray-900 hover:bg-gray-100" ] [
                str "Save"
            ]
        ]

    /// One row: the ISIN, the name and the category form.
    let private securityRow (token: string) (security: Security) : XmlNode =
        tr [ _class "border-b border-gray-200" ] [
            td [ _class "py-2 pr-4 font-mono" ] [ str (Isin.value security.Isin) ]
            td [ _class "py-2 pr-4" ] [ str security.Name ]
            td [ _class "py-2 pr-4" ] [ categoryForm token security ]
        ]

    /// Renders the securities page, with an optional banner above the table.
    let securitiesPage (token: string) (securities: Security list) (banner: XmlNode option) : XmlNode =
        let contents =
            if List.isEmpty securities then
                [ p [ _class "text-gray-600" ] [ str "No securities yet." ] ]
            else
                [
                    table [ _class "w-full border-collapse text-left text-sm" ] [
                        thead [] [
                            tr [ _class "border-b border-gray-300 text-gray-700" ] [
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "ISIN" ]
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Name" ]
                                th [ _class "py-2 pr-4 font-semibold" ] [ str "Category" ]
                            ]
                        ]
                        tbody [] (securities |> List.map (securityRow token))
                    ]
                ]

        Layout.layout "Securities" (
            [ h1 [ _class "mb-6 text-4xl font-extrabold tracking-tight text-gray-900" ] [ str "Securities" ] ]
            @ (banner |> Option.toList)
            @ contents
        )
