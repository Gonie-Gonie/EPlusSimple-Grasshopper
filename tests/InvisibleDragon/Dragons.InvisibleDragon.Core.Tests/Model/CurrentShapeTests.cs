using Dragons.Tests;

namespace Dragons.InvisibleDragon.Tests.Model;

public sealed class CurrentShapeTests
{
    [Fact]
    public void Geometry()
    {
        CurrentShapeOracle.Verify("dragon-shape-geometry-core", typeof(CurrentShapeTests).FullName + "." + nameof(Geometry),
            PackageInfo.Compatibility.UpstreamCommit, GeometryCoreOracleParityTests.ObserveReviewedShape);
    }

    [Fact]
    public void OpeningsAndAdjacency()
    {
        CurrentShapeOracle.Verify("dragon-shape-opening-adjacency-core",
            typeof(CurrentShapeTests).FullName + "." + nameof(OpeningsAndAdjacency),
            PackageInfo.Compatibility.UpstreamCommit, OpeningAdjacencyCoreOracleParityTests.ObserveReviewedShape);
    }

    [Fact]
    public void Zones()
    {
        CurrentShapeOracle.Verify("dragon-shape-zone-core", typeof(CurrentShapeTests).FullName + "." + nameof(Zones),
            PackageInfo.Compatibility.UpstreamCommit, ZoneCoreOracleParityTests.ObserveReviewedShape);
    }
}
