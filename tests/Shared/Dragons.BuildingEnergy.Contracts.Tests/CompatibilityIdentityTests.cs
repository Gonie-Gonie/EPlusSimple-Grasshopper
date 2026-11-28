namespace Dragons.BuildingEnergy.Contracts.Tests;

public sealed class CompatibilityIdentityTests
{
    [Fact]
    public void CurrentIdentityPinsThePlannedUpstreamCommit()
    {
        Assert.Equal(
            "36bdd95bc4cba26ef95848f5c99d910f4646d33b",
            CompatibilityIdentity.Current.UpstreamCommit);
        Assert.Equal("26.2.0", CompatibilityIdentity.Current.EnergyPlusVersion);
    }
}
