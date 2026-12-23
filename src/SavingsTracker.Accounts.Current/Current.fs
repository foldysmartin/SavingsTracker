namespace SavingsTracker.Accounts

open System
open System.Reflection
open SavingsTracker.Shared
open SavingsTracker.Persistence

type CashUpdate = { AccountId: AccountId; Cash: Money }

type CurrentAccountCreated = { AccountId: AccountId; Currency: Currency }

type CurrentAccount = { AccountId: AccountId; Cash: Money }

type CashError =
    | UnknownAccount of AccountId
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

    let private storedRow (database: Query) (accountId: AccountId) =
        database.query (
            "select amount, currency from ca_cash where account_id = @id",
            [ "@id", AccountId.value accountId :> obj ]
        )
        |> List.tryHead

    let create
        (send: Database -> CurrentAccountCreated -> Result<unit, DatabaseError>)
        (database: Database)
        (accountId: AccountId)
        (currency: Currency)
        : Result<unit, CreateError> =
        match storedRow database accountId with
        | Some _ -> Error(CreateError.AlreadyExists accountId)
        | None ->
            database.execute (
                "insert into ca_cash (account_id, amount, currency) values (@id, 0, @currency)",
                [
                    "@id", AccountId.value accountId :> obj
                    "@currency", Currency.code currency :> obj
                ]
            )
            |> ignore

            match send database { AccountId = accountId; Currency = currency } with
            | Ok() -> Ok()
            | Error error -> Error(CreateError.MessageNotStored error)

    let updateCashAccount
        (send: Database -> CashUpdate -> Result<unit, DatabaseError>)
        (database: Database)
        (accountId: AccountId)
        (amount: decimal)
        : Result<unit, CashError> =
        match storedRow database accountId with
        | None -> Error(CashError.UnknownAccount accountId)
        | Some row ->
            let text (name: string) =
                row
                |> List.tryFind (fun (field, _) -> field = name)
                |> Option.map snd
                |> Option.map string
                |> Option.defaultWith (fun () -> invalidOp (sprintf "The stored cash row carries no %s." name))

            let currency =
                match Currency.parse (text "currency") with
                | Ok parsed -> parsed
                | Error reason -> invalidOp reason

            // The amount is rounded to whole minor units by Money.parse, so the stored integer and
            // the reported Money always agree.
            let cash =
                match Money.parse currency (amount.ToString(System.Globalization.CultureInfo.InvariantCulture)) with
                | Ok money -> money
                | Error reason -> invalidOp reason

            database.execute (
                "update ca_cash set amount = @amount where account_id = @id",
                [
                    "@amount", minorUnits (Money.value cash) :> obj
                    "@id", AccountId.value accountId :> obj
                ]
            )
            |> ignore

            match send database { AccountId = accountId; Cash = cash } with
            | Ok() -> Ok()
            | Error error -> Error(CashError.MessageNotStored error)
