namespace SavingsTracker.Shared

open System.Numerics

/// The currencies the tracker understands. Amounts are never converted between them.
type Currency =
    | SEK
    | USD
    | EUR
    | GBP

module Currency =
    /// Parses a three-letter currency code.
    val parse: text: string -> Result<Currency, string>
    /// Returns the three-letter code for the currency.
    val code: currency: Currency -> string

/// One value per supported currency; constructible only with all of them.
type CurrencyTable<'a> = { SEK: 'a; USD: 'a; EUR: 'a; GBP: 'a }

module CurrencyTable =
    /// Returns the value held for the currency.
    val get: currency: Currency -> table: CurrencyTable<'a> -> 'a
    /// Builds a table by calling the function exactly once per currency.
    val init: create: (Currency -> 'a) -> CurrencyTable<'a>

/// A name in the one form it is stored and compared in: words separated by single spaces, each an
/// upper-case letter followed by lower case.
type NormalizedName = private NormalizedName of string

module NormalizedName =
    /// Parses a name: trims, collapses whitespace to one space, and title-cases each word. Error "name
    /// is blank" when nothing is left.
    val parse: text: string -> Result<NormalizedName, string>
    /// Returns the normalized text.
    val value: name: NormalizedName -> string

/// Identifies the account whose data is stored. Both fields have the same type, so name them when building
/// one: the compiler does not notice when they are swapped.
type AccountId =
    {
        /// The person who owns the account. A label, not a login.
        User: NormalizedName
        /// The name of the account, which is unique only among the accounts of its user.
        Account: NormalizedName
    }

/// A signed part of a whole, held unrounded.
type Percentage =
    private
    | Percentage of fraction: decimal

    interface IAdditiveIdentity<Percentage, Percentage>

module Percentage =
    /// The part divided by the whole, unrounded and signed; zero when the whole is zero.
    val ofRatio: part: decimal -> whole: decimal -> Percentage
    /// The percentage as a fraction of 1: 0.625 for 62.5 percent.
    val fraction: percentage: Percentage -> decimal

/// A number that is zero or more.
[<Struct>]
type NonNegative<'T when 'T: comparison and 'T :> IAdditiveIdentity<'T, 'T>> = private NonNegative of 'T

/// Why a value is not a NonNegative.
type NonNegativeError<'T> =
    /// The value is less than zero or not a number.
    | Negative of actual: 'T

module NonNegative =
    /// Accepts the value only when it is zero or more.
    val tryCreate:
        value: 'T -> Result<NonNegative<'T>, NonNegativeError<'T>>
            when 'T: comparison and 'T :> IAdditiveIdentity<'T, 'T>

    /// Returns the underlying number.
    val value: nonNegative: NonNegative<'T> -> 'T when 'T: comparison and 'T :> IAdditiveIdentity<'T, 'T>

/// A 12-character security identifier: two letters, nine alphanumeric characters and a check digit.
type Isin = private Isin of string

module Isin =
    /// Parses a 12-character ISIN; returns Error describing the problem otherwise.
    val parse: text: string -> Result<Isin, string>
    /// Returns the underlying 12-character text.
    val value: isin: Isin -> string

/// A non-negative count of shares.
type Quantity = private Quantity of int

module Quantity =
    /// Parses a decimal string that must be a non-negative integer.
    val parse: text: string -> Result<Quantity, string>
    /// Returns the underlying share count.
    val value: quantity: Quantity -> int

/// An amount in a specific currency, held to two decimal places.
type Money = private Money of value: decimal * currency: Currency

/// The ways money arithmetic can fail.
type MoneyError = CurrencyMismatch of left: Currency * right: Currency

module Money =
    /// Parses a decimal string of at most 2 decimal places into money in the given currency.
    /// Error when the text is not such a number or the amount is beyond 92233720368547758.07 either way,
    /// the largest that can be stored.
    val parse: currency: Currency -> text: string -> Result<Money, string>
    /// Adds two amounts; Error CurrencyMismatch when the currencies differ.
    val add: left: Money -> right: Money -> Result<Money, MoneyError>
    /// Subtracts the second amount from the first; Error CurrencyMismatch on differing currencies.
    val subtract: left: Money -> right: Money -> Result<Money, MoneyError>
    /// Returns the amount as a decimal in its currency.
    val value: money: Money -> decimal
    /// Returns the currency the amount is held in.
    val currency: money: Money -> Currency

/// A security's unit price, held to six decimal places and carrying no currency of its own.
type Price = private Price of decimal

module Price =
    /// Parses a decimal string of at most 8 decimal places. More places than a stored price are
    /// accepted so a weighted average is rounded once, not at both ends.
    /// Error when the text is not such a number or the number is too large to hold 8 decimal places.
    val parse: text: string -> Result<Price, string>
    /// Volume-weighted average of (price, quantity) pairs, rounded half away from zero to 6 dp.
    val weightedAverage: pairs: (Price * Quantity) list -> Price
    /// Returns the price as a decimal.
    val value: price: Price -> decimal
