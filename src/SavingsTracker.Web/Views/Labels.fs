namespace Views

open System
open System.Globalization
open SavingsTracker.Savings
open SavingsTracker.Accounts
open SavingsTracker.Shared

/// The copy and formatting every page shares, kept in one place so the same wording cannot drift
/// between the pages that show it.
module Labels =
    /// An amount as two decimals, with a period for the decimal point and a comma between
    /// thousands, independent of the machine's culture.
    let amountText (money: Money) : string =
        (Money.value money).ToString("N2", CultureInfo.InvariantCulture)

    /// An amount with the code of the currency it is held in.
    let cashText (money: Money) : string =
        sprintf "%s %s" (amountText money) (Currency.code (Money.currency money))

    /// The human label for a transaction kind. The stored kind keeps its exact case name.
    let kindLabel (transaction: Transaction) : string =
        match transaction with
        | Buy _ -> "Buy"
        | Sell _ -> "Sell"
        | Dividend _ -> "Dividend"
        | Deposit _ -> "Deposit"
        | LendingInterest _ -> "Lending interest"
        | InterestPayment _ -> "Interest payment"
        | CapitalGainsTax _ -> "Capital gains tax"

    /// The message shown for any transaction that was already stored.
    let duplicateMessage = "This transaction already exists."

    /// The message shown when a transaction needs an exchange rate that is not stored.
    let exchangeRateMessage = "Refresh exchange rates before adding transactions in another currency."
