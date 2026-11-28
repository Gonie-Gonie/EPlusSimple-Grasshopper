using System.Collections.ObjectModel;
using Dragons.BuildingEnergy.Contracts;
using Dragons.SimpleDragon.Internal;

namespace Dragons.SimpleDragon;

/// <summary>
/// Rhino-free aggregate represented by the GRM building-energy input format.
/// </summary>
public sealed class GreenRetrofitModel
{
    public GreenRetrofitModel(
        string name,
        double northAxis,
        string address,
        DateTime vintage,
        bool isMultifamilyHousing,
        IEnumerable<BuildingFloor> floors,
        IEnumerable<Material> materials,
        IEnumerable<SurfaceConstruction> surfaceConstructions,
        IEnumerable<FenestrationConstruction> fenestrationConstructions,
        IEnumerable<SourceSystem>? sourceSystems = null,
        IEnumerable<SupplySystem>? supplySystems = null,
        IEnumerable<VentilationSystem>? ventilationSystems = null,
        IEnumerable<PhotovoltaicSystem>? photovoltaicSystems = null,
        WeatherSelection? weather = null,
        bool legacyGrm = false,
        IEnumerable<UsageProfile>? customProfiles = null,
        IEnumerable<string>? photovoltaicAssignments = null,
        IEnumerable<WindTurbineSystem>? windTurbines = null,
        IEnumerable<string>? windTurbineAssignments = null)
    {
        Name = DomainSupport.RequiredText(name, nameof(name));
        if (double.IsNaN(northAxis) || double.IsInfinity(northAxis) || northAxis <= -360d || northAxis >= 360d)
        {
            throw new ArgumentOutOfRangeException(nameof(northAxis), northAxis, "North axis must be in (-360, 360).");
        }

        NorthAxis = northAxis;
        Address = DomainSupport.RequiredText(address, nameof(address));
        Vintage = vintage.Date;
        IsMultifamilyHousing = isMultifamilyHousing;
        Floors = Copy(floors, nameof(floors));
        Materials = Copy(materials, nameof(materials));
        SurfaceConstructions = Copy(surfaceConstructions, nameof(surfaceConstructions));
        FenestrationConstructions = Copy(fenestrationConstructions, nameof(fenestrationConstructions));
        SourceSystems = Copy(sourceSystems ?? Array.Empty<SourceSystem>(), nameof(sourceSystems));
        SupplySystems = Copy(supplySystems ?? Array.Empty<SupplySystem>(), nameof(supplySystems));
        VentilationSystems = Copy(
            ventilationSystems ?? Array.Empty<VentilationSystem>(),
            nameof(ventilationSystems));
        PhotovoltaicSystems = Copy(
            photovoltaicSystems ?? Array.Empty<PhotovoltaicSystem>(),
            nameof(photovoltaicSystems));
        EnsureUnique(Floors.SelectMany(floor => floor.Zones).Select(zone => zone.Id.Value), "zone");
        EnsureUnique(Materials.Select(item => item.Id.Value), "material");
        EnsureUnique(SurfaceConstructions.Select(item => item.Id.Value), "surface construction");
        EnsureUnique(FenestrationConstructions.Select(item => item.Id.Value), "fenestration construction");
        EnsureUnique(SourceSystems.Select(item => item.Id.Value), "source system");
        EnsureUnique(SupplySystems.Select(item => item.Id.Value), "supply system");
        EnsureUnique(VentilationSystems.Select(item => item.Id.Value), "ventilation system");
        WindTurbines = Copy(windTurbines ?? Array.Empty<WindTurbineSystem>(), nameof(windTurbines));
        WindTurbineAssignments = Array.AsReadOnly((windTurbineAssignments ?? WindTurbines.Select(item => item.Id.Value)).ToArray());
        EnsureUnique(PhotovoltaicSystems.Select(item => item.Id.Value).Concat(WindTurbines.Select(item => item.Id.Value)), "renewable");
        Weather = weather;
        LegacyGrm = legacyGrm;
        CustomProfiles = Copy(customProfiles ?? Zones.Select(zone => zone.Profile)
            .OfType<UsageProfile>().Where(profile => profile.Source == UsageProfileSource.Custom)
            .GroupBy(profile => profile.Id.Value).Select(group => group.First()), nameof(customProfiles));
        EnsureUnique(CustomProfiles.Select(profile => profile.Id.Value), "profile");
        PhotovoltaicAssignments = Array.AsReadOnly((photovoltaicAssignments ??
            PhotovoltaicSystems.Select(system => system.Id.Value)).ToArray());
        Id = DeterministicDomainId.Create(
            "GRM",
            Name,
            Address,
            Vintage,
            NorthAxis,
            IsMultifamilyHousing);
    }

    public EntityId Id { get; }

    public string Name { get; }

    public double NorthAxis { get; }

    public string Address { get; }

    public DateTime Vintage { get; }

    public bool IsMultifamilyHousing { get; }

    public IReadOnlyList<BuildingFloor> Floors { get; }

    public IReadOnlyList<Zone> Zones => Floors.SelectMany(floor => floor.Zones).ToArray();

    public IReadOnlyList<Material> Materials { get; }

    public IReadOnlyList<SurfaceConstruction> SurfaceConstructions { get; }

    public IReadOnlyList<FenestrationConstruction> FenestrationConstructions { get; }

    public IReadOnlyList<SourceSystem> SourceSystems { get; }

    public IReadOnlyList<SupplySystem> SupplySystems { get; }

    public IReadOnlyList<VentilationSystem> VentilationSystems { get; }

    public IReadOnlyList<PhotovoltaicSystem> PhotovoltaicSystems { get; }

    public WeatherSelection? Weather { get; }

    internal bool LegacyGrm { get; }

    public IReadOnlyList<UsageProfile> CustomProfiles { get; }

    public IReadOnlyList<WindTurbineSystem> WindTurbines { get; }

    public IReadOnlyList<string> WindTurbineAssignments { get; }

    public IReadOnlyList<string> PhotovoltaicAssignments { get; }

    public IReadOnlyList<Zone> ConditionedZones => Zones.Where(zone => zone.IsConditioned).ToArray();

    public IReadOnlyList<Zone> UnconditionedZones => Zones.Where(zone => !zone.IsConditioned).ToArray();

    /// <summary>Source equipment used by the zone supplies, in first-use order.</summary>
    public IReadOnlyList<SourceSystem> AssignedSourceSystems => Zones.SelectMany(zone => zone.SupplySystems)
        .Select(supply => supply.SourceSystem).OfType<SourceSystem>()
        .GroupBy(source => source.Id.Value, StringComparer.Ordinal).Select(group => group.Last()).ToArray();

    public IReadOnlyDictionary<string, FenestrationConstruction> GetUniqueFenestrationConstructions() =>
        Zones.SelectMany(zone => zone.Surfaces).SelectMany(surface => surface.Fenestrations)
            .Select(opening => opening.Construction).OfType<FenestrationConstruction>()
            .GroupBy(construction => construction.Id.Value, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);

    /// <summary>Returns the assigned construction IDs. Reserved constructions have a null explicit definition.</summary>
    public IReadOnlyDictionary<string, SurfaceConstruction?> GetUniqueSurfaceConstructions() =>
        Zones.SelectMany(zone => zone.Surfaces).GroupBy(surface => surface.ConstructionReferenceKind switch
        {
            SurfaceConstructionReferenceKind.Unknown => SpecialTag.Special + "CTSF-VINTAGE_REGULATION",
            SurfaceConstructionReferenceKind.CurrentRegulation => SpecialTag.Special + "CTSF-CURRENT_REGULATION",
            SurfaceConstructionReferenceKind.Open => SpecialTag.Special + "CTSF-OPEN",
            _ => surface.ConstructionId!,
        }, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Last().Construction, StringComparer.Ordinal);

    public IReadOnlyDictionary<string, Material> GetUniqueMaterials() =>
        GetUniqueSurfaceConstructions().Values.OfType<SurfaceConstruction>().SelectMany(construction => construction.Layers)
            .Select(layer => layer.Material).GroupBy(material => material.Id.Value, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);

    public IReadOnlyDictionary<string, UsageProfile> GetUniqueProfiles() =>
        Zones.Select(zone => zone.Profile).OfType<UsageProfile>()
            .GroupBy(profile => profile.Source == UsageProfileSource.Custom ? profile.Id.Value : SpecialTag.Database + profile.Name,
                StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);

    public double Area => Zones.Sum(zone => zone.GetArea(this));

    public IReadOnlyList<Surface> ExteriorWalls => Zones
        .SelectMany(zone => zone.Surfaces)
        .Where(surface => surface.Type == SurfaceType.Wall
            && surface.BoundaryCondition == SurfaceBoundaryCondition.Outdoors)
        .ToArray();

    public IReadOnlyList<Surface> ExteriorRoofs => Zones
        .SelectMany(zone => zone.Surfaces)
        .Where(surface => surface.Type == SurfaceType.Ceiling
            && surface.BoundaryCondition == SurfaceBoundaryCondition.Outdoors)
        .ToArray();

    public IReadOnlyList<Surface> ExteriorFloors => Zones
        .SelectMany(zone => zone.Surfaces)
        .Where(surface => surface.Type == SurfaceType.Floor
            && (surface.BoundaryCondition == SurfaceBoundaryCondition.Outdoors
                || surface.BoundaryCondition == SurfaceBoundaryCondition.Ground))
        .ToArray();

    public IReadOnlyList<Fenestration> ExteriorWindows => ExteriorWalls
        .SelectMany(surface => surface.Fenestrations)
        .Where(opening => opening.Type == FenestrationType.Window
            || opening.Type == FenestrationType.GlassDoor)
        .ToArray();

    public double AverageExteriorWallUValue => WeightedSurfaceUValue(ExteriorWalls);

    public double AverageExteriorRoofUValue => WeightedSurfaceUValue(ExteriorRoofs);

    public double AverageExteriorFloorUValue => WeightedSurfaceUValue(ExteriorFloors);

    public double AverageWindowUValue => WeightedAverage(
        ExteriorWindows.Where(item => item.Construction is not null),
        item => item.Area,
        item => item.Construction!.UValue);

    public double AverageLightDensity => WeightedAverage(
        Zones,
        zone => zone.GetArea(this),
        zone => zone.LightDensity ?? 0d);

    public double AverageInfiltration => WeightedAverage(
        Zones,
        zone => zone.GetArea(this) * zone.Height,
        zone => zone.Infiltration);

    private double WeightedSurfaceUValue(IEnumerable<Surface> surfaces)
    {
        return WeightedAverage(surfaces, surface => surface.Area, surface =>
        {
            if (surface.Construction is not null)
            {
                return surface.Construction.GetUValue();
            }
            if (Weather is null || surface.ConstructionReferenceKind is not
                (SurfaceConstructionReferenceKind.Unknown or SurfaceConstructionReferenceKind.CurrentRegulation))
            {
                return 0d;
            }
            bool current = surface.ConstructionReferenceKind == SurfaceConstructionReferenceKind.CurrentRegulation;
            return SimpleDragonDatabase.Default.SurfaceConstructions.FindRegulated(
                current ? DateTime.Today : Vintage, surface.Type, surface.BoundaryCondition,
                current ? Weather.CurrentClimateRegion : Weather.ClimateRegion,
                isMultifamilyHousing: IsMultifamilyHousing).Value?.GetUValue() ?? 0d;
        });
    }

    private static double WeightedAverage<T>(
        IEnumerable<T> items,
        Func<T, double> weight,
        Func<T, double> value)
    {
        double weightSum = 0d;
        double weightedValue = 0d;
        foreach (T item in items)
        {
            double itemWeight = weight(item);
            weightSum += itemWeight;
            weightedValue += itemWeight * value(item);
        }

        return weightSum > 0d ? weightedValue / weightSum : 0d;
    }

    private static ReadOnlyCollection<T> Copy<T>(IEnumerable<T> items, string parameterName)
        where T : class
    {
        DomainSupport.NotNull(items, parameterName);
        T[] copy = items.ToArray();
        if (copy.Any(item => item is null))
        {
            throw new ArgumentException("An item cannot be null.", parameterName);
        }

        return Array.AsReadOnly(copy);
    }

    private static void EnsureUnique(IEnumerable<string> ids, string description)
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in ids)
        {
            if (!known.Add(id))
            {
                throw new ArgumentException("Duplicate " + description + " ID '" + id + "'.");
            }
        }
    }
}
