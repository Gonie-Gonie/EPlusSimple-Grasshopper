using System.Collections.ObjectModel;

namespace Dragons.InvisibleDragon.Idd;

/// <summary>Named extensible-group capacities used by the compatible Python package.</summary>
public static class IddCapacityProfile
{
    public const string HotfixRevision = "rooms1000-equipment80-meter1200-r2";

    /// <summary>Python startup defaults. Native extensible groups can grow beyond these values.</summary>
    public static IReadOnlyDictionary<string, int> DefaultCapacities { get; } =
        new ReadOnlyDictionary<string, int>(new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["ZoneTerminalUnitList"] = 1200,
            ["BranchList"] = 1200,
            ["Connector:Splitter"] = 1200,
            ["Connector:Mixer"] = 1200,
            ["ZoneHVAC:EquipmentList"] = 80,
            ["ZoneHVAC:LowTemperatureRadiant:SurfaceGroup"] = 600,
            ["NodeList"] = 600,
            ["OutdoorAir:NodeList"] = 600,
            ["Schedule:Compact"] = 600,
            ["Meter:Custom"] = 1200,
        });

    /// <summary>Load the official dictionary and optionally create an exclusive, source-bound cache.</summary>
    public static IddSchema Install(string iddPath, string? saveAs = null)
    {
        IddSchema schema = IddParser.ParseFile(iddPath);
        if (saveAs is not null)
        {
            string destination = Path.GetFullPath(saveAs);
            string temporary = Path.Combine(Path.GetDirectoryName(destination)!, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var cache = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    IddSchemaCache.Write(cache, schema, leaveOpen: true);
                }
                File.Move(temporary, destination);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        return schema;
    }
}
