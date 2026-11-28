using Dragons.InvisibleDragon.Hvac;
using Dragons.InvisibleDragon.Idf;
using Dragons.InvisibleDragon.Internal;
using Dragons.InvisibleDragon.Shape;

namespace Dragons.InvisibleDragon.Model;

public static class EnergyModelDemand
{
    /// <summary>Add one conditioned zone's ideal-loads system and return the name created by ExpandObjects.</summary>
    public static string AddDemandSystem(this EnergyModel model, IdfDocument document, Zone zone, EnergyModelIdfOptions? options = null)
    {
        Guard.NotNull(model, nameof(model));
        Guard.NotNull(document, nameof(document));
        Guard.NotNull(zone, nameof(zone));
        if (!model.IsConditionedZone(zone))
        {
            throw new ArgumentException($"Zone '{zone.Name}' is not conditioned.", nameof(zone));
        }
        if (document["HVACTemplate:Zone:IdealLoadsAirSystem"].Any(item => item.Count > 0 && item[0] == zone.Name))
        {
            throw new InvalidOperationException($"An ideal-loads template already exists for zone '{zone.Name}'.");
        }
        var context = new IdfGenerationContext(document.Schema, options);
        SupplyGroup supply = model.HvacAssignments.First(item => item.ZoneId.Equals(zone.Id)).Supply;
        string heating = EnergyModelIdfAssembler.AppendDemandAvailability(document, context, zone, supply, heating: true);
        string cooling = EnergyModelIdfAssembler.AppendDemandAvailability(document, context, zone, supply, heating: false);
        string thermostat = $"EPS_DEMAND_THERMOSTAT:{zone.Name}";
        document.Append(context.CreateRaw("HVACTemplate:Thermostat", thermostat,
            zone.Profile.HeatingSetpoint!.Name, null, zone.Profile.CoolingSetpoint!.Name));
        document.Append(context.CreateRaw("HVACTemplate:Zone:IdealLoadsAirSystem",
            zone.Name, thermostat, "ALLON", 50, 13, 0.0156, 0.0077,
            "NoLimit", null, null, "NoLimit", null, null, heating, cooling,
            "None", null, null, "None", null, "None", null, null, null, null,
            "None", "NoEconomizer", "None"));
        return $"{zone.Name} Ideal Loads Air System";
    }

    /// <summary>Append building-wide sensible heating and cooling demand meters and their monthly report.</summary>
    public static void AddDemandOutputs(IdfDocument document, IReadOnlyList<string> equipmentNames)
    {
        Guard.NotNull(document, nameof(document));
        Guard.NotNull(equipmentNames, nameof(equipmentNames));
        if (equipmentNames.Count == 0)
        {
            return;
        }
        var context = new IdfGenerationContext(document.Schema);
        foreach (string mode in new[] { "Heating", "Cooling" })
        {
            var fields = new List<object?> { "EPS_DEMAND_" + mode.ToUpperInvariant(), "Generic" };
            foreach (string equipmentName in equipmentNames)
            {
                fields.Add(equipmentName);
                fields.Add($"Zone Ideal Loads Zone Sensible {mode} Energy");
            }
            document.Append(context.CreateRaw("Meter:Custom", fields.ToArray()));
        }
        document.Append(context.CreateRaw("Output:Table:Monthly", "EPS_DEMAND_MONTHLY", 6,
            "EPS_DEMAND_HEATING", "SumOrAverage", "EPS_DEMAND_COOLING", "SumOrAverage"));
    }
}
