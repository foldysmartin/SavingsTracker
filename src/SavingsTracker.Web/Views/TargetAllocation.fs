namespace Views

open System.Globalization
open Giraffe.ViewEngine
open SavingsTracker.Securities
open SavingsTracker.Shared

/// The page that shows and edits the target allocation shared by all users.
module TargetAllocation =
    /// The categories in the order of the form's fields.
    let categories = [ Stocks; Bonds; Gold; Cta; Cash ]

    /// The name the category's field is posted under.
    let fieldName (category: Category) : string =
        match category with
        | Stocks -> "stocks"
        | Bonds -> "bonds"
        | Gold -> "gold"
        | Cta -> "cta"
        | Cash -> "cash"

    /// The exact percentage without trailing zeros or a thousands separator, such as 62.5. A rounded one
    /// would change the target when the form is posted again.
    let percentText (percentage: Percentage) : string =
        // The percent sign in the format moves the decimal point, which cannot overflow as a
        // multiplication by 100 can.
        (Percentage.fraction percentage)
            .ToString("0.############################%", CultureInfo.InvariantCulture)
            .TrimEnd '%'

    /// One category's field, filled with the given text.
    let private shareField (category: Category) (shareText: string) : XmlNode =
        label [ _class "flex flex-col gap-1 text-sm text-gray-700" ] [
            span [] [ str (Securities.categoryLabel category) ]
            input [ _type "text"; _name (fieldName category); _placeholder "0"; _value shareText
                    _class "rounded border border-gray-300 px-2 py-1 sm:w-24" ]
        ]

    /// Renders the target allocation page: any banner, then the form with the given text in each
    /// category's field.
    let targetAllocationPage (token: string) (banner: XmlNode option) (shareTexts: CategoryTable<string>) : XmlNode =
        let shareFields =
            categories |> List.map (fun category -> shareField category (CategoryTable.get category shareTexts))

        Layout.layout "Target allocation" (
            [ h1 [ _class "mb-6 text-4xl font-extrabold tracking-tight text-gray-900" ] [ str "Target allocation" ] ]
            @ (banner |> Option.toList)
            @ [
                p [ _class "mb-6 text-gray-600" ] [
                    str "The target applies to all users. The shares must add up to exactly 100 %."
                ]
                form [ _method "post"
                       _action "/target-allocation"
                       _class "flex flex-col gap-3 rounded border border-gray-300 bg-white p-4" ] [
                    Account.csrfField token
                    h2 [ _class "text-lg font-semibold text-gray-900" ] [ str "Target allocation (%)" ]
                    div [ _class "flex flex-col gap-3 sm:flex-row sm:items-end" ] (
                        shareFields
                        @ [
                            button [ _type "submit"
                                     _class "rounded bg-gray-900 px-4 py-2 text-sm font-semibold text-white hover:bg-gray-700" ] [
                                str "Save"
                            ]
                        ]
                    )
                ]
            ]
        )
