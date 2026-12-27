namespace SavingsTracker.Authentication

open System
open Microsoft.Extensions.Configuration

/// The configured username and password hash, already checked to be present and well formed.
type Credentials

/// The ways the configured credentials can be unusable.
type ConfigurationError =
    /// Authentication:Username is absent or blank.
    | MissingUsername
    /// Authentication:PasswordHash is absent or blank.
    | MissingPasswordHash
    /// Authentication:PasswordHash is not a version 3 PasswordHasher hash: it is not Base64, starts
    /// with another version marker, or is shorter than PasswordHasher's default output.
    | MalformedPasswordHash

/// The ways a sign-in can be refused.
type SignInError =
    /// The username has used up its attempts for the current window. The password was not checked.
    | TooManyAttempts
    /// The username or the password is wrong. Which one is not reported.
    | IncorrectCredentials

/// One submitted sign-in.
type SignIn =
    {
        /// The submitted username. Attempts are counted per submitted username.
        Username: string
        /// The submitted password, in plain text.
        Password: string
    }

/// The recent sign-in attempts for every submitted username, held in memory. Safe to share between
/// threads.
type LoginAttempts

module LoginAttempts =
    /// Creates a record of attempts in which there are none yet.
    val create: unit -> LoginAttempts

module Credentials =
    /// Reads Authentication:Username and Authentication:PasswordHash. When both are unusable, only
    /// the username's error is returned.
    val load: configuration: IConfiguration -> Result<Credentials, ConfigurationError>

    /// Counts the attempt for the submitted username, then checks the username, case-sensitively, and
    /// the password. A username gets five attempts, successful ones included, in the minute that starts
    /// at its first attempt; further ones return TooManyAttempts and do not extend that minute. Unknown
    /// usernames are counted in the same way. The password is checked even when the username is wrong,
    /// so that the response time does not reveal the username.
    val verify:
        credentials: Credentials ->
        attempts: LoginAttempts ->
        now: DateTimeOffset ->
        signIn: SignIn ->
            Result<unit, SignInError>
