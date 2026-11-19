namespace SavingsTracker.Tests

open global.Xunit

module FeatureTests =
    let source =
        TickSpec.Xunit.AssemblyStepDefinitionsSource(System.Reflection.Assembly.GetExecutingAssembly())

    type TempFeature() =
        static member Scenarios: seq<obj[]> =
            source.ScenariosFromEmbeddedResource "SavingsTracker.Tests.Temp.Features.Temp.feature"
            |> TickSpec.Xunit.MemberData.ofScenarios
            |> Seq.map (fun row -> [| row.[0] :> obj |])

        [<Theory; MemberData(nameof TempFeature.Scenarios)>]
        member _.``Temp feature scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario
