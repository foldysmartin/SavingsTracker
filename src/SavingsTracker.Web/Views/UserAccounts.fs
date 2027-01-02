namespace Views

open Giraffe.ViewEngine
open SavingsTracker.Accounts
open SavingsTracker.Overview
open SavingsTracker.Securities
open SavingsTracker.Shared
open SavingsTracker.TargetAllocation
open SavingsTracker.Web

/// One user's page: their emergency cash, their allocation without it next to the target, and the accounts they own.
module UserAccounts =
    /// The user and name that identify the account.
    let private accountIdOf account =
        match account with
        | Account.Current current -> current.AccountId
        | Account.Savings savings -> savings.AccountId

    /// The cash the account holds.
    let private accountCash account =
        match account with
        | Account.Current current -> current.Cash
        | Account.Savings savings -> savings.Cash

    /// The kind the list shows for the account.
    let private kindText account =
        match account with
        | Account.Current _ -> "Current"
        | Account.Savings _ -> "Savings"

    /// The number of securities the account holds, or a dash for a kind that cannot hold any.
    let private securityText account =
        match account with
        | Account.Current _ -> "—"
        | Account.Savings savings -> string (List.length savings.Securities)

    /// A savings account's cash plus what its positions are worth in its currency, or a dash for
    /// a kind that cannot hold securities.
    let private totalValueText account =
        match account with
        | Account.Current _ -> "—"
        | Account.Savings savings ->
            savings.Securities
            |> List.fold
                (fun total security ->
                    Money.add total security.CurrentValue.InAccountCurrency
                    |> Result.defaultWith (fun mismatch ->
                        invalidOp (sprintf "A position is not valued in the account currency: %A" mismatch)))
                savings.Cash
            |> Labels.cashText

    /// One row of the list: the account's name, kind, cash, security count and total value.
    let private accountRow (account: Account) : XmlNode =
        let accountId = accountIdOf account

        tr [ _class "border-b border-gray-200" ] [
            td [ _class "py-2 pr-4" ] [
                a [ _href (AccountAddress.path accountId)
                    _class "font-semibold underline" ] [
                    str (NormalizedName.value accountId.Account)
                ]
            ]
            td [ _class "py-2 pr-4" ] [ str (kindText account) ]
            td [ _class "py-2 pr-4" ] [ str (Labels.cashText (accountCash account)) ]
            td [ _class "py-2 pr-4" ] [ str (securityText account) ]
            td [ _class "py-2 pr-4" ] [ str (totalValueText account) ]
        ]

    /// A share as a percentage with one decimal and a percent sign, rounded half away from zero,
    /// independent of the machine's culture.
    let private shareText (share: Percentage) : string =
        let percentage = System.Math.Round(Percentage.fraction share * 100m, 1, System.MidpointRounding.AwayFromZero)
        percentage.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " %"

    /// A number with the sign of what is shown, so a number that rounds to zero has none. The format
    /// rounds half away from zero, and its percent sign cannot overflow as a multiplication by 100 can.
    let private signedText (format: string) (number: decimal) : string =
        number.ToString(sprintf "+%s;-%s;%s" format format format, System.Globalization.CultureInfo.InvariantCulture)

    /// The cells for a bucket's distance: in percentage points, in SEK, and relative to its target. Each
    /// is a dash when there is nothing to show.
    let private distanceTexts (distance: Distance option) : string list =
        match distance with
        | None -> [ "—"; "—"; "—" ]
        | Some distance ->
            [
                signedText "0.0 pp" (Percentage.fraction distance.Share * 100m)
                signedText "#,##0.00" (Money.value distance.Value)
                distance.Drift |> Option.map (Percentage.fraction >> signedText "0.0 %") |> Option.defaultValue "—"
            ]

    /// One row of the allocation table: the bucket's name, its value in SEK, its share, its target and
    /// its distance from it.
    let private allocationRow
        (rowClass: string)
        (name: string)
        (holding: Holding)
        (target: Percentage)
        (distance: Distance option)
        : XmlNode =
        let numbers =
            [ Labels.amountText holding.Value; shareText holding.Share; shareText target ]
            @ distanceTexts distance

        tr [ _class rowClass ] (
            td [ _class "py-2 pr-4" ] [ str name ]
            :: [ for number in numbers -> td [ _class "py-2 pr-4 text-right whitespace-nowrap" ] [ str number ] ]
        )

    /// What a user holds, next to the target shared by all users.
    type ComparedAllocation =
        {
            /// The allocation without the user's emergency cash.
            Allocation: Allocation
            /// The share each category is meant to have.
            Target: CategoryTable<NonNegative<Percentage>>
            /// How far the allocation is from the target, or why that cannot be said.
            Distance: Result<AllocationDistance, DistanceError>
        }

    /// The allocation section: the value held in each category in SEK, its share of the total, its
    /// target and its distance from it. Uncategorised is listed only when something is held without a
    /// category.
    let private allocationSection (compared: ComparedAllocation) : XmlNode =
        let allocation = compared.Allocation
        let distance = Result.toOption compared.Distance
        let bucketRow = allocationRow "border-b border-gray-200"

        let categoryRows =
            Views.TargetAllocation.categories
            |> List.map (fun category ->
                bucketRow
                    (Securities.categoryLabel category)
                    (CategoryTable.get category allocation.Categories)
                    (CategoryTable.get category compared.Target |> NonNegative.value)
                    (distance |> Option.map (fun distance -> CategoryTable.get category distance.Categories)))

        let uncategorised =
            if Money.value allocation.Uncategorised.Value = 0m then
                []
            else
                [
                    bucketRow
                        "Uncategorised"
                        allocation.Uncategorised
                        (Percentage.ofRatio 0m 1m)
                        (distance |> Option.map _.Uncategorised)
                ]

        let total = Money.value allocation.Total

        let totalRow =
            allocationRow
                "border-t border-gray-300 font-semibold"
                "Total"
                { Value = allocation.Total; Share = Percentage.ofRatio total total }
                (Percentage.ofRatio 1m 1m)
                None

        section [ _class "mb-8" ] [
            h2 [ _class "mb-3 text-xl font-bold text-gray-900" ] [ str "Allocation (SEK)" ]
            p [ _class "mb-3 text-sm" ] [
                a [ _href "/target-allocation"; _class "underline" ] [ str "Change target" ]
            ]
            // The seven columns are wider than a phone, so the table scrolls sideways on its own.
            div [ _class "overflow-x-auto" ] [
                table [ _id "allocation"; _class "w-full border-collapse text-left text-sm" ] [
                    thead [] [
                        tr [ _class "border-b border-gray-300 text-gray-700" ] (
                            th [ _class "py-2 pr-4 font-semibold" ] [ str "Category" ]
                            :: [
                                for heading in [ "Value"; "Share"; "Target"; "Off by"; "Off by (SEK)"; "Drift" ] ->
                                    th [ _class "py-2 pr-4 text-right font-semibold whitespace-nowrap" ] [ str heading ]
                            ]
                        )
                    ]
                    tbody [] (categoryRows @ uncategorised @ [ totalRow ])
                ]
            ]
        ]

    /// The accounts, one row each.
    let private accountsSection (accounts: Account list) : XmlNode =
        section [] [
            h2 [ _class "mb-3 text-xl font-bold text-gray-900" ] [ str "Accounts" ]
            table [ _id "accounts"; _class "w-full border-collapse text-left text-sm" ] [
                thead [] [
                    tr [ _class "border-b border-gray-300 text-gray-700" ] [
                        th [ _class "py-2 pr-4 font-semibold" ] [ str "Account" ]
                        th [ _class "py-2 pr-4 font-semibold" ] [ str "Kind" ]
                        th [ _class "py-2 pr-4 font-semibold" ] [ str "Cash" ]
                        th [ _class "py-2 pr-4 font-semibold" ] [ str "Securities" ]
                        th [ _class "py-2 pr-4 font-semibold" ] [ str "Total value" ]
                    ]
                ]
                tbody [] (accounts |> List.map accountRow)
            ]
        ]

    /// An amount as the emergency cash field holds it: two decimals and no thousands separator, because
    /// a posted comma is read as the decimal point.
    let amountFieldText (amount: Money) : string =
        (Money.value amount).ToString("F2", System.Globalization.CultureInfo.InvariantCulture)

    /// The form that sets the user's emergency cash, filled with the given text.
    let private emergencyCashForm (token: string) (user: NormalizedName) (amountText: string) : XmlNode =
        form [ _method "post"
               _action (AccountAddress.emergencyCashPath user)
               _class "mb-8 flex flex-col gap-3 rounded border border-gray-300 bg-white p-4 sm:flex-row sm:items-end" ] [
            Views.Account.csrfField token
            label [ _class "flex flex-col gap-1 text-sm text-gray-700" ] [
                span [] [ str "Emergency cash (SEK)" ]
                input [ _type "text"; _name "amount"; _placeholder "0.00"; _value amountText
                        _class "rounded border border-gray-300 px-2 py-1" ]
            ]
            button [ _type "submit"
                     _class "rounded bg-gray-900 px-4 py-2 text-sm font-semibold text-white hover:bg-gray-700" ] [
                str "Save"
            ]
        ]

    /// Renders the user's page: their name, any banner, the emergency cash form with the given text,
    /// their allocation next to the target, then one row per account.
    let userPage
        (token: string)
        (user: NormalizedName)
        (banner: XmlNode option)
        (emergencyCashText: string)
        (compared: ComparedAllocation)
        (accounts: Account list)
        : XmlNode =
        Layout.layout (NormalizedName.value user) (
            [ h1 [ _class "mb-6 text-4xl font-extrabold tracking-tight text-gray-900" ] [ str (NormalizedName.value user) ] ]
            @ (banner |> Option.toList)
            @ [
                emergencyCashForm token user emergencyCashText
                allocationSection compared
                accountsSection accounts
            ]
        )
