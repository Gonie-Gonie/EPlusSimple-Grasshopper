using Dragons.InvisibleDragon.Model;

namespace Dragons.SimpleDragon;

/// <summary>
/// Owns the one EnergyPlus execution profile used by both single and batch
/// SimpleDragon simulations. Compatibility-export defaults remain independent.
/// </summary>
internal static class SimpleDragonExecutionIdf
{
    internal const string ProfileIdentity = "energyplus-26.2-simpledragon-execution-v2";

    internal static EnergyModelIdfOptions CreateOptions() =>
        new()
        {
            ThrowOnValidationErrors = false,
            UseLegacyRectangularFenestration = true,
            UseLegacySimpleDragonScheduleMetadata = true,
            UseLegacySimpleDragonDefaultObjectFields = true,
            UseLegacySimpleDragonUsedProfileScheduleSelection = true,
            UseLegacySimpleDragonHvacTopology = false,
            UseZeroFlowElectricRadiantControl = true,
            UseLegacySimpleDragonVentilation = true,
        };
}
