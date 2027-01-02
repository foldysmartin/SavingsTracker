namespace SavingsTracker.Overview

open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings
open SavingsTracker.Accounts
open SavingsTracker.Securities
open SavingsTracker.Rates

/// What one bucket of the allocation holds.
type Holding =
    {
        /// The bucket's value in SEK, signed.
        Value: Money
        /// The bucket's value divided by the total, unrounded and signed; 0 when the total is zero.
        Share: Percentage
    }

/// The value of everything one user holds, across their accounts, spread over the categories in SEK.
type Allocation =
    {
        /// One holding per category.
        Categories: CategoryTable<Holding>
        /// What is held in securities that have no category.
        Uncategorised: Holding
        /// The value of every holding together, in SEK, signed.
        Total: Money
    }

module Allocations =
    /// The SQL that creates the al_ tables when absent. Idempotent.
    val schemaScript: string

    /// Applies each written transaction to its account: the cash effect, using the same cash rules
    /// as the account overview (a buy, a lending interest and a capital gains tax take cash, while
    /// a sell, a deposit, an interest payment and a dividend net of tax and fee add it), and the
    /// shares a buy or sell adds or removes per security. Revalues the cash and every position it
    /// touches in SEK. A position's value is the shares owned times the security's latest price,
    /// rounded half away from zero to two decimals; it is zero without a price or without shares.
    /// A security this module has no price or category for yet counts as uncategorised and is
    /// valued at zero until they arrive. Amounts in another currency than SEK are converted with the
    /// latest exchange rates. Does not commit.
    val updateSavings: database: Database -> written: TransactionsWritten -> unit

    /// Sets the account's cash to the absolute amount the update carries and values it in SEK.
    /// An amount in another currency than SEK is converted with the latest exchange rates. Does not
    /// commit.
    val updateCurrent: database: Database -> update: CashUpdate -> unit

    /// Revalues every cash row and position held in another currency than SEK with the latest
    /// exchange rates. Rows in SEK are left as they are. Does not commit.
    val updateRates: database: Database -> rates: ExchangeRatesRefreshed -> unit

    /// Stores the security's new price, whether or not any account holds it, and revalues every
    /// position holding it. A security with no price is worth nothing. A price in another
    /// currency than SEK is converted with the latest exchange rates. Does not commit.
    val updatePrice: database: Database -> update: PriceUpdated -> unit

    /// Stores the security's category, whether or not any account holds it. Positions need no
    /// revaluation: the category only decides which bucket their value falls into when the
    /// allocation is read. Does not commit.
    val updateCategory: database: Database -> categorised: SecurityCategorised -> unit

    /// Reads one user's allocation: each of their positions' value in its category's bucket, and a
    /// position whose security has no stored category in Uncategorised, all their cash in the Cash
    /// bucket, and the total of everything they hold. Every holding's share is its value divided by
    /// that total, unrounded and signed, so negative cash gives a negative share and the shares add
    /// up to 1 whenever the total is not zero. When the total is zero, every share is 0. A user
    /// without accounts has zero everywhere. Read-only: any Query handle, including one from
    /// Connection.readDatabase, serves it.
    val read: database: Query -> user: NormalizedName -> Allocation
