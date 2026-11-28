using Dragons.Construction.Tests;

namespace Dragons.SimpleDragon.Tests;

public sealed class CurrentConstructionCasesTests
{
    [Fact]
    public void MatchesCurrentConstructionInputs()
    {
        string test = typeof(CurrentConstructionCasesTests).FullName + "." + nameof(MatchesCurrentConstructionInputs);
        CurrentConstructionCaseEvidence.Run(typeof(ConstructionCoreOracleParityTests), "epsimple_construction_core", test);
    }
}
