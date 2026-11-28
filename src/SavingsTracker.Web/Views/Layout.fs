namespace Views

open Giraffe.ViewEngine

/// The document shell every page renders inside. Giraffe's htmlView writes the doctype, so the
/// returned node is the html element itself.
module Layout =
    /// Wraps a page body in the HTML document, its stylesheet and the page frame.
    let layout (pageTitle: string) (contents: XmlNode list) : XmlNode =
        html [] [
            head [] [
                meta [ _charset "utf-8" ]
                meta [ _name "viewport"; _content "width=device-width, initial-scale=1.0" ]
                title [] [ str pageTitle ]
                link [ _rel "stylesheet"; _href "/css/app.css" ]
            ]
            body [] [ main [ _class "mx-auto max-w-screen-xl px-4 py-10" ] contents ]
        ]
