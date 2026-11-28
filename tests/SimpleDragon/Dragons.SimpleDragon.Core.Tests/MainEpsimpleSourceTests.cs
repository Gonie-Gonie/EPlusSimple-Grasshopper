using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dragons.BuildingEnergy.Contracts;
using Dragons.UpstreamTracker;
using Dragon = Dragons.InvisibleDragon.Hvac;

namespace Dragons.SimpleDragon.Tests;

public sealed class MainEpsimpleSourceTests
{
    [Fact]
    public void ComparesSourceVocabularyParametersAndSharedEquipmentReferences()
    {
        var assembly = typeof(MainEpsimpleSourceTests).Assembly;
        using Stream fx = assembly.GetManifestResourceStream("epsimple-sources-oracle.json")!;
        using JsonDocument fixture = JsonDocument.Parse(fx);
        fx.Position = 0;
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(fx)).ToLowerInvariant();
        using Stream grm = assembly.GetManifestResourceStream("exterior-floor-average.grm")!;
        JsonObject template = JsonNode.Parse(grm)!.AsObject();
        JsonElement root = fixture.RootElement;
        var facts = new Dictionary<string, List<object>>(StringComparer.Ordinal);
        void Add(string family, object item)
        {
            if (!facts.TryGetValue(family, out var list))
            {
                list = new List<object>();
                facts.Add(family, list);
            }
            list.Add(item);
        }
        var tokens = new Dictionary<string, string>(StringComparer.Ordinal);
        var enumTokens = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        void Token(string name, string? value)
        {
            if (value == null)
            {
                return;
            }
            if (!enumTokens.TryGetValue(name, out var set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                enumTokens.Add(name, set);
            }
            set.Add(value);
        }
        foreach (JsonElement c in root.GetProperty("cases").EnumerateArray())
        {
            string family = c.GetProperty("class").GetString()!;
            string token = c.GetProperty("token").GetString()!;
            string terminal = family switch { "HeatPump" => "dx_indoor_unit", "SteamBoiler" => "radiator", _ => "fan_coil_unit" };
            JsonObject input = template.DeepClone().AsObject();
            var resources = input["resources"]!.AsObject();
            resources["source_systems"] = new JsonObject { [token] = new JsonArray(JsonNode.Parse(c.GetProperty("record").GetRawText())) };
            resources["supply_systems"] = new JsonObject { [terminal] = resources["supply_systems"]!["dx_indoor_unit"]!.DeepClone() };
            var grmRead = GrmReader.Read(input.ToJsonString());
            Assert.True(grmRead.Success, string.Join(",", grmRead.Diagnostics.Select(d => d.Message)));
            var high = grmRead.RequireModel();
            var source = Assert.Single(high.SourceSystems);
            Assert.Equal(c.GetProperty("id").GetString(), source.Id.Value);
            Assert.Equal(c.GetProperty("name").GetString(), source.Name);
            Assert.Equal(family, source.Type.ToString());
            tokens[token] = source.Type.ToString();
            var serialized = JsonNode.Parse(GrmWriter.Serialize(high))!["resources"]!["source_systems"]![token]![0]!;
            Token("Fuel", serialized["fuel_type"]?.GetValue<string>());
            Token("CompressorType", serialized["compressor_type"]?.GetValue<string>());
            Token("CoolingTowerType", serialized["coolingtower_type"]?.GetValue<string>());
            Token("CoolingTowerControl", serialized["coolingtower_control"]?.GetValue<string>());
            if (family is "SteamBoiler" or "DistrictCooling")
            {
                Assert.Equal(c.GetProperty("display").GetString(), source.ToString());
            }
            Assert.True(c.GetProperty("hash_follows_id").GetBoolean());
            Assert.True(c.GetProperty("same_properties_other_id_equal").GetBoolean());
            Assert.True(c.GetProperty("address_repr").GetBoolean());
            var converted = GreenRetrofitConverter.Convert(high);
            Assert.True(converted.Success, string.Join(",", converted.Diagnostics.Select(d => d.Message)));
            var linked = converted.RequireEnergyModel().HvacAssignments
                .Select(a => Assert.Single(a.Supply.Systems).Source).ToArray();
            Assert.Equal(2, linked.Length);
            Assert.Same(linked[0], linked[1]);
            if (c.TryGetProperty("distinct_source_links", out var distinct))
            {
                var shared = c.GetProperty("shared_source_links");
                Assert.True(shared.GetProperty("shared").GetBoolean());
                Assert.Equal(shared.GetProperty("names").Deserialize<string[]>(), linked.Select(s => s!.Name));
                string otherId = distinct.GetProperty("names")[1].GetString()!;
                var duplicate = resources["source_systems"]![token]![0]!.DeepClone();
                duplicate["id"] = otherId;
                resources["source_systems"]![token]!.AsArray().Add(duplicate);
                resources["supply_systems"]![terminal]![1]!["source_system_id"] = otherId;
                var splitModel = GrmReader.Read(input.ToJsonString()).RequireModel();
                var split = GreenRetrofitConverter.Convert(splitModel).RequireEnergyModel().HvacAssignments
                    .Select(a => Assert.Single(a.Supply.Systems).Source).ToArray();
                Assert.False(distinct.GetProperty("shared").GetBoolean());
                Assert.NotSame(split[0], split[1]);
                Assert.Equal(distinct.GetProperty("names").Deserialize<string[]>(), split.Select(s => s!.Name));
            }
            var direct = source.ToDragon();
            Assert.NotSame(direct, source.ToDragon());
            Assert.True(c.GetProperty("fresh").GetBoolean());
            SourceSystem Automatic() => new(source.Name, source.Type, source.FuelType, source.HeatingCop,
                source.CoolingCop, source.HeatingCapacity, source.CoolingCapacity, source.Efficiency, source.HotWaterSupply,
                source.CompressorType, source.CoolingTowerType, source.CoolingTowerCapacity, source.CoolingTowerControl, source.BoilerEfficiency);
            var automatic = Automatic();
            Assert.True(c.GetProperty("automatic_ids_differ").GetBoolean());
            Assert.True(c.GetProperty("automatic_dragon_name_is_id").GetBoolean());
            Assert.Equal(automatic.Id, Automatic().Id);
            Assert.Equal(automatic.Id.Value, automatic.ToDragon().Name);
            JsonObject observed = Describe(direct);
            CompareParameters(c.GetProperty("dragon"), JsonSerializer.SerializeToElement(observed));
            Assert.True(JsonNode.DeepEquals(observed, Describe(linked[0]!)));
            Add(family, new { token, observed, shared = ReferenceEquals(linked[0], linked[1]), display =
                family is "SteamBoiler" or "DistrictCooling" ? source.ToString() : null });
        }
        foreach (var entry in root.GetProperty("source_map").EnumerateObject())
        {
            Assert.Equal(entry.Value.GetString(), tokens[entry.Name]);
        }
        Assert.Equal(7, tokens.Count);
        Add("SourceSystem", tokens);
        JsonElement none = root.GetProperty("none");
        Assert.True(none.GetProperty("singleton").GetBoolean());
        Assert.Equal("$SPECIAL$:SRCE--NONE", none.GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, none.GetProperty("converted").ValueKind);
        var selfContained = new SupplySystem("Local heater", SupplySystemType.ElectricRadiator, id: new EntityId("LOCAL"));
        Assert.Null(selfContained.SourceSystem);
        Assert.Null(selfContained.SourceSystemId);
        Add("NoneSource", new { system = selfContained.Name, selfContained.SourceSystemId });
        var districtTokens = new Dictionary<string, FuelType>(StringComparer.Ordinal)
        {
            ["district_heating"] = FuelType.DistrictHeating, ["district_cooling"] = FuelType.DistrictCooling,
        };
        foreach (var enumFamily in root.GetProperty("enums").EnumerateObject())
        {
            var items = enumFamily.Value.EnumerateArray().ToArray();
            foreach (var e in items)
            {
                string token = e.GetProperty("value").GetString()!;
                Assert.Equal(token, e.GetProperty("str").GetString());
                Assert.True(e.GetProperty("by_name").GetBoolean() && e.GetProperty("by_value").GetBoolean());
                if (enumFamily.Name == "Fuel" && districtTokens.TryGetValue(token, out var districtFuel))
                {
                    Assert.Contains(token, tokens.Keys);
                    Assert.Equal("NotImplementedError", e.GetProperty("error").GetString());
                    Assert.Throws<ArgumentOutOfRangeException>(() => districtFuel.ToDragon());
                    Add(enumFamily.Name, new { token, rejection = "ArgumentOutOfRangeException" });
                }
                else
                {
                    Assert.Contains(token, enumTokens[enumFamily.Name]);
                    string? converted = null;
                    if (enumFamily.Name == "Fuel")
                    {
                        var fuel = token switch { "natural_gas" => FuelType.NaturalGas, "lpg" => FuelType.LiquefiedPetroleumGas,
                            _ => Enum.Parse<FuelType>(token, ignoreCase: true) };
                        converted = fuel.ToDragon().ToString();
                        Assert.Equal(e.GetProperty("dragon").GetString(), converted);
                    }
                    if (enumFamily.Name == "CompressorType")
                    {
                        var compressor = Enum.Parse<CompressorType>(token, ignoreCase: true);
                        converted = compressor.ToDragon().ToString().ToLowerInvariant();
                        Assert.Equal(e.GetProperty("dragon").GetString(), converted);
                    }
                    Add(enumFamily.Name, new { token, converted });
                }
            }
        }
        const string path = "src/epsimple/core/hvac.py";
        foreach (JsonProperty s in root.GetProperty("symbols").GetProperty(path).EnumerateObject())
        {
            string[] components = s.Name.Split('.');
            string? method = components.Length == 2 ? components[1] : null;
            if (method is "__eq__" or "__hash__" or "__repr__" ||
                (method == "__str__" && components[0] is "Boiler" or "Chiller" or "DistrictHeating"))
            {
                continue; // Explicit Python protocol scope decisions, covered by the identity assertions above.
            }
            string hash = s.Value.GetString()!;
            TrustedEvidenceRecorder.Record("epsimple-source-" + s.Name.Replace('.', '-').Replace("_", "").ToLowerInvariant() + "-" + hash[7..15],
                typeof(MainEpsimpleSourceTests).FullName + "." + nameof(ComparesSourceVocabularyParametersAndSharedEquipmentReferences), "not_applicable",
                new { path, symbol = s.Name, symbol_hash = hash, fixture_sha256 = fixtureHash, actual = facts[components[0]] });
        }
    }

    private static JsonObject Describe(Dragon.SourceSystem source)
    {
        var result = new JsonObject { ["name"] = source.Name, ["type"] = source.GetType().Name };
        switch (source)
        {
            case Dragon.HeatPump hp:
                result["fuel"] = hp.Fuel.ToString(); result["heating_cop"] = hp.HeatingCoefficientOfPerformance;
                result["cooling_cop"] = hp.CoolingCoefficientOfPerformance; result["heating_capacity"] = hp.HeatingCapacityWatts;
                result["cooling_capacity"] = hp.CoolingCapacityWatts;
                break;
            case Dragon.SteamBoiler steam:
                result["fuel"] = steam.Fuel.ToString(); result["efficiency"] = steam.Efficiency; result["capacity"] = steam.NominalCapacityWatts;
                result["maximum_operating_pressure"] = steam.MaximumOperatingPressure; result["degree_of_subcooling"] = steam.DegreeOfSubcooling;
                result["pump_efficiency"] = steam.PumpMotorEfficiency; result["setpoint_temperature"] = steam.SetpointTemperatureCelsius;
                break;
            case Dragon.Boiler boiler:
                result["fuel"] = boiler.Fuel.ToString(); result["efficiency"] = boiler.NominalThermalEfficiency; result["capacity"] = boiler.NominalCapacityWatts;
                result["pump_efficiency"] = boiler.PumpMotorEfficiency; result["setpoint_temperature"] = boiler.SetpointTemperatureCelsius;
                break;
            case Dragon.DistrictHeating hot:
                result["capacity"] = hot.NominalCapacityWatts; result["pump_efficiency"] = hot.PumpMotorEfficiency;
                break;
            case Dragon.DistrictCooling cold:
                result["capacity"] = cold.NominalCapacityWatts; result["pump_efficiency"] = cold.PumpMotorEfficiency;
                break;
            case Dragon.AbsorptionChiller ac:
                result["cop"] = ac.ThermalCoefficientOfPerformance; result["capacity"] = ac.NominalCapacityWatts;
                result["pump_efficiency"] = ac.PumpMotorEfficiency; result["setpoint_temperature"] = ac.SetpointTemperatureCelsius;
                result["heatsource"] = Describe(ac.HeatSource); result["coolingtower"] = DescribeTower(ac.CoolingTower);
                break;
            case Dragon.Chiller chiller:
                result["cop"] = chiller.ReferenceCoefficientOfPerformance; result["capacity"] = chiller.NominalCapacityWatts;
                result["pump_efficiency"] = chiller.PumpMotorEfficiency; result["setpoint_temperature"] = chiller.SetpointTemperatureCelsius;
                result["coolingtower"] = DescribeTower(chiller.CoolingTower);
                result["compressor"] = chiller.Compressor.ToString().ToLowerInvariant();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(source));
        }
        return result;
    }

    private static void CompareParameters(JsonElement expected, JsonElement actual)
    {
        Assert.Equal(expected.ValueKind, actual.ValueKind);
        switch (expected.ValueKind)
        {
            case JsonValueKind.Number:
                Assert.Equal(expected.GetDouble(), actual.GetDouble());
                break;
            case JsonValueKind.Object:
                Assert.Equal(expected.EnumerateObject().Count(), actual.EnumerateObject().Count());
                foreach (var field in expected.EnumerateObject())
                {
                    CompareParameters(field.Value, actual.GetProperty(field.Name));
                }
                break;
            case JsonValueKind.String:
                Assert.Equal(expected.GetString(), actual.GetString());
                break;
            case JsonValueKind.Null:
                break;
            default:
                throw new InvalidDataException("Unsupported HVAC parameter.");
        }
    }

    private static JsonObject DescribeTower(Dragon.CoolingTower tower) => new()
    {
        ["name"] = tower.Name, ["type"] = tower.GetType().Name, ["capacity"] = tower.NominalCapacityWatts, ["pump_efficiency"] = tower.PumpMotorEfficiency,
    };
}
