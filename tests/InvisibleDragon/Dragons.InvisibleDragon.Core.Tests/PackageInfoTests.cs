namespace Dragons.InvisibleDragon.Tests;

public sealed class PackageInfoTests
{
    [Fact]
    public void PackageHasIndependentVersionAndUpstreamCompatibility()
    {
        Assert.Equal("0.2.0", PackageInfo.Version);
        Assert.Equal("0.8.1", PackageInfo.Compatibility.UpstreamVersion);
    }
}
