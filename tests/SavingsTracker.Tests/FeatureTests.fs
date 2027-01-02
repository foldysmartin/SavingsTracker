namespace SavingsTracker.Tests

open global.Xunit
open TickSpec

module FeatureTests =
    let source =
        TickSpec.Xunit.AssemblyStepDefinitionsSource(System.Reflection.Assembly.GetExecutingAssembly())

    let private theories (resource: string) =
        source.ScenariosFromEmbeddedResource resource
        |> TickSpec.Xunit.MemberData.ofScenarios
        |> Seq.map (fun row -> [| row.[0] :> obj |])

    type ImportFeature() =
        static member Scenarios: seq<obj[]> = theories "SavingsTracker.Tests.Import.Features.Import.feature"

        [<Theory; MemberData(nameof ImportFeature.Scenarios)>]
        member _.``Import feature scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type VersioningFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Transactions.Features.Versioning.feature"

        [<Theory; MemberData(nameof VersioningFeature.Scenarios)>]
        member _.``Versioning feature scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type OverviewFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Overview.Features.Overview.feature"

        [<Theory; MemberData(nameof OverviewFeature.Scenarios)>]
        member _.``Overview feature scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type InterestAndTaxFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Transactions.Features.InterestAndTax.feature"

        [<Theory; MemberData(nameof InterestAndTaxFeature.Scenarios)>]
        member _.``Interest and tax scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type CashKindsFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Overview.Features.CashKinds.feature"

        [<Theory; MemberData(nameof CashKindsFeature.Scenarios)>]
        member _.``Cash-only kind scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type AccountUsersFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Accounts.Features.AccountUsers.feature"

        [<Theory; MemberData(nameof AccountUsersFeature.Scenarios)>]
        member _.``Account user scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type AccountListFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Overview.Features.AccountList.feature"

        [<Theory; MemberData(nameof AccountListFeature.Scenarios)>]
        member _.``Account list scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type UsersFeature() =
        static member Scenarios: seq<obj[]> = theories "SavingsTracker.Tests.Users.Features.Users.feature"

        [<Theory; MemberData(nameof UsersFeature.Scenarios)>]
        member _.``User scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type OversellingFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Transactions.Features.Overselling.feature"

        [<Theory; MemberData(nameof OversellingFeature.Scenarios)>]
        member _.``Overselling scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type AccountsFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Accounts.Features.Accounts.feature"

        [<Theory; MemberData(nameof AccountsFeature.Scenarios)>]
        member _.``User page scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type AccountDetailFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Accounts.Features.AccountDetail.feature"

        [<Theory; MemberData(nameof AccountDetailFeature.Scenarios)>]
        member _.``Account detail scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type CurrentAccountFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Accounts.Features.CurrentAccount.feature"

        [<Theory; MemberData(nameof CurrentAccountFeature.Scenarios)>]
        member _.``Current account scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type AccountScopingFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Accounts.Features.AccountScoping.feature"

        [<Theory; MemberData(nameof AccountScopingFeature.Scenarios)>]
        member _.``Account scoping scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type ManualEntryFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Transactions.Features.ManualEntry.feature"

        [<Theory; MemberData(nameof ManualEntryFeature.Scenarios)>]
        member _.``Manual entry scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type UnknownSecurityFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Transactions.Features.UnknownSecurity.feature"

        [<Theory; MemberData(nameof UnknownSecurityFeature.Scenarios)>]
        member _.``Unknown security scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type AccountCurrencyFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Transactions.Features.AccountCurrency.feature"

        [<Theory; MemberData(nameof AccountCurrencyFeature.Scenarios)>]
        member _.``Account currency scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type SecurityCategoriesFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Securities.Features.Categories.feature"

        [<Theory; MemberData(nameof SecurityCategoriesFeature.Scenarios)>]
        member _.``Security categories scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type AllocationsFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Allocations.Features.Allocations.feature"

        [<Theory; MemberData(nameof AllocationsFeature.Scenarios)>]
        member _.``Allocations scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type CashAllocationsFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Allocations.Features.CashAllocations.feature"

        [<Theory; MemberData(nameof CashAllocationsFeature.Scenarios)>]
        member _.``Cash allocations scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type EmergencyCashFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.EmergencyCash.Features.EmergencyCash.feature"

        [<Theory; MemberData(nameof EmergencyCashFeature.Scenarios)>]
        member _.``Emergency cash scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type TargetAllocationFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.TargetAllocation.Features.TargetAllocation.feature"

        [<Theory; MemberData(nameof TargetAllocationFeature.Scenarios)>]
        member _.``Target allocation scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type SavingsCreationFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Savings.Features.SavingsCreation.feature"

        [<Theory; MemberData(nameof SavingsCreationFeature.Scenarios)>]
        member _.``Savings creation scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type FormContractFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Web.Features.FormContract.feature"

        [<Theory; MemberData(nameof FormContractFeature.Scenarios)>]
        member _.``Form contract scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type SecuritiesPageFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Web.Features.Securities.feature"

        [<Theory; MemberData(nameof SecuritiesPageFeature.Scenarios)>]
        member _.``Securities page scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type HomeFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Web.Features.Home.feature"

        [<Theory; MemberData(nameof HomeFeature.Scenarios)>]
        member _.``Home page scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type UserSuggestionsFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Web.Features.UserSuggestions.feature"

        [<Theory; MemberData(nameof UserSuggestionsFeature.Scenarios)>]
        member _.``User suggestion scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type PagesAfterSaveFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Web.Features.PagesAfterSave.feature"

        [<Theory; MemberData(nameof PagesAfterSaveFeature.Scenarios)>]
        member _.``Pages after a save scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type EmergencyCashPageFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Web.Features.EmergencyCash.feature"

        [<Theory; MemberData(nameof EmergencyCashPageFeature.Scenarios)>]
        member _.``Emergency cash page scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type TargetAllocationPageFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Web.Features.TargetAllocation.feature"

        [<Theory; MemberData(nameof TargetAllocationPageFeature.Scenarios)>]
        member _.``Target allocation page scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type ExchangeRatesFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Rates.Features.ExchangeRates.feature"

        [<Theory; MemberData(nameof ExchangeRatesFeature.Scenarios)>]
        member _.``Exchange rates scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type PriceRefreshFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Accounts.Features.PriceRefresh.feature"

        [<Theory; MemberData(nameof PriceRefreshFeature.Scenarios)>]
        member _.``Price refresh scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type CredentialsFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Authentication.Features.Credentials.feature"

        [<Theory; MemberData(nameof CredentialsFeature.Scenarios)>]
        member _.``Credentials scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type AuthenticatorCodeFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Authentication.Features.AuthenticatorCode.feature"

        [<Theory; MemberData(nameof AuthenticatorCodeFeature.Scenarios)>]
        member _.``Authenticator code scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type LoginFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Web.Features.Login.feature"

        [<Theory; MemberData(nameof LoginFeature.Scenarios)>]
        member _.``Login scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario
