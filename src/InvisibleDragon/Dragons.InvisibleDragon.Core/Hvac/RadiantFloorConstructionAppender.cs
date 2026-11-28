using Dragons.BuildingEnergy.Contracts;
using Dragons.InvisibleDragon.Idf;
using Dragons.InvisibleDragon.Internal;
using Dragons.InvisibleDragon.Shape;

namespace Dragons.InvisibleDragon.Hvac;

/// <summary>Adds radiant-floor mortar layers to an existing IDF, including the reverse side of adjacent surfaces.</summary>
public sealed class RadiantFloorConstructionAppender
{
    private readonly SupplySystem _supply;
    private readonly Zone _zone;
    private readonly IReadOnlyDictionary<EntityId, Surface> _surfacesById;

    public RadiantFloorConstructionAppender(SupplySystem supply, Zone zone, IReadOnlyDictionary<EntityId, Surface> surfacesById)
    {
        _supply = supply is RadiantFloor or ElectricRadiantFloor ? supply
            : throw new ArgumentException("A hydronic or electric radiant floor is required.", nameof(supply));
        _zone = DomainGuard.NotNull(zone, nameof(zone));
        _surfacesById = DomainGuard.NotNull(surfacesById, nameof(surfacesById));
    }

    public void Run(IdfDocument document)
    {
        DomainGuard.NotNull(document, nameof(document));
        string equipment = _supply.ObjectNameFor(_zone);
        string lower = RadiantFloor.LowerLayerName(equipment);
        string upper = RadiantFloor.UpperLayerName(equipment);
        var targets = _supply is RadiantFloor ? RadiantFloor.GetTargetSurfaces(_zone) : ElectricRadiantFloor.GetTargetSurfaces(_zone);
        var direct = new HashSet<string>(StringComparer.Ordinal);
        var adjacent = new HashSet<string>(StringComparer.Ordinal);
        foreach (Surface floor in targets)
        {
            direct.Add($"{floor.Construction.Name}:for:{floor.Name}");
            if (floor.Boundary.AdjacentSurfaceId is EntityId id)
            {
                Surface opposite = _surfacesById[id];
                adjacent.Add($"{opposite.Construction.Name}:for:{opposite.Name}");
            }
        }
        foreach (IdfObject item in document["Construction"])
        {
            if (item.Name is not string name) continue;
            if (direct.Contains(name))
            {
                int count = item.Fields.Skip(1).Count(field => field.Value.Length > 0);
                SetLayer(item, count + 1, lower);
                SetLayer(item, count + 2, upper);
            }
            if (adjacent.Contains(name))
            {
                string[] existing = item.Fields.Skip(1).Select(field => field.Value).Where(value => value.Length > 0).ToArray();
                for (int i = 0; i < existing.Length; i++) SetLayer(item, i + 3, existing[i]);
                SetLayer(item, 1, upper);
                SetLayer(item, 2, lower);
            }
        }
    }

    private static void SetLayer(IdfObject construction, int position, string material)
    {
        // The current EnergyPlus Construction IDD has one name and ten material layers.
        if (position >= (construction.Definition?.Fields.Count ?? 11))
            throw new ArgumentOutOfRangeException(nameof(position), position, "The layer exceeds the EnergyPlus Construction definition.");
        construction[position] = material;
    }
}
