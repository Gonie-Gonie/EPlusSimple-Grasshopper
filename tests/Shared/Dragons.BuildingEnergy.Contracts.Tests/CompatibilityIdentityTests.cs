namespace Dragons.BuildingEnergy.Contracts.Tests;

public sealed class CompatibilityIdentityTests
{
    [Fact]
    public void CurrentIdentityPinsThePlannedUpstreamCommit()
    {
        Assert.Equal(
            "03183298e7faac30a79c1345e3bbfd1aac295382",
            CompatibilityIdentity.Current.UpstreamCommit);
        Assert.Equal("26.2.0", CompatibilityIdentity.Current.EnergyPlusVersion);
    }
}
