namespace SavingsTracker.Broker

open SavingsTracker.Shared
open SavingsTracker.Persistence

type Security =
    {
        Isin: Isin
        Owned: Quantity
        TotalCost: Money
        TotalSold: Money
        Dividends: Money
    }

type Broker =
    {
        Broker: BrokerId
        Cash: Money
        Securities: Security list
    }

type OverviewError = CurrencyMismatch of MoneyError

module Overview =
    let schemaScript: string = failwith "not implemented"

    let update
        (database: Database)
        (brokerId: BrokerId)
        (transactions: Transaction list)
        : Result<unit, OverviewError> =
        ignore database
        ignore brokerId
        ignore transactions
        failwith "not implemented"

    let read (database: Database) (brokerId: BrokerId) : Broker =
        ignore database
        ignore brokerId
        failwith "not implemented"
