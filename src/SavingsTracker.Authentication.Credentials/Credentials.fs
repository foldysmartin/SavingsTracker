namespace SavingsTracker.Authentication

open System
open System.Security.Cryptography
open System.Text
open Microsoft.AspNetCore.Identity
open Microsoft.Extensions.Configuration

type Credentials =
    private
        {
            Username: string
            PasswordHash: string
        }

type ConfigurationError =
    | MissingUsername
    | MissingPasswordHash
    | MalformedPasswordHash

type SignInError =
    | TooManyAttempts
    | IncorrectCredentials

type SignIn =
    {
        Client: string
        Username: string
        Password: string
    }

/// The attempts one client has made since its window started.
type private AttemptWindow =
    {
        StartedAt: DateTimeOffset
        Count: int
    }

type LoginAttempts =
    private
        {
            Gate: obj
            mutable Windows: Map<string, AttemptWindow>
        }

module LoginAttempts =
    let private maximumAttempts = 5
    let private windowLength = TimeSpan.FromMinutes 1.0

    let create () : LoginAttempts = { Gate = obj (); Windows = Map.empty }

    /// Counts an attempt by the client, or refuses it when its window is full. Every call drops
    /// the expired windows of all clients, so the memory in use stays bounded by recent traffic.
    let register (attempts: LoginAttempts) (now: DateTimeOffset) (client: string) : Result<unit, SignInError> =
        lock attempts.Gate (fun () ->
            attempts.Windows <-
                attempts.Windows
                |> Map.filter (fun _ window -> now - window.StartedAt < windowLength)

            let window =
                attempts.Windows
                |> Map.tryFind client
                |> Option.defaultValue { StartedAt = now; Count = 0 }

            if window.Count >= maximumAttempts then
                Error TooManyAttempts
            else
                attempts.Windows <-
                    attempts.Windows |> Map.add client { window with Count = window.Count + 1 }

                Ok())

module Credentials =
    /// The first byte of every version 3 PasswordHasher hash.
    let private version3Marker = 1uy

    /// The size of a hash with PasswordHasher's defaults: a 13-byte header, a 16-byte salt and a
    /// 32-byte key.
    let private minimumHashLength = 61

    let private hasher = PasswordHasher<string>()

    let private decodeBase64 (text: string) : byte array option =
        let buffer = Array.zeroCreate<byte> text.Length

        match Convert.TryFromBase64String(text, Span buffer) with
        | true, written -> Some(Array.truncate written buffer)
        | false, _ -> None

    let private isVersion3Hash (hash: byte array) =
        hash.Length >= minimumHashLength && hash[0] = version3Marker

    /// The setting's value, or None when it is absent or blank.
    let private trySetting (configuration: IConfiguration) (key: string) : string option =
        configuration[key] |> Option.ofObj |> Option.filter (String.IsNullOrWhiteSpace >> not)

    let private parsePasswordHash (text: string) : Result<string, ConfigurationError> =
        match decodeBase64 text with
        | Some hash when isVersion3Hash hash -> Ok text
        | _ -> Error MalformedPasswordHash

    let load (configuration: IConfiguration) : Result<Credentials, ConfigurationError> =
        match
            trySetting configuration "Authentication:Username", trySetting configuration "Authentication:PasswordHash"
        with
        | None, _ -> Error MissingUsername
        | _, None -> Error MissingPasswordHash
        | Some username, Some passwordHash ->
            parsePasswordHash passwordHash
            |> Result.map (fun hash -> { Username = username; PasswordHash = hash })

    /// Compares digests, because FixedTimeEquals returns at once when the lengths differ.
    let private equalInFixedTime (expected: string) (actual: string) =
        let digest (text: string) = SHA256.HashData(Encoding.UTF8.GetBytes text)
        CryptographicOperations.FixedTimeEquals(ReadOnlySpan(digest expected), ReadOnlySpan(digest actual))

    let private isPassword (passwordHash: string) (password: string) =
        hasher.VerifyHashedPassword("", passwordHash, password) <> PasswordVerificationResult.Failed

    let private check (credentials: Credentials) (signIn: SignIn) : Result<unit, SignInError> =
        // Both are evaluated before they are combined, so a wrong username takes as long as a right one.
        let usernameMatches = equalInFixedTime credentials.Username signIn.Username
        let passwordMatches = isPassword credentials.PasswordHash signIn.Password

        if usernameMatches && passwordMatches then Ok() else Error IncorrectCredentials

    let verify
        (credentials: Credentials)
        (attempts: LoginAttempts)
        (now: DateTimeOffset)
        (signIn: SignIn)
        : Result<unit, SignInError> =
        LoginAttempts.register attempts now signIn.Client
        |> Result.bind (fun () -> check credentials signIn)
