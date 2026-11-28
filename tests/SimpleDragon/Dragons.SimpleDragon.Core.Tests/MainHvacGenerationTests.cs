using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Dragons.BuildingEnergy.Contracts;
using Dragons.InvisibleDragon.Idf;
using Dragons.InvisibleDragon.Model;
using Dragons.UpstreamTracker;
using Hvac = Dragons.InvisibleDragon.Hvac;

namespace Dragons.SimpleDragon.Tests;

public sealed class MainHvacGenerationTests
{
    [Fact]
    public void ObservesCurrentDhwVentilatorAndGeneratorAuthoring()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "upstream", "main.lock.json"))) root = root.Parent;
        string fixtures = Path.Combine(root!.FullName, "fixtures");
        byte[] bytes = File.ReadAllBytes(Path.Combine(fixtures, "reference", "python-0.8.2", "hvac-generation.json"));
        string binding = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        using JsonDocument corpus = JsonDocument.Parse(bytes);
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(fixtures, "compatibility", "cases.json")));
        JsonElement tolerance = manifest.RootElement.GetProperty("tolerances");
        double absolute = tolerance.GetProperty("idf_absolute").GetDouble();
        double relative = tolerance.GetProperty("idf_relative").GetDouble();
        var seed = GrmReader.Read(File.ReadAllText(Path.Combine(fixtures, "simple-dragon", "0.8.2", "grm", "ASHRAE 140 modified.grm"))).RequireModel();
        var zone = GreenRetrofitConverter.Convert(seed).RequireEnergyModel().Zones[0];
        foreach (JsonElement group in corpus.RootElement.GetProperty("groups").EnumerateArray())
        {
            string family = group.GetProperty("class").GetString()!;
            var observations = new Dictionary<string, List<object>>(StringComparer.Ordinal);
            void Add(string field, object row)
            {
                if (!observations.TryGetValue(field, out var values)) observations.Add(field, values = new());
                values.Add(row);
            }
            foreach (JsonElement probe in group.GetProperty("cases").EnumerateArray())
            {
                string label = probe.GetProperty("case").GetString()!;
                JsonElement input = probe.GetProperty("input");
                bool pythonAccepted = probe.GetProperty("accepted").GetBoolean();
                bool validErv = family != "EnergyRecoveryVentilator" || (input.GetProperty("heating_efficiency").GetDouble() is >= 0 and <= 1
                    && input.GetProperty("cooling_efficiency").GetDouble() is >= 0 and <= 1);
                Hvac.HvacSystem? item = null;
                try { item = Construct(family, input); }
                catch (ArgumentException) when (!pythonAccepted || !validErv) { }
                bool accepted = item is not null;
                Assert.Equal(pythonAccepted && validErv, accepted);
                if (!accepted)
                {
                    Add("__init__", new { label, python_accepted = pythonAccepted, accepted });
                    continue;
                }
                var state = Project(item!);
                var expectedState = probe.GetProperty("state").EnumerateObject().ToArray();
                Assert.Equal(expectedState.Length, state.Count);
                foreach (JsonProperty field in expectedState)
                {
                    if (field.Value.ValueKind == JsonValueKind.Number)
                        Assert.Equal(field.Value.GetDouble(), Assert.IsType<double>(state[field.Name]));
                    else Assert.Equal(field.Value.GetString(), Assert.IsType<string>(state[field.Name]));
                }
                Add("__init__", new { label, python_accepted = pythonAccepted, accepted, state });
                Add(family, new { label, state, native_type = item!.GetType().Name });
                foreach (var (field, value) in state)
                    if (group.GetProperty("symbols").TryGetProperty(family + "." + field, out _)) Add(field, new { label, value });
                if (probe.TryGetProperty("text", out JsonElement text))
                {
                    string value = item.ToString()!;
                    Assert.Equal(text.GetString(), value);
                    Add("__str__", new { label, value });
                }
                if (!probe.TryGetProperty("objects", out JsonElement expected)) continue;
                if (item is Hvac.EnergyRecoveryVentilator vent)
                {
                    Assert.Empty(expected.EnumerateArray());
                    var plant = new EnergyModel("ERV verification", new[] { zone },
                        ventilationAssignments: new[] { new Hvac.ZoneVentilationAssignment(zone.Id, vent) });
                    var assigned = plant.ToIdfDocument().Where(obj => obj.Name?.StartsWith("ERV_named_" + vent.Name + "_for_", StringComparison.Ordinal) == true).ToArray();
                    IdfObject exchanger = Assert.Single(assigned, obj => obj.ObjectType == "HeatExchanger:AirToAir:SensibleAndLatent");
                    Assert.Equal(vent.SensibleEffectiveness, Number(exchanger[3]));
                    Assert.Equal(vent.LatentEffectiveness, Number(exchanger[4]));
                    string[] types = assigned.Select(obj => obj.ObjectType).Order(StringComparer.Ordinal).ToArray();
                    Assert.Equal(6, types.Length);
                    Add("to_idf_object", new { label, python_count = 0, assigned_types = types });
                    continue;
                }
                var context = new IdfGenerationContext();
                var objects = item switch
                {
                    Hvac.DomesticHotWater dhw => dhw.ToIdfObjects(context),
                    Hvac.PhotovoltaicPanel pv => pv.ToIdfObjects(context),
                    Hvac.WindTurbine wind => wind.ToIdfObjects(context),
                    _ => throw new InvalidDataException(family),
                };
                Assert.Equal(expected.GetArrayLength(), objects.Count);
                var emitted = new List<object>();
                foreach (var (obj, expectedObj) in objects.Zip(expected.EnumerateArray()))
                {
                    Assert.Equal(expectedObj.GetProperty("type").GetString(), obj.ObjectType);
                    var fields = expectedObj.GetProperty("fields");
                    Assert.Equal(fields.GetArrayLength(), obj.Count);
                    var values = new List<object>();
                    for (int i = 0; i < obj.Count; i++)
                    {
                        if (fields[i].ValueKind == JsonValueKind.Number)
                        {
                            double predicted = fields[i].GetDouble();
                            double actual = Number(obj[i]);
                            Assert.True(Math.Abs(predicted - actual) <= Math.Max(absolute, relative * Math.Max(Math.Abs(actual), Math.Abs(predicted))),
                                $"{family}/{label}/{obj.ObjectType}[{i}]: Python {predicted:R}, C# {actual:R}");
                            values.Add(Math.Round(actual, 9, MidpointRounding.ToEven));
                        }
                        else
                        {
                            Assert.Equal(fields[i].GetString(), obj[i]);
                            values.Add(obj[i]);
                        }
                    }
                    emitted.Add(new { type = obj.ObjectType, fields = values });
                }
                Add("to_idf_object", new { label, objects = emitted });
            }
            JsonProperty[] symbols = group.GetProperty("symbols").EnumerateObject().ToArray();
            Assert.Equal(symbols.Length, observations.Count);
            foreach (JsonProperty item in symbols)
            {
                string symbol = item.Name;
                string field = symbol.Contains('.') ? symbol[(symbol.IndexOf('.') + 1)..] : symbol;
                string hash = item.Value.GetString()!;
                string token = string.Join("-", symbol.Split(['.', '_'], StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
                TrustedEvidenceRecorder.Record($"idragon-hvac-generation-{token}-{hash[7..15]}",
                    typeof(MainHvacGenerationTests).FullName + "." + nameof(ObservesCurrentDhwVentilatorAndGeneratorAuthoring),
                    "not_applicable", new { upstream_symbol = symbol, upstream_symbol_sha256 = hash, fixture_sha256 = binding,
                        observations = observations[field] });
            }
        }
    }

    private static double Number(string value) => double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static Hvac.HvacSystem Construct(string family, JsonElement input)
    {
        string name = input.GetProperty("name").GetString()!;
        var id = new EntityId("Resource");
        double N(string field) => input.GetProperty(field).GetDouble();
        return family switch
        {
            "DomesticHotWater" => new Hvac.DomesticHotWater(id, name, Enum.Parse<Hvac.Fuel>(input.GetProperty("fuel").GetString()!), N("efficiency")),
            "EnergyRecoveryVentilator" => new Hvac.EnergyRecoveryVentilator(id, name, N("heating_efficiency"), N("cooling_efficiency")),
            "PhotoVoltaicPanel" when input.TryGetProperty("effective_area_ratio", out var ratio) =>
                new Hvac.PhotovoltaicPanel(id, name, N("area"), N("tilt"), N("azimuth"), N("efficiency"), ratio.GetDouble()),
            "PhotoVoltaicPanel" => new Hvac.PhotovoltaicPanel(id, name, N("area"), N("tilt"), N("azimuth"), N("efficiency")),
            "WindTurbine" => new Hvac.WindTurbine(id, name, N("capacity"), input.GetProperty("type").GetString()!),
            _ => throw new InvalidDataException(family),
        };
    }

    private static Dictionary<string, object> Project(Hvac.HvacSystem item) => item switch
    {
        Hvac.DomesticHotWater dhw => new() { ["name"] = dhw.Name, ["fuel"] = dhw.Fuel.ToString(), ["efficiency"] = dhw.Efficiency },
        Hvac.EnergyRecoveryVentilator vent => new() { ["name"] = vent.Name, ["heating_efficiency"] = vent.SensibleEffectiveness,
            ["cooling_efficiency"] = vent.LatentEffectiveness },
        Hvac.PhotovoltaicPanel pv => new() { ["name"] = pv.Name, ["area"] = pv.AreaSquareMetres, ["tilt"] = pv.TiltDegrees,
            ["azimuth"] = pv.AzimuthDegrees, ["efficiency"] = pv.Efficiency, ["effective_area_ratio"] = pv.ActiveCellAreaFraction },
        Hvac.WindTurbine wind => new() { ["name"] = wind.Name, ["capacity"] = wind.Capacity, ["type"] = wind.Type },
        _ => throw new InvalidDataException(item.GetType().Name),
    };
}
