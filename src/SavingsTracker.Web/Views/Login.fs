namespace Views

open Giraffe.ViewEngine

/// What the sign-in form is rendered with.
type SignInForm =
    {
        /// The antiforgery token the form posts back.
        Token: string
        /// The address in the app a correct sign-in returns to.
        ReturnPath: string
        /// The username submitted last, so a failed attempt keeps it, or empty.
        Username: string
        /// Whether the form has a field for an authenticator code.
        AsksForCode: bool
        /// Why the last attempt was refused.
        Failure: string option
    }

/// The page a visitor signs in on, and the one they confirm signing out on.
module Login =
    let private tokenField (token: string) : XmlNode =
        input [ _type "hidden"; _name "__RequestVerificationToken"; _value token ]

    let private submitButton (caption: string) : XmlNode =
        button [ _type "submit"
                 _class "self-start rounded bg-gray-900 px-4 py-2 text-sm font-semibold text-white hover:bg-gray-700" ] [
            str caption
        ]

    let private field (caption: string) (attributes: XmlAttribute list) : XmlNode =
        label [ _class "flex flex-col gap-1 text-sm font-semibold text-gray-700" ] [
            str caption
            input (_class "rounded border border-gray-300 px-2 py-1 font-normal" :: attributes)
        ]

    let private codeField: XmlNode =
        field "Authenticator code" [
            _type "text"
            _name "code"
            _autocomplete "one-time-code"
            attr "inputmode" "numeric"
        ]

    /// Renders the sign-in form. The password and the code submitted last are never rendered.
    let loginPage (signIn: SignInForm) : XmlNode =
        let signInForm =
            form [ _method "post"; _action "/login"
                   _class "flex max-w-sm flex-col gap-4 rounded border border-gray-300 bg-white p-4" ] [
                tokenField signIn.Token
                input [ _type "hidden"; _name "returnUrl"; _value signIn.ReturnPath ]
                field "Username" [ _type "text"; _name "username"; _autocomplete "username"; _value signIn.Username ]
                field "Password" [ _type "password"; _name "password"; _autocomplete "current-password" ]
                if signIn.AsksForCode then
                    codeField
                submitButton "Sign in"
            ]

        Layout.layoutWithoutNavigation "Sign in" (
            [ h1 [ _class "mb-6 text-4xl font-extrabold tracking-tight text-gray-900" ] [ str "Sign in" ] ]
            @ (signIn.Failure |> Option.map Banner.failure |> Option.toList)
            @ [ signInForm ]
        )

    /// Renders the question whether to sign out, with the button that does it.
    let logoutPage (token: string) : XmlNode =
        Layout.layout "Sign out" [
            h1 [ _class "mb-6 text-4xl font-extrabold tracking-tight text-gray-900" ] [ str "Sign out of SavingsTracker?" ]
            form [ _method "post"; _action "/logout" ] [
                tokenField token
                submitButton "Sign out"
            ]
        ]
