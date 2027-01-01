namespace SavingsTracker.Shared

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

/// The person who owns an account. A label, not a login.
type User = private User of NormalizedName

module User =
    /// Parses a user as a normalized name, so two spellings that differ only in case or whitespace are
    /// one user. Error "user is blank" for blank text.
    val parse: text: string -> Result<User, string>
    /// Returns the normalized text.
    val value: user: User -> string

/// The name of an account, which is unique only among the accounts of its user.
type AccountName = private AccountName of NormalizedName

module AccountName =
    /// Parses an account name as a normalized name. Error "account name is blank" for blank text.
    val parse: text: string -> Result<AccountName, string>
    /// Returns the normalized text.
    val value: accountName: AccountName -> string

/// Identifies the account whose data is stored.
type AccountId = private Account of NormalizedName

module AccountId =
    /// Parses an account id: trims, collapses whitespace to one space, and title-cases each word.
    val parse: text: string -> Result<AccountId, string>
    /// Returns the normalized text.
    val value: accountId: AccountId -> string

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
