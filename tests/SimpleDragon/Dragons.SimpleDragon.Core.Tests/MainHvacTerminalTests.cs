using System.Security.Cryptography;
using System.Text.Json;
using Dragons.BuildingEnergy.Contracts;
using Dragons.InvisibleDragon.Idf;
using Dragons.InvisibleDragon.Model;
using Dragons.UpstreamTracker;
using Hvac = Dragons.InvisibleDragon.Hvac;
using Vertex = Dragons.InvisibleDragon.Shape.Vertex;

namespace Dragons.SimpleDragon.Tests;

public sealed class MainHvacTerminalTests
{
    [Fact]
    public void PairsTerminalStateConnectivityAndGroupMembership()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "upstream", "main.lock.json"))) root = root.Parent;
        string path = Path.Combine(root!.FullName, "fixtures", "reference", "python-0.8.2", "hvac-terminals.json");
        byte[] bytes = File.ReadAllBytes(path);
        string binding = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        using JsonDocument corpus = JsonDocument.Parse(bytes);
        var f = corpus.RootElement;
        byte[] grm = File.ReadAllBytes(Path.Combine(root.FullName, f.GetProperty("grm").GetString()!));
        Assert.Equal(f.GetProperty("grm_sha256").GetString(), Convert.ToHexString(SHA256.HashData(grm)).ToLowerInvariant());
        var zone = GreenRetrofitConverter.Convert(GrmReader.Read(System.Text.Encoding.UTF8.GetString(grm)).RequireModel()).RequireEnergyModel().Zones[0];
        Assert.Equal(f.GetProperty("zone").GetString(), zone.Name);
        var options = new EnergyModelIdfOptions { UseLegacySimpleDragonHvacTopology = true, UseLegacySimpleDragonDefaultObjectFields = true };
        var rows = new Dictionary<string, List<object>>(StringComparer.Ordinal);
        var sources = Sources();
        var catalog = new Dictionary<string, Hvac.SupplySystem>(StringComparer.Ordinal);
        void Observe(string symbol, object row)
        {
            if (!rows.TryGetValue(symbol, out var list)) rows.Add(symbol, list = new());
            list.Add(row);
        }
        Assert.True(typeof(Hvac.SupplySystem).IsAbstract);
        foreach (var probe in f.GetProperty("products").EnumerateArray())
        {
            string family = probe.GetProperty("class").GetString()!;
            string? source = probe.GetProperty("source").GetString();
            bool custom = probe.GetProperty("explicit").GetBoolean();
            string name = probe.GetProperty("state").GetProperty("name").GetString()!;
            Hvac.SupplySystem item = Terminal(family, name, source is null ? null : sources[source], custom);
            catalog.Add(name, item);
            Assert.Same(source is null ? null : sources[source], item.Source);
            var state = State(item);
            Check(probe.GetProperty("state"), state);
            Observe(family, new { name, state, native_type = item.GetType().Name });
            Observe(family + ".__init__", new { name, state });
            Observe("SupplySystem", new { name, native_type = item.GetType().Name, heatable = item.CanHeat, coolable = item.CanCool });
            foreach (var (field, value) in new[] { ("heatable", item.CanHeat), ("coolable", item.CanCool) })
            {
                Check(probe.GetProperty(field), value);
                Observe(family + "." + field, new { name, value });
            }
            if (family.StartsWith("Electric", StringComparison.Ordinal))
                Observe(family + ".source", new { name, value = item.Source?.Name });
            var group = new Hvac.SupplyGroup(new[] { item });
            var project = new EnergyModel("Terminal reader", new[] { zone },
                new[] { new Hvac.ZoneHvacAssignment(zone.Id, group) });
            IdfDocument doc = project.ToIdfDocument(options: options);
            var main = Assert.Single(doc, obj => obj.Name == item.ObjectNameFor(zone));
            Check(probe.GetProperty("idf_objtypename"), main.ObjectType);
            foreach (string symbol in new[] { family, "SupplySystem" })
                Observe(symbol + ".idf_objtypename", new { name, value = main.ObjectType });
            foreach (var prop in probe.GetProperty("names").EnumerateObject())
            {
                string value = prop.Name switch
                {
                    "idf_get_objname" => main.Name!,
                    "idf_get_demandbranchname" => Assert.Single(doc, obj => obj.ObjectType == "Branch" && obj.Name == item.DemandBranchNameFor(zone)).Name!,
                    "idf_get_airinletnodename" => Assert.Single(main.Fields, field => field.Value.EndsWith(" Air InletNode", StringComparison.Ordinal)).Value,
                    "idf_get_airoutletnodename" => Assert.Single(main.Fields, field => field.Value.EndsWith(" Air OutletNode", StringComparison.Ordinal)).Value,
                    _ => throw new InvalidDataException(prop.Name),
                };
                Check(prop.Value, value);
                Observe("SupplySystem." + prop.Name, new { name, value });
            }
            if (probe.GetProperty("floor").ValueKind == JsonValueKind.Object)
            {
                JsonElement expected = probe.GetProperty("floor");
                var target = Assert.Single(doc, obj => obj.ObjectType == "ZoneHVAC:LowTemperatureRadiant:SurfaceGroup");
                string[] surfaces = target.Fields.Skip(1).Where((_, index) => index % 2 == 0).Select(field => field.Value).ToArray();
                Check(expected.GetProperty("get_target_surfaces"), surfaces);
                Observe(family + ".get_target_surfaces", new { name, value = surfaces });
                foreach (var (field, prefix) in new[] { ("idf_get_upperlayername", "upper mortar layer for "), ("idf_get_lowerlayername", "lower mortar layer for ") })
                {
                    IdfObject layer = Assert.Single(doc, obj => obj.ObjectType == "Material" && obj.Name == prefix + main.Name);
                    Assert.Contains(doc, obj => obj.ObjectType == "Construction" && obj.Fields.Any(v => v.Value == layer.Name));
                    string declared = item switch
                    {
                        Hvac.RadiantFloor floor => field == "idf_get_upperlayername" ? floor.UpperLayerNameFor(zone) : floor.LowerLayerNameFor(zone),
                        Hvac.ElectricRadiantFloor floor => field == "idf_get_upperlayername" ? floor.UpperLayerNameFor(zone) : floor.LowerLayerNameFor(zone),
                        _ => throw new InvalidDataException(family),
                    };
                    Assert.Equal(declared, layer.Name);
                    Check(expected.GetProperty(field), layer.Name);
                    Observe(family + "." + field, new { name, value = layer.Name });
                }
            }
            if (item is Hvac.DXIndoorUnit indoor)
            {
                Assert.Equal(indoor.IdfObjectType, main.ObjectType);
                var memo = new Dictionary<Hvac.DXIndoorUnit, Hvac.DXIndoorUnit>();
                var clone = indoor.DeepCopy(memo);
                var value = new { name = clone.Name, new_instance = !ReferenceEquals(indoor, clone),
                    same_source = ReferenceEquals(indoor.Source, clone.Source), memo_reuses_clone = ReferenceEquals(clone, indoor.DeepCopy(memo)),
                    fan_efficiency = clone.FanTotalEfficiency, fan_pressure = clone.FanPressureRisePascals, motor_efficiency = clone.MotorEfficiency };
                Assert.NotEqual(indoor.Id, clone.Id);
                Check(probe.GetProperty("copy"), value);
                Observe(family + ".__deepcopy__", new { name, value });
            }
        }
        JsonElement boundary = f.GetProperty("floor_boundary");
        var sample = zone.FloorSurfaces[0];
        var floors = boundary.GetProperty("areas").EnumerateArray().Select((area, index) =>
        {
            double length = area.GetDouble();
            string name = FormattableString.Invariant($"Floor {index}");
            return new Dragons.InvisibleDragon.Shape.Surface(new EntityId(name), name, sample.Type, sample.Construction,
                sample.Boundary, new Dragons.InvisibleDragon.Shape.PlanarPolygon(new[] {
                    new Vertex(0,0,0), new Vertex(length,0,0), new Vertex(length,1,0), new Vertex(0,1,0) }));
        }).ToArray();
        var thresholdZone = new Dragons.InvisibleDragon.Shape.Zone(new EntityId("Threshold"), "Threshold", floors, zone.Profile);
        Assert.Equal(1000d, thresholdZone.FloorArea);
        foreach (var (family, surfaces) in new[] { ("RadiantFloor", Hvac.RadiantFloor.GetTargetSurfaces(thresholdZone)),
                     ("ElectricRadiantFloor", Hvac.ElectricRadiantFloor.GetTargetSurfaces(thresholdZone)) })
        {
            string[] value = surfaces.Select(s => s.Name).ToArray();
            Check(boundary.GetProperty("target_names").GetProperty(family), value);
            Observe(family + ".get_target_surfaces", new { name = "Threshold", value });
        }
        foreach (var g in f.GetProperty("groups").EnumerateArray())
        {
            string[] names = g.GetProperty("input").EnumerateArray().Select(x => x.GetString()!).ToArray();
            var group = new Hvac.SupplyGroup(names.Select(name => catalog[name]));
            var state = new Dictionary<string, object> { ["heating_systems"] = group.HeatingSystems.Select(s => s.Name).ToArray(),
                ["cooling_systems"] = group.CoolingSystems.Select(s => s.Name).ToArray(), ["heatable"] = group.CanHeat, ["coolable"] = group.CanCool,
                ["sources"] = group.Sources.Select(s => s.Name).ToArray(), ["availabilities"] = group.Availabilities.Select(s => s?.Name).ToArray() };
            foreach (var (key, value) in state)
            {
                Check(g.GetProperty(key), value);
                if (key != "availabilities") Observe("SupplyGroup." + key, new { names, value });
            }
            Observe("SupplyGroup", new { names, state });
            Observe("SupplyGroup.__init__", new { names, state });
        }
        var first = catalog.First().Value;
        Assert.Throws<ArgumentException>(() => new Hvac.SupplyGroup(Array.Empty<Hvac.SupplySystem>()));
        Assert.Throws<ArgumentException>(() => new Hvac.SupplyGroup(new[] { first }, Array.Empty<Dragons.InvisibleDragon.Profile.Schedule>()));
        Assert.Throws<ArgumentException>(() => new Hvac.SupplyGroup(new[] { first, first }));
        var bad = f.GetProperty("group_boundaries");
        Assert.Equal("ValueError", bad.GetProperty("empty").GetString());
        Assert.Equal("ValueError", bad.GetProperty("availability_length").GetString());
        Assert.Equal(new[] { first.Name, first.Name }, bad.GetProperty("repeated_terminal").EnumerateArray().Select(v => v.GetString()));
        Observe("SupplyGroup.__init__", new { empty_rejected = true, length_rejected = true, repeated_terminal_rejected = true });
        var boiler = new Hvac.Boiler(new EntityId("Same"), "Same source", Hvac.Fuel.NaturalGas, 0.9);
        var second = new Hvac.Boiler(new EntityId("Same"), "Same source", Hvac.Fuel.NaturalGas, 0.9);
        var duplicate = new Hvac.SupplyGroup(new[] { new Hvac.FanCoilUnit(new EntityId("A"), "A", boiler),
            new Hvac.FanCoilUnit(new EntityId("B"), "B", second) });
        var nativeSources = duplicate.Sources.Select(s => s.Name).ToArray();
        Assert.Same(boiler, Assert.Single(duplicate.Sources));
        Assert.Equal(new[] { boiler.Name, second.Name }, f.GetProperty("distinct_sources_same_name").EnumerateArray().Select(s => s.GetString()));
        Observe("SupplyGroup.sources", new { same_catalog_id = nativeSources, python_distinct_source_count = 2 });
        var badId = new EntityId("negative");
        var negative = new Dictionary<string, Func<Hvac.SupplySystem>> {
            ["DXIndoorUnit"] = () => new Hvac.DXIndoorUnit(badId, "negative", (Hvac.HeatPump)sources["HP"], fanPressureRisePascals: -1),
            ["FanCoilUnit"] = () => new Hvac.FanCoilUnit(badId, "negative", boiler, fanPressureRisePascals: -1),
            ["Radiator"] = () => new Hvac.Radiator(badId, "negative", boiler, -1),
            ["ElectricRadiator"] = () => new Hvac.ElectricRadiator(badId, "negative", -1),
            ["RadiantFloor"] = () => new Hvac.RadiantFloor(badId, "negative", boiler, -1),
            ["ElectricRadiantFloor"] = () => new Hvac.ElectricRadiantFloor(badId, "negative", -1) };
        foreach (var (family, construct) in negative)
        {
            int upstream = f.GetProperty("negative_inputs").GetProperty(family).GetInt32();
            Assert.Equal(-1, upstream);
            Assert.Throws<ArgumentOutOfRangeException>(() => construct());
            Observe(family + ".__init__", new { negative_input = upstream, native_rejected = true });
        }
        Assert.Equal(f.GetProperty("symbols").EnumerateObject().Count(), rows.Count);
        foreach (var p in f.GetProperty("symbols").EnumerateObject())
        {
            string symbol = p.Name, hash = p.Value.GetString()!;
            string token = string.Join("-", symbol.Split(['.', '_'], StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
            TrustedEvidenceRecorder.Record($"idragon-hvac-terminal-{token}-{hash[7..15]}",
                typeof(MainHvacTerminalTests).FullName + "." + nameof(PairsTerminalStateConnectivityAndGroupMembership),
                "not_applicable", new { upstream_symbol = symbol, upstream_symbol_sha256 = hash, fixture_sha256 = binding, observations = rows[symbol] });
        }
    }

    private static void Check(JsonElement expected, object? actual)
    {
        Compare(expected, JsonSerializer.SerializeToElement(actual));
    }

    private static void Compare(JsonElement expected, JsonElement actual)
    {
        Assert.Equal(expected.ValueKind, actual.ValueKind);
        switch (expected.ValueKind)
        {
            case JsonValueKind.Number: Assert.Equal(expected.GetDouble(), actual.GetDouble()); break;
            case JsonValueKind.String: Assert.Equal(expected.GetString(), actual.GetString()); break;
            case JsonValueKind.Array:
                Assert.Equal(expected.GetArrayLength(), actual.GetArrayLength());
                foreach (var (left, right) in expected.EnumerateArray().Zip(actual.EnumerateArray())) Compare(left, right);
                break;
            case JsonValueKind.Object:
                Assert.Equal(expected.EnumerateObject().Count(), actual.EnumerateObject().Count());
                foreach (JsonProperty field in expected.EnumerateObject()) Compare(field.Value, actual.GetProperty(field.Name));
                break;
        }
    }

    internal static Dictionary<string, Hvac.SourceSystem> Sources()
    {
        var tower = new Hvac.OpenSingleSpeedCoolingTower(new EntityId("tower"), "Tower", 10000);
        return new(StringComparer.Ordinal) {
            ["HP"] = new Hvac.HeatPump(new EntityId("hp"), "HP", Hvac.Fuel.Electricity, 3, 3),
            ["Boiler"] = new Hvac.Boiler(new EntityId("boiler"), "Boiler", Hvac.Fuel.NaturalGas, 0.9, 12000),
            ["Steam"] = new Hvac.SteamBoiler(new EntityId("steam"), "Steam", Hvac.Fuel.NaturalGas, 0.85, 12000),
            ["District heat"] = new Hvac.DistrictHeating(new EntityId("heat"), "District heat"),
            ["District cool"] = new Hvac.DistrictCooling(new EntityId("cool"), "District cool"),
            ["Chiller"] = new Hvac.Chiller(new EntityId("chiller"), "Chiller", 4, Hvac.CompressorType.Turbo, tower, 12000),
            ["Absorption"] = new Hvac.AbsorptionChiller(new EntityId("abs"), "Absorption", 0.8,
                new Hvac.Boiler(new EntityId("gen"), "Gen", Hvac.Fuel.NaturalGas, 0.9), tower, 12000) };
    }

    internal static Hvac.SupplySystem Terminal(string family, string name, Hvac.SourceSystem? source, bool custom)
    {
        var id = new EntityId(name);
        return family switch
        {
            "DXIndoorUnit" => custom ? new Hvac.DXIndoorUnit(id,name,(Hvac.HeatPump)source!,0.81,130,0.92) : new Hvac.DXIndoorUnit(id,name,(Hvac.HeatPump)source!),
            "FanCoilUnit" => custom ? new Hvac.FanCoilUnit(id,name,source!,0.81,130,0.92) : new Hvac.FanCoilUnit(id,name,source!),
            "Radiator" => custom ? new Hvac.Radiator(id,name,source!,2450.5,0.21) : new Hvac.Radiator(id,name,source!),
            "ElectricRadiator" => custom ? new Hvac.ElectricRadiator(id,name,2450.5,0.95,0.21) : new Hvac.ElectricRadiator(id,name),
            "RadiantFloor" => custom ? new Hvac.RadiantFloor(id,name,source!,2.75) : new Hvac.RadiantFloor(id,name,source!),
            "ElectricRadiantFloor" => custom ? new Hvac.ElectricRadiantFloor(id,name,2.75) : new Hvac.ElectricRadiantFloor(id,name),
            _ => throw new InvalidDataException(family),
        };
    }

    private static Dictionary<string, object?> State(Hvac.SupplySystem item)
    {
        Dictionary<string, object?> state = item switch
        {
            Hvac.AirHandlingUnit fan => new() { ["fan_efficiency"]=fan.FanTotalEfficiency, ["fan_pressure"]=fan.FanPressureRisePascals, ["motor_efficiency"]=fan.MotorEfficiency },
            Hvac.FanCoilUnit fan => new() { ["fan_efficiency"]=fan.FanTotalEfficiency, ["fan_pressure"]=fan.FanPressureRisePascals, ["motor_efficiency"]=fan.MotorEfficiency },
            Hvac.Radiator r => new() { ["capacity"]=r.HeatingCapacityWatts, ["radiant_fraction"]=r.RadiantFraction },
            Hvac.ElectricRadiator r => new() { ["capacity"]=r.HeatingCapacityWatts, ["efficiency"]=r.Efficiency, ["radiant_fraction"]=r.RadiantFraction },
            Hvac.RadiantFloor f => new() { ["throttling_range"]=f.ThrottlingRangeCelsius },
            Hvac.ElectricRadiantFloor f => new() { ["throttling_range"]=f.ThrottlingRangeCelsius },
            _ => throw new InvalidDataException(item.GetType().Name),
        };
        state.Add("name", item.Name);
        state.Add("source", item.Source?.Name);
        return state;
    }
}
