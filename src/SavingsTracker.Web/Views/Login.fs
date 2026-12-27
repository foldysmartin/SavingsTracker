namespace Views

open Giraffe.ViewEngine

/// The page a visitor signs in on.
module Login =
    let private field (caption: string) (attributes: XmlAttribute list) : XmlNode =
        label [ _class "flex flex-col gap-1 text-sm font-semibold text-gray-700" ] [
            str caption
            input (_class "rounded border border-gray-300 px-2 py-1 font-normal" :: attributes)
        ]

    /// Renders the sign-in form. ``username`` is the one submitted last, so a failed attempt keeps
    /// it; the password is never rendered. ``failure`` says why the last attempt was refused.
    let loginPage (token: string) (username: string) (failure: string option) : XmlNode =
        let signInForm =
            form [ _method "post"; _action "/login"
                   _class "flex max-w-sm flex-col gap-4 rounded border border-gray-300 bg-white p-4" ] [
                input [ _type "hidden"; _name "__RequestVerificationToken"; _value token ]
                field "Username" [ _type "text"; _name "username"; _autocomplete "username"; _value username ]
                field "Password" [ _type "password"; _name "password"; _autocomplete "current-password" ]
                button [ _type "submit"
                         _class "self-start rounded bg-gray-900 px-4 py-2 text-sm font-semibold text-white hover:bg-gray-700" ] [
                    str "Sign in"
                ]
            ]

        Layout.layoutWithoutNavigation "Sign in" (
            [ h1 [ _class "mb-6 text-4xl font-extrabold tracking-tight text-gray-900" ] [ str "Sign in" ] ]
            @ (failure |> Option.map Banner.failure |> Option.toList)
            @ [ signInForm ]
        )
