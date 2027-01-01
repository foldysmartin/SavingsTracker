namespace SavingsTracker.Accounts

open System
open System.Reflection
open SavingsTracker.Shared
open SavingsTracker.Persistence

type CashUpdate = { AccountId: AccountId; Cash: Money; Version: int }

type CurrentAccountCreated = { AccountId: AccountId; Currency: Currency; Version: int }

type CurrentAccount = { AccountId: AccountId; Cash: Money }

type CashError =
    | UnknownAccount of AccountId
    | VersionConflict of expected: int * actual: int
    | MessageNotStored of DatabaseError

type CreateError =
    | AlreadyExists of AccountId
    | MessageNotStored of DatabaseError

module Current =
    let schemaScript: string =
        let assembly = Assembly.GetExecutingAssembly()

        use stream =
            assembly.GetManifestResourceStream("SavingsTracker.Accounts.Current.Schema.sql")
            |> Option.ofObj
            |> Option.defaultWith (fun () -> failwith "The Current schema resource is missing.")

        use reader = new IO.StreamReader(stream)
        reader.ReadToEnd()

    /// Money is stored as integer minor units, so no precision is lost at the boundary.
    let private minorUnits (amount: decimal) = int64 (amount * 100m)

    /// The parameters @user and @account, which together name one account.
    let private accountParameters (accountId: AccountId) : (string * obj) list =
        [
            "@user", NormalizedName.value accountId.User :> obj
            "@account", NormalizedName.value accountId.Account :> obj
        ]

    /// The currency the account was created with; None when it was never created.
    let private storedCurrency (database: Query) (accountId: AccountId) : Currency option =
        database.querySingle (
            "select currency from ca_cash where user_name = @user and account_name = @account",
            accountParameters accountId
        )
        |> Option.map (fun row ->
            match Currency.parse (string row.["currency"]) with
            | Ok currency -> currency
            | Error reason -> invalidOp reason)

    /// The version of a new account, and of an account without a stored version.
    let private initialVersion = 1

    let private storedVersion (database: Query) (accountId: AccountId) : int =
        database.querySingle (
            "select version from ca_version where user_name = @user and account_name = @account",
            accountParameters accountId
        )
        |> Option.map (fun row -> Convert.ToInt32 row.["version"])
        |> Option.defaultValue initialVersion

    /// Adds one to the account's version when it is the expected one, and tells whether it was. One
    /// statement compares and writes, so two updates cannot both advance from the same version.
    let private tryAdvance (database: Database) (accountId: AccountId) (expectedVersion: int) : bool =
        database.execute (
            """insert into ca_version (user_name, account_name, version)
               select @user, @account, @expected + 1
               where @expected = coalesce(
                   (select version from ca_version where user_name = @user and account_name = @account), @initial)
               on conflict (user_name, account_name) do update set version = excluded.version""",
            accountParameters accountId
            @ [
                "@expected", expectedVersion :> obj
                "@initial", initialVersion :> obj
            ]
        ) = 1

    let create
        (send: Database -> CurrentAccountCreated -> Result<unit, DatabaseError>)
        (database: Database)
        (accountId: AccountId)
        (currency: Currency)
        : Result<unit, CreateError> =
        match storedCurrency database accountId with
        | Some _ -> Error(CreateError.AlreadyExists accountId)
        | None ->
            database.execute (
                "insert into ca_cash (user_name, account_name, amount, currency) values (@user, @account, 0, @currency)",
                accountParameters accountId @ [ "@currency", Currency.code currency :> obj ]
            )
            |> ignore

            match send database { AccountId = accountId; Currency = currency; Version = initialVersion } with
            | Ok() -> Ok()
            | Error error -> Error(CreateError.MessageNotStored error)

    let updateCashAccount
        (send: Database -> CashUpdate -> Result<unit, DatabaseError>)
        (database: Database)
        (accountId: AccountId)
        (expectedVersion: int)
        (amount: decimal)
        : Result<unit, CashError> =
        match storedCurrency database accountId with
        | None -> Error(CashError.UnknownAccount accountId)
        | Some _ when not (tryAdvance database accountId expectedVersion) ->
            Error(CashError.VersionConflict(expectedVersion, storedVersion database accountId))
        | Some currency ->
            // The amount is rounded to whole minor units by Money.parse, so the stored integer and
            // the reported Money always agree.
            let cash =
                match Money.parse currency (amount.ToString(System.Globalization.CultureInfo.InvariantCulture)) with
                | Ok money -> money
                | Error reason -> invalidOp reason

            database.execute (
                "update ca_cash set amount = @amount where user_name = @user and account_name = @account",
                accountParameters accountId @ [ "@amount", minorUnits (Money.value cash) :> obj ]
            )
            |> ignore

            match send database { AccountId = accountId; Cash = cash; Version = expectedVersion + 1 } with
            | Ok() -> Ok()
            | Error error -> Error(CashError.MessageNotStored error)
