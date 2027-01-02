namespace Views

open Giraffe.ViewEngine

/// The document shell every page renders inside. Giraffe's htmlView writes the doctype, so the
/// returned node is the html element itself.
module Layout =
    /// The links to the top-level pages, shown above every page that needs a login.
    let private navigation: XmlNode =
        nav [ _class "mb-6 flex gap-4 text-sm" ] [
            a [ _href "/"; _class "underline" ] [ str "Accounts" ]
            a [ _href "/securities"; _class "underline" ] [ str "Securities" ]
            a [ _href "/target-allocation"; _class "underline" ] [ str "Target allocation" ]
            a [ _href "/rates"; _class "underline" ] [ str "Exchange rates" ]
            a [ _href "/logout"; _class "underline" ] [ str "Sign out" ]
        ]

    /// Wraps a page body in the HTML document, its stylesheet and the page frame, for a page shown
    /// before signing in.
    let layoutWithoutNavigation (pageTitle: string) (contents: XmlNode list) : XmlNode =
        html [] [
            head [] [
                meta [ _charset "utf-8" ]
                meta [ _name "viewport"; _content "width=device-width, initial-scale=1.0" ]
                title [] [ str pageTitle ]
                link [ _rel "stylesheet"; _href "/css/app.css" ]
            ]
            body [] [
                main [ _class "mx-auto max-w-screen-xl px-4 py-10" ] contents
            ]
        ]

    /// Wraps a page body in the same document, below the links to the top-level pages.
    let layout (pageTitle: string) (contents: XmlNode list) : XmlNode =
        layoutWithoutNavigation pageTitle (navigation :: contents)
