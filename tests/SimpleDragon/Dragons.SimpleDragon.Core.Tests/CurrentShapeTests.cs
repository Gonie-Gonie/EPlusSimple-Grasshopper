using Dragons.Tests;

namespace Dragons.SimpleDragon.Tests;

public sealed class CurrentShapeTests
{
    [Fact]
    public void BuildingGeometry()
    {
        CurrentShapeOracle.Verify("epsimple-shape-core", typeof(CurrentShapeTests).FullName + "." + nameof(BuildingGeometry),
            PackageInfo.Compatibility.UpstreamCommit, ShapeCoreOracleParityTests.ObserveReviewedShape);
    }
}
