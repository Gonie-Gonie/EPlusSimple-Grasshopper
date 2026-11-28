using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Dragons.BuildingEnergy.Contracts;
using Dragons.SimpleDragon.Internal;
using Dragons.UpstreamTracker;
using H = Dragons.InvisibleDragon.Hvac;

namespace Dragons.SimpleDragon.Tests;

public sealed class CurrentTerminalModelTests
{
    [Fact]
    public void ComparesDeclaredEquipmentAndWholeBuildingAssignments()
    {
        using Stream stream = typeof(CurrentTerminalModelTests).Assembly.GetManifestResourceStream("CurrentTerminalModels.gz")!;
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = 0;
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using JsonDocument document = JsonDocument.Parse(gzip);
        JsonElement root = document.RootElement;
        Assert.True(root.GetProperty("base_mutable").GetBoolean());
        Assert.True(typeof(SupplySystem).IsSealed);
        var results = root.GetProperty("symbols").EnumerateObject().ToDictionary(s => s.Name, _ => new List<object>(), StringComparer.Ordinal);
        var find = typeof(HvacSupplySystemOracleParityTests).GetMethod("FindRepositoryFile", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
            null, [typeof(string)], null)!.CreateDelegate<Func<string, string>>();
        Type converterType = typeof(GreenRetrofitConverter).GetNestedType("Converter", BindingFlags.NonPublic)!;
        MethodInfo convert = converterType.GetMethod("ConvertSupply", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
            null, [typeof(SupplySystem)], null)!;
        Assert.Same(typeof(H.SupplySystem), convert.ReturnType);
        foreach (JsonElement sample in root.GetProperty("cases").EnumerateArray())
        {
            string path = sample.GetProperty("model").GetString()!;
            byte[] bytes = File.ReadAllBytes(find(path));
            string hash = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            Assert.Equal(sample.GetProperty("model_sha256").GetString(), hash);
            GreenRetrofitModel model = GrmReader.Read(System.Text.Encoding.UTF8.GetString(bytes)).RequireModel();
            var native = GreenRetrofitConverter.Convert(model).RequireEnergyModel();
            var converter = converterType.GetConstructor([typeof(GreenRetrofitModel), typeof(GreenRetrofitConversionOptions)])!
                .Invoke([model, new GreenRetrofitConversionOptions()]);
            using JsonDocument written = JsonDocument.Parse(GrmWriter.Serialize(model));
            foreach (JsonElement row in sample.GetProperty("resources").EnumerateArray())
            {
                JsonElement python = row.GetProperty("explicit");
                string family = row.GetProperty("family").GetString()!, tag = row.GetProperty("tag").GetString()!;
                string section = row.GetProperty("section").GetString()!, id = python.GetProperty("id").GetString()!;
                string name = python.GetProperty("name").GetString()!;
                Assert.True(row.GetProperty("auto_distinct").GetBoolean());
                object state;
                object mapped;
                string auto;
                if (section == "supply_systems")
                {
                    SupplySystem supply = Assert.Single(model.SupplySystems, s => s.Id.Value == id);
                    Assert.Equal(name, supply.Name);
                    Assert.Equal(GrmVocabulary.ParseSupplySystemType(tag), supply.Type);
                    Assert.Equal(family, root.GetProperty("mapper").GetProperty(tag).GetString());
                    JsonElement record = Assert.Single(written.RootElement.GetProperty("resources").GetProperty(section).GetProperty(tag).EnumerateArray(), r => r.GetProperty("id").GetString() == id);
                    Assert.Equal(name, record.GetProperty("name").GetString());
                    SupplySystem Make(EntityId? ident) => new(name, supply.Type, supply.SourceSystemId, supply.SourceSystem,
                        supply.CoolingCop, supply.CoolingCapacity, supply.HeatingCapacity, ident);
                    SupplySystem explicitSupply = Make(supply.Id);
                    auto = Make(null).Id.Value;
                    Assert.Equal(auto, Make(null).Id.Value);
                    Assert.Same(supply.SourceSystem, explicitSupply.SourceSystem);
                    if (supply.SourceSystem is not null)
                        Assert.Same(Assert.Single(model.SourceSystems, s => s.Id.Equals(supply.SourceSystem.Id)), supply.SourceSystem);
                    state = new { name = explicitSupply.Name, id = explicitSupply.Id.Value, source = explicitSupply.SourceSystem?.Id.Value,
                        heat = explicitSupply.Heatable, cool = explicitSupply.Coolable, capacity = explicitSupply.HeatingCapacity };
                    var terminal = (H.SupplySystem)convert.Invoke(converter, BindingFlags.DoNotWrapExceptions, null, [explicitSupply], System.Globalization.CultureInfo.InvariantCulture)!;
                    mapped = Terminal(terminal);
                    results["SupplySystem"].Add(new { path, tag, state });
                    results["SupplySystem.TYPE_MAPPER"].Add(new { tag, type = supply.Type.ToString(), roundtrip = id });
                }
                else if (family == "VentilationSystem")
                {
                    VentilationSystem stored = Assert.Single(model.VentilationSystems, v => v.Id.Value == id);
                    VentilationSystem Make(EntityId? ident) => new(name, stored.DeclaredAirflowRate, stored.HeatingEfficiency, stored.CoolingEfficiency, ident);
                    VentilationSystem product = Make(stored.Id);
                    auto = Make(null).Id.Value;
                    Assert.Equal(auto, Make(null).Id.Value);
                    state = new { name = product.Name, id = product.Id.Value, flow = product.DeclaredAirflowRate,
                        heating = product.HeatingEfficiency, cooling = product.CoolingEfficiency };
                    mapped = Ventilator(product.ToDragon());
                }
                else if (family == "PhotoVoltaicSystem")
                {
                    PhotovoltaicSystem stored = Assert.Single(model.PhotovoltaicSystems, p => p.Id.Value == id);
                    PhotovoltaicSystem Make(EntityId? ident) => new(name, stored.Area, stored.Efficiency, stored.Azimuth, stored.Tilt, ident);
                    PhotovoltaicSystem product = Make(stored.Id);
                    auto = Make(null).Id.Value;
                    Assert.Equal(auto, Make(null).Id.Value);
                    state = new { name = product.Name, id = product.Id.Value, area = product.Area, efficiency = product.Efficiency, azimuth = product.Azimuth, tilt = product.Tilt };
                    mapped = Panel(product.ToDragon());
                }
                else
                {
                    Assert.Equal("WindTurbineSystem", family);
                    WindTurbineSystem stored = Assert.Single(model.WindTurbines, t => t.Id.Value == id);
                    WindTurbineSystem Make(EntityId? ident) => new(name, stored.Capacity, stored.Type, ident);
                    WindTurbineSystem product = Make(stored.Id);
                    auto = Make(null).Id.Value;
                    Assert.Equal(auto, Make(null).Id.Value);
                    state = new { name = product.Name, id = product.Id.Value, capacity = product.Capacity, axis = product.Type };
                    mapped = Turbine(product.ToDragon());
                }
                Compare(python, state, path + "/" + family);
                Compare(row.GetProperty("direct"), mapped, path + "/" + family + ".to_dragon");
                results[family].Add(new { path, state, mapped });
                results[family + ".__init__"].Add(new { path, state, native_default_id = auto });
                results[family + ".to_dragon"].Add(new { path, mapped });
            }
            Assert.Equal(sample.GetProperty("zones").GetArrayLength(), native.Zones.Count);
            foreach (JsonElement row in sample.GetProperty("zones").EnumerateArray())
            {
                string zoneName = row.GetProperty("name").GetString()!;
                var zone = Assert.Single(native.Zones, z => z.Name == zoneName);
                H.ZoneHvacAssignment? assigned = native.HvacAssignments.SingleOrDefault(a => a.ZoneId.Equals(zone.Id));
                var systems = assigned?.Supply.Systems.Select(Terminal).ToArray() ?? [];
                Compare(row.GetProperty("supplies"), systems, path + "/" + zoneName);
                H.ZoneVentilationAssignment? ventilation = native.VentilationAssignments.SingleOrDefault(a => a.ZoneId.Equals(zone.Id));
                object? observed = ventilation is null ? null : Ventilator(ventilation.Ventilator);
                Compare(row.GetProperty("ventilation"), observed, path + "/" + zoneName + "/ventilation");
                if (observed is not null)
                    results["VentilationSystem.to_dragon"].Add(new { path, zone = zoneName, ventilation = observed });
            }
            Compare(sample.GetProperty("panels"), native.PhotovoltaicPanels.Select(Panel).ToArray(), path + "/panels");
            Compare(sample.GetProperty("wind"), native.WindTurbines.Select(Turbine).ToArray(), path + "/wind");
            if (native.PhotovoltaicPanels.Count > 0)
                results["PhotoVoltaicSystem.to_dragon"].Add(new { path, assigned = native.PhotovoltaicPanels.Select(Panel).ToArray() });
            if (native.WindTurbines.Count > 0)
                results["WindTurbineSystem.to_dragon"].Add(new { path, assigned = native.WindTurbines.Select(Turbine).ToArray() });
        }
        foreach (JsonElement probe in root.GetProperty("wind_boundaries").EnumerateArray())
        {
            double capacity = probe.GetProperty("capacity").GetDouble();
            string axis = probe.GetProperty("axis").GetString()!;
            WindTurbineSystem Make() => new("boundary", capacity, axis, new EntityId("wind-boundary"));
            if (probe.TryGetProperty("error", out JsonElement error))
            {
                Assert.Equal("ValueError", error.GetString());
                Assert.Throws<ArgumentOutOfRangeException>(() => Make());
                results["WindTurbineSystem.__init__"].Add(new { capacity, axis, accepted = false });
            }
            else
            {
                object product = Turbine(Make().ToDragon());
                Compare(probe.GetProperty("value"), product, "wind boundary");
                results["WindTurbineSystem.__init__"].Add(new { capacity, axis, accepted = true });
                results["WindTurbineSystem.to_dragon"].Add(product);
            }
        }
        Assert.Equal(29, results.Count);
        foreach ((string name, List<object> observations) in results)
        {
            Assert.NotEmpty(observations);
            string hash = root.GetProperty("symbols").GetProperty(name).GetString()!;
            string slug = name.Replace("__", "", StringComparison.Ordinal).Replace('.', '-').Replace('_', '-').ToLowerInvariant();
            TrustedEvidenceRecorder.Record($"epsimple-current-terminal-{slug}-{hash.AsSpan(7, 8)}",
                typeof(CurrentTerminalModelTests).FullName + "." + nameof(ComparesDeclaredEquipmentAndWholeBuildingAssignments),
                "not_applicable", new { upstream_symbol = name, upstream_symbol_sha256 = hash, fixture_sha256 = fixtureHash, observations });
        }
    }

    private static object Terminal(H.SupplySystem supply) => new { type = supply.GetType().Name, name = supply.Name, source = supply.Source?.Name,
        capacity = supply switch { H.ElectricRadiator e => e.HeatingCapacityWatts, H.Radiator r => r.HeatingCapacityWatts, _ => null } };

    private static object Ventilator(H.EnergyRecoveryVentilator v) => new { type = nameof(H.EnergyRecoveryVentilator), name = v.Name, heating = v.SensibleEffectiveness, cooling = v.LatentEffectiveness };

    private static object Panel(H.PhotovoltaicPanel p) => new { type = "PhotoVoltaicPanel", name = p.Name, area = p.AreaSquareMetres,
        efficiency = p.Efficiency, tilt = p.TiltDegrees, azimuth = p.AzimuthDegrees };

    private static object Turbine(H.WindTurbine t) => new { type = nameof(H.WindTurbine), name = t.Name, capacity = t.Capacity, axis = t.Type };

    private static void Compare(JsonElement expected, object? actual, string name)
    {
        JsonElement value = JsonSerializer.SerializeToElement(actual);
        Assert.True(Same(expected, value), name + " expected " + expected.GetRawText() + " actual " + value.GetRawText());
    }

    private static bool Same(JsonElement expected, JsonElement actual)
    {
        if (expected.ValueKind != actual.ValueKind)
            return false;
        return expected.ValueKind switch
        {
            JsonValueKind.Object => expected.EnumerateObject().Count() == actual.EnumerateObject().Count()
                && expected.EnumerateObject().All(p => actual.TryGetProperty(p.Name, out JsonElement value) && Same(p.Value, value)),
            JsonValueKind.Array => expected.GetArrayLength() == actual.GetArrayLength()
                && expected.EnumerateArray().Select((v, i) => Same(v, actual[i])).All(same => same),
            JsonValueKind.Number => Math.Abs(expected.GetDouble() - actual.GetDouble()) <= 1e-11d,
            JsonValueKind.String => expected.GetString() == actual.GetString(),
            _ => true,
        };
    }
}
