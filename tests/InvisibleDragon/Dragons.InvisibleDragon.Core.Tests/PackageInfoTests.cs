using System.Text.Json;
using Dragons.UpstreamTracker;

namespace Dragons.InvisibleDragon.Tests;

public sealed class PackageInfoTests
{
    [Fact]
    public void PackageHasIndependentVersionAndUpstreamCompatibility()
    {
        Assert.Equal("0.2.0", PackageInfo.Version);
        using Stream stream = typeof(PackageInfoTests).Assembly.GetManifestResourceStream("upstream-metadata.json")
            ?? throw new FileNotFoundException("The pinned Python package metadata is missing.");
        using JsonDocument metadata = JsonDocument.Parse(stream);
        string? version = metadata.RootElement.GetProperty("idragon_version").GetString();
        string? commit = metadata.RootElement.GetProperty("upstream_commit").GetString();
        Assert.Equal(commit, PackageInfo.Compatibility.UpstreamCommit);
        Assert.Equal(version, PackageInfo.Compatibility.UpstreamVersion);
        TrustedEvidenceRecorder.Record("idragon-package-info-version",
            typeof(PackageInfoTests).FullName + "." + nameof(PackageHasIndependentVersionAndUpstreamCompatibility),
            "not_applicable", new { commit, python_version = version, native_version = PackageInfo.Compatibility.UpstreamVersion });
    }
}
