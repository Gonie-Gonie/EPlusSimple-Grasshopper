namespace Dragons.EnergyPlus.Runtime;

/// <summary>
/// Immutable identity of the EnergyPlus executable set supported by version 0.1.
/// </summary>
public sealed record EnergyPlusRuntimeIdentity(
    string Version,
    string Build,
    string EnergyPlusExecutableSha256,
    string IddSha256,
    string ExpandObjectsSha256)
{
    public static EnergyPlusRuntimeIdentity Supported { get; } = new(
        "26.2.0",
        "4bd7a1f26f",
        "71278a62c9c3871922b3f7ee28a3c7c9f658caa995a934fccb92e8f8965a3977",
        "c307d88afba83fba3603c04899b0ec063f7472879d80d5cfa75020202707d55f",
        "29e7812dfa5008dc9dfa423684db1c1f5424b357b90a29a2eb0a2f28e4a1c0dd");
}
