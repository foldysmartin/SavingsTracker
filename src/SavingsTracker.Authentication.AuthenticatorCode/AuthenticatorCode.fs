namespace SavingsTracker.Authentication

open System
open System.Buffers.Binary
open System.Globalization
open System.Security.Cryptography
open System.Text
open Microsoft.Extensions.Configuration

// Keeps the key out of formatted text. The generated ToString follows the attribute too.
[<StructuredFormatDisplay("AuthenticatorSecret")>]
type AuthenticatorSecret =
    private
        {
            Key: byte array
        }

type SecretError =
    | MissingSecret
    | MalformedSecret

type CodeError =
    | MalformedLastUsedStep
    | IncorrectCode
    | CodeAlreadyUsed

module AuthenticatorCode =
    let private base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567"
    let private bitsPerBase32Digit = 5
    let private bitsPerByte = 8

    /// The shortest secret RFC 4226 allows.
    let private minimumKeyLength = 16

    let private secondsPerStep = 30L

    /// Held from reading the last used step until the new one is written, so that a code cannot be
    /// accepted twice.
    let private gate = obj ()

    /// The digit's bits, most significant first.
    let private bitsOf (digit: int) : int array =
        Array.init bitsPerBase32Digit (fun index -> (digit >>> (bitsPerBase32Digit - 1 - index)) &&& 1)

    let private byteOf (bits: int array) : byte =
        bits |> Array.fold (fun value bit -> value * 2 + bit) 0 |> byte

    let private decodeBase32 (text: string) : byte array option =
        let digits =
            text.Replace(" ", "").TrimEnd('=').ToUpperInvariant().ToCharArray()
            |> Array.map base32Alphabet.IndexOf

        if Array.contains -1 digits then
            None
        else
            let bits = Array.collect bitsOf digits
            let wholeBytes, leftover = Array.splitAt (bits.Length - bits.Length % bitsPerByte) bits

            // Base32 fills up its last digit with zeros. Anything else after the last whole byte means
            // that characters are missing.
            if leftover.Length >= bitsPerBase32Digit || Array.contains 1 leftover then
                None
            else
                wholeBytes |> Array.chunkBySize bitsPerByte |> Array.map byteOf |> Some

    let load (configuration: IConfiguration) : Result<AuthenticatorSecret, SecretError> =
        match
            configuration["Authentication:AuthenticatorSecret"]
            |> Option.ofObj
            |> Option.filter (String.IsNullOrWhiteSpace >> not)
        with
        | None -> Error MissingSecret
        | Some text ->
            match decodeBase32 text with
            | Some key when key.Length >= minimumKeyLength -> Ok { Key = key }
            | _ -> Error MalformedSecret

    /// The code of one step, as described in RFC 4226, section 5.3.
    let private codeOf (secret: AuthenticatorSecret) (step: int64) : string =
        let counter = Array.zeroCreate<byte> sizeof<int64>
        BinaryPrimitives.WriteInt64BigEndian(Span counter, step)
        let hash = HMACSHA1.HashData(secret.Key, counter)

        // The last four bits of the hash say where the number starts; its sign bit is dropped.
        let offset = int hash[hash.Length - 1] &&& 0xF
        let number = BinaryPrimitives.ReadInt32BigEndian(ReadOnlySpan(hash, offset, sizeof<int32>)) &&& Int32.MaxValue
        (number % 1_000_000).ToString("D6", CultureInfo.InvariantCulture)

    let private equalInFixedTime (expected: string) (actual: string) =
        CryptographicOperations.FixedTimeEquals(
            ReadOnlySpan(Encoding.UTF8.GetBytes expected),
            ReadOnlySpan(Encoding.UTF8.GetBytes actual)
        )

    /// The newest step around now that has this code. Neighbouring steps can share a code, and storing
    /// the older one would let the code be used again. Text that is not six digits equals no code.
    let private tryNewestMatchingStep (secret: AuthenticatorSecret) (now: DateTimeOffset) (code: string) : int64 option =
        let currentStep = now.ToUnixTimeSeconds() / secondsPerStep

        [ currentStep - 1L .. currentStep + 1L ]
        |> List.filter (fun step -> equalInFixedTime (codeOf secret step) code)
        |> List.tryLast

    let private parseLastUsedStep (stored: string option) : Result<int64 option, CodeError> =
        match stored with
        | None -> Ok None
        | Some text ->
            match Int64.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture) with
            | true, step -> Ok(Some step)
            | false, _ -> Error MalformedLastUsedStep

    let verify
        (secret: AuthenticatorSecret)
        (readLastUsedStepFromFile: unit -> string option)
        (writeLastUsedStepToFile: string -> unit)
        (now: DateTimeOffset)
        (code: string)
        : Result<unit, CodeError> =
        lock gate (fun () ->
            match parseLastUsedStep (readLastUsedStepFromFile ()), tryNewestMatchingStep secret now (code.Trim()) with
            | Error error, _ -> Error error
            | Ok _, None -> Error IncorrectCode
            | Ok(Some lastUsedStep), Some step when step <= lastUsedStep -> Error CodeAlreadyUsed
            | Ok _, Some step ->
                writeLastUsedStepToFile (string step)
                Ok())
