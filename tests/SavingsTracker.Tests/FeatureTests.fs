namespace SavingsTracker.Tests

open global.Xunit

module FeatureTests =
    let source =
        TickSpec.Xunit.AssemblyStepDefinitionsSource(System.Reflection.Assembly.GetExecutingAssembly())

    type ImportFeature() =
        static member Scenarios: seq<obj[]> =
            source.ScenariosFromEmbeddedResource "SavingsTracker.Tests.Import.Features.Import.feature"
            |> TickSpec.Xunit.MemberData.ofScenarios
            |> Seq.map (fun row -> [| row.[0] :> obj |])

        [<Theory; MemberData(nameof ImportFeature.Scenarios)>]
        member _.``Import feature scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario
