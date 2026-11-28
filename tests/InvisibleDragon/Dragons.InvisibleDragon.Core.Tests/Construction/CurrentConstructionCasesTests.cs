using Dragons.Construction.Tests;

namespace Dragons.InvisibleDragon.Tests.Construction;

public sealed class CurrentConstructionCasesTests
{
    [Fact]
    public void MatchesCurrentConstructionInputs()
    {
        string test = typeof(CurrentConstructionCasesTests).FullName + "." + nameof(MatchesCurrentConstructionInputs);
        CurrentConstructionCaseEvidence.Run(typeof(ConstructionCoreOracleParityTests), "dragon_construction_core", test);
        CurrentConstructionCaseEvidence.Run(typeof(AirBoundaryCoreOracleParityTests), "dragon_construction_air_boundary_core", test);
    }
}
