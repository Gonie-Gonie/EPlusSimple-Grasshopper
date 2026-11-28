using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dragons.BuildingEnergy.Contracts;
using Dragons.InvisibleDragon.Idf;
using Dragons.InvisibleDragon.Model;
using Dragons.UpstreamTracker;
using Hvac = Dragons.InvisibleDragon.Hvac;

namespace Dragons.SimpleDragon.Tests;

public sealed class MainHvacPlantNameTests
{
    [Fact]
    public void ResolvesSourceAndTowerNamesFromTheirEmittedPlantTopology()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "upstream", "main.lock.json"))) root = root.Parent;
        string path = Path.Combine(root!.FullName, "fixtures", "reference", "python-0.8.2", "hvac-plant-names.json");
        byte[] bytes = File.ReadAllBytes(path);
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        using JsonDocument corpus = JsonDocument.Parse(bytes);
        var rows = new Dictionary<string, List<object>>(StringComparer.Ordinal);
        void Add(string symbol, object row)
        {
            if (!rows.TryGetValue(symbol, out var values)) rows.Add(symbol, values = new());
            values.Add(row);
        }
        var context = new IdfGenerationContext(options: new EnergyModelIdfOptions { UseLegacySimpleDragonHvacTopology = true });
        Assert.True(typeof(Hvac.SourceSystem).GetProperty(nameof(Hvac.SourceSystem.IdfObjectType))!.GetMethod!.IsAbstract);
        Assert.True(typeof(Hvac.CoolingTower).GetProperty(nameof(Hvac.CoolingTower.IdfObjectType))!.GetMethod!.IsAbstract);
        foreach (JsonElement caseRow in corpus.RootElement.GetProperty("sources").EnumerateArray())
        {
            string family = caseRow.GetProperty("class").GetString()!;
            string name = caseRow.GetProperty("name").GetString()!;
            string? compressor = caseRow.GetProperty("compressor").GetString();
            Hvac.SourceSystem source = Source(family, name, Capacity(caseRow), compressor);
            IReadOnlyList<IdfObject> idf = source.ToIdfObjects(context);
            IdfObject component = Assert.Single(idf, obj => obj.Name == source.IdfObjectName);
            string kind = component.ObjectType;
            string publicType = source.IdfObjectType;
            if (compressor == "screw")
            {
                Assert.Equal("Chiller:Electric:ReformulatedEIR", publicType);
                Assert.Contains(source.ToIdfObjects(new IdfGenerationContext()), obj => obj.ObjectType == publicType && obj.Name == source.IdfObjectName);
            }
            else Assert.Equal(kind, publicType);
            if (source is Hvac.DistrictCooling districtCooling)
            {
                Assert.Equal(districtCooling.InletNodeName, component[1]);
                Assert.Equal(districtCooling.OutletNodeName, component[2]);
                Assert.Equal(Hvac.DistrictCooling.DefaultSetpointTemperatureCelsius, districtCooling.SetpointTemperatureCelsius);
            }
            if (source is Hvac.DistrictHeating districtHeating)
            {
                Assert.Equal(districtHeating.InletNodeName, component[1]);
                Assert.Equal(districtHeating.OutletNodeName, component[2]);
                Assert.Equal(Hvac.DistrictHeating.DefaultSetpointTemperatureCelsius, districtHeating.SetpointTemperatureCelsius);
                IdfObject sizing = Assert.Single(idf, item => item.ObjectType == "Sizing:Plant");
                Assert.Equal(Hvac.DistrictHeating.DefaultSetpointTemperatureCelsius - Hvac.DistrictHeating.DefaultReturnTemperatureCelsius,
                    double.Parse(sizing[3], System.Globalization.CultureInfo.InvariantCulture));
            }
            foreach (JsonProperty observation in caseRow.GetProperty("state").EnumerateObject())
            {
                string field = observation.Name;
                object value = field switch
                {
                    "idf_objname" => component.Name!,
                    "idf_objtypename" => kind,
                    "idf_loopname" => source.LoopName,
                    "idf_terminalunitlistname" => Assert.Single(idf, obj => obj.ObjectType == "ZoneTerminalUnitList").Name!,
                    "idf_inletnodename" => component[1],
                    "idf_outletnodename" => component[2],
                    "SETPOINT_TEMPERATURE_DEFAULT" when source is Hvac.DistrictHeating heating => heating.SetpointTemperatureCelsius,
                    "SETPOINT_TEMPERATURE_DEFAULT" when source is Hvac.DistrictCooling cooling => cooling.SetpointTemperatureCelsius,
                    "RETURN_TEMPERATURE_DEFAULT" when source is Hvac.DistrictHeating => Hvac.DistrictHeating.DefaultReturnTemperatureCelsius,
                    _ => LoopObjectName(idf, source.LoopName, field[4..]),
                };
                AssertObserved(observation.Value, value);
                if (field is "idf_inletnodename" or "idf_outletnodename" or "SETPOINT_TEMPERATURE_DEFAULT" or "RETURN_TEMPERATURE_DEFAULT")
                    Add(family + "." + field, new { family, name, compressor, value });
                else Add("SourceSystem." + field, new { family, name, compressor, value });
                if (field == "idf_objtypename") Add(family + "." + field, new { family, name, compressor, value, public_type = publicType });
            }
        }
        foreach (JsonElement caseRow in corpus.RootElement.GetProperty("towers").EnumerateArray())
        {
            string family = caseRow.GetProperty("class").GetString()!;
            string name = caseRow.GetProperty("name").GetString()!;
            double? capacity = Capacity(caseRow);
            Hvac.CoolingTower tower = Tower(family, "Condenser " + name, capacity);
            var chiller = new Hvac.Chiller(new EntityId("Chiller"), name, 4.5, Hvac.CompressorType.Turbo, tower, capacity);
            var idf = tower.ToIdfObjects(context, chiller);
            string loop = Hvac.CoolingTower.LoopNameFor(chiller);
            foreach (JsonProperty observation in caseRow.GetProperty("state").EnumerateObject())
            {
                string field = observation.Name;
                string value = field switch
                {
                    "idf_objtypename" => Assert.Single(idf, obj => obj.Name == Hvac.CoolingTower.ObjectNameFor(chiller)).ObjectType,
                    "idf_get_objname" => Assert.Single(idf, obj => obj.ObjectType == tower.IdfObjectType).Name!,
                    "idf_get_loopname" => Assert.Single(idf, obj => obj.ObjectType == "CondenserLoop").Name!,
                    _ => LoopObjectName(idf, loop, field[8..]),
                };
                AssertObserved(observation.Value, value);
                Add("CoolingTower." + field, new { family, name, value });
                if (field == "idf_objtypename") Add(family + "." + field, new { family, name, value });
            }
        }
        var symbols = corpus.RootElement.GetProperty("symbols").EnumerateObject().ToArray();
        Assert.Equal(symbols.Length, rows.Count);
        foreach (JsonProperty item in symbols)
        {
            string symbol = item.Name;
            string hash = item.Value.GetString()!;
            string token = symbol.Replace('.', '-').Replace('_', '-').ToLowerInvariant();
            TrustedEvidenceRecorder.Record($"idragon-hvac-plant-{token}-{hash[7..15]}",
                typeof(MainHvacPlantNameTests).FullName + "." + nameof(ResolvesSourceAndTowerNamesFromTheirEmittedPlantTopology),
                "not_applicable", new { upstream_symbol = symbol, upstream_symbol_sha256 = hash, fixture_sha256 = fixtureHash,
                    observations = rows[symbol] });
        }
    }

    private static void AssertObserved(JsonElement expected, object actual)
    {
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected.GetRawText()), JsonSerializer.SerializeToNode(actual)),
            $"Python {expected}, native {actual}");
    }

    private static double? Capacity(JsonElement row) => row.GetProperty("capacity").ValueKind == JsonValueKind.Null
        ? null : row.GetProperty("capacity").GetDouble();

    private static string LoopObjectName(IReadOnlyList<IdfObject> idf, string loop, string key)
    {
        string side = key.StartsWith("supply", StringComparison.Ordinal) ? "Supply" : "Demand";
        string type = key switch
        {
            "supplybranchlistname" or "demandbranchlistname" => "BranchList",
            "supplymixername" or "demandmixername" => "Connector:Mixer",
            "supplysplittername" or "demandsplittername" => "Connector:Splitter",
            _ => throw new InvalidDataException(key),
        };
        return Assert.Single(idf, obj => obj.ObjectType == type && obj.Name!.StartsWith(loop + " " + side, StringComparison.Ordinal)).Name!;
    }

    private static Hvac.CoolingTower Tower(string family, string name, double? capacity)
    {
        var id = new EntityId("Tower");
        return family switch
        {
            "ClosedTwoSpeedCoolingTower" => new Hvac.ClosedTwoSpeedCoolingTower(id, name, capacity),
            "ClosedSingleSpeedCoolingTower" => new Hvac.ClosedSingleSpeedCoolingTower(id, name, capacity),
            "OpenTwoSpeedCoolingTower" => new Hvac.OpenTwoSpeedCoolingTower(id, name, capacity),
            "OpenSingleSpeedCoolingTower" => new Hvac.OpenSingleSpeedCoolingTower(id, name, capacity),
            _ => throw new InvalidDataException(family),
        };
    }

    private static Hvac.SourceSystem Source(string family, string name, double? capacity, string? compressor)
    {
        var id = new EntityId(family);
        Hvac.CoolingTower tower = Tower("OpenSingleSpeedCoolingTower", "Source tower", capacity);
        var boiler = new Hvac.Boiler(new EntityId("Boiler"), name, Hvac.Fuel.NaturalGas, 0.9, capacity);
        return family switch
        {
            "HeatPump" => new Hvac.HeatPump(id, name, Hvac.Fuel.Electricity, 3.2, 2.8, capacity, capacity),
            "Boiler" => boiler,
            "SteamBoiler" => new Hvac.SteamBoiler(id, name, Hvac.Fuel.NaturalGas, 0.85, capacity),
            "DistrictHeating" => new Hvac.DistrictHeating(id, name, capacity),
            "DistrictCooling" => new Hvac.DistrictCooling(id, name, capacity),
            "Chiller" => new Hvac.Chiller(id, name, 4.5, Enum.Parse<Hvac.CompressorType>(compressor!, true), tower, capacity),
            "AbsorptionChiller" => new Hvac.AbsorptionChiller(id, name, 0.85,
                new Hvac.Boiler(new EntityId("Generator"), "Generator " + name, Hvac.Fuel.NaturalGas, 0.9, capacity), tower, capacity),
            _ => throw new InvalidDataException(family),
        };
    }
}
