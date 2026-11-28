using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dragons.BuildingEnergy.Contracts;
using Dragons.UpstreamTracker;
using Opaque = Dragons.InvisibleDragon.Construction.Construction;

namespace Dragons.SimpleDragon.Tests;

public sealed class CurrentPhysicalConstructionsTests
{
    [Fact]
    public void ComparesAssembliesGlazingAndRegulatedConstructions()
    {
        using Stream stream = typeof(CurrentPhysicalConstructionsTests).Assembly.GetManifestResourceStream("CurrentPhysicalConstructions.gz")!;
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = 0;
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using JsonDocument fixture = JsonDocument.Parse(gzip);
        JsonElement root = fixture.RootElement;
        var outputs = root.GetProperty("symbols").EnumerateObject().ToDictionary(s => s.Name, _ => new List<object>(), StringComparer.Ordinal);
        void Add(string name, object data) => outputs[name].Add(data);
        void Surface(string member, object facts) => Add("SurfaceConstruction." + member, facts);
        GreenRetrofitModel model = GrmReader.Read(LoadGrm("CurrentGrrAshrae.grm").ToJsonString()).RequireModel();
        var converted = GreenRetrofitConverter.Convert(model).RequireEnergyModel();
        using JsonDocument written = JsonDocument.Parse(GrmWriter.Serialize(model));
        JsonElement resources = written.RootElement.GetProperty("resources");
        foreach (JsonElement item in root.GetProperty("assemblies").EnumerateArray())
        {
            string id = item.GetProperty("id").GetString()!;
            SurfaceConstruction value = Assert.Single(model.SurfaceConstructions, c => c.Id.Value == id);
            JsonElement physical = item.GetProperty("value");
            Match(physical, value);
            object obs = Shape(value);
            Add("SurfaceConstruction", obs);
            Surface("__init__", obs);
            Surface("ID", value.Id.Value);
            Surface("from_json", obs);
            SurfaceConstruction rev = value.Reverse();
            Match(item.GetProperty("reverse"), rev);
            Assert.Equal(item.GetProperty("reverse_id").GetString(), rev.Id.Value);
            Surface("reversed", Shape(rev));
            JsonElement dictionary = item.GetProperty("dictionary");
            JsonElement nativeRecord = Assert.Single(resources.GetProperty("surface_constructions").EnumerateArray(), r => r.GetProperty("id").GetString() == id);
            Assert.Equal(dictionary.GetProperty("name").GetString(), nativeRecord.GetProperty("name").GetString());
            Assert.Equal("no_use", dictionary.GetProperty("vintage_layer_position").GetString());
            Assert.Equal(JsonValueKind.Null, nativeRecord.GetProperty("vintage_layer_position").ValueKind);
            int depth = 0;
            foreach (JsonElement layer in nativeRecord.GetProperty("layers").EnumerateArray())
            {
                string mat = layer.GetProperty("material_id").GetString()!;
                JsonElement material = Assert.Single(resources.GetProperty("materials").EnumerateArray(), m => m.GetProperty("id").GetString() == mat);
                JsonElement pythonLayer = dictionary.GetProperty("layers")[depth++];
                Assert.Equal(pythonLayer.GetProperty("material").GetString(), material.GetProperty("name").GetString());
                Assert.Equal(pythonLayer.GetProperty("thickness").GetDouble(), layer.GetProperty("thickness").GetDouble());
                JsonElement pythonMaterial = Assert.Single(dictionary.GetProperty("materials").EnumerateArray(), m => m.GetProperty("name").GetString() == material.GetProperty("name").GetString());
                foreach (string property in new[] { "conductivity", "density", "specific_heat" })
                    Assert.Equal(pythonMaterial.GetProperty(property).GetDouble(), material.GetProperty(property).GetDouble());
            }
            Surface("to_dict", nativeRecord);
            var dragon = Assert.IsType<Opaque>(converted.Surfaces.First(s => s.Construction.Name == id).Construction);
            Assert.Equal(item.GetProperty("dragon_name").GetString(), dragon.Name);
            JsonElement expectedLayers = item.GetProperty("dragon_layers");
            Assert.Equal(expectedLayers.GetArrayLength(), dragon.Layers.Count);
            for (int index = 0; index < dragon.Layers.Count; index++)
            {
                Assert.Equal(expectedLayers[index].GetProperty("name").GetString(), dragon.Layers[index].Material.Name);
                Assert.Equal(expectedLayers[index].GetProperty("thickness").GetDouble(), dragon.Layers[index].ThicknessMetres);
            }
            Surface("to_dragon", new { dragon.Name, layers = dragon.Layers.Select(l => new { material = l.Material.Name, thickness = l.ThicknessMetres }).ToArray() });
        }
        SurfaceConstruction example = model.SurfaceConstructions[0];
        foreach (JsonElement item in root.GetProperty("positions").EnumerateArray())
        {
            string? pos = item.GetProperty("input").GetString();
            JsonElement expected = item.GetProperty("result");
            if (expected.TryGetProperty("error", out _))
            {
                Assert.Throws<ArgumentException>(() => new SurfaceConstruction("position", example.Layers, vintageLayerPosition: pos));
                Surface("vintage_layer_position", new { pos, rejected = true });
            }
            else
            {
                var construction = new SurfaceConstruction("position", example.Layers, vintageLayerPosition: pos);
                Assert.Equal(expected.GetProperty("position").GetString(), construction.VintageLayerPosition);
                Assert.Equal(expected.GetProperty("reverse").GetString(), construction.Reverse().VintageLayerPosition);
                Surface("vintage_layer_position", new { pos, reverse = construction.Reverse().VintageLayerPosition });
            }
        }
        JsonElement validation = root.GetProperty("construction");
        Assert.True(validation.GetProperty("auto_distinct").GetBoolean());
        Assert.Equal(0, validation.GetProperty("empty").GetInt32());
        Assert.Equal("ValueError", validation.GetProperty("invalid_pair").GetProperty("error").GetString());
        Assert.Single(validation.GetProperty("filtered").EnumerateArray());
        var auto = new SurfaceConstruction("key", example.Layers);
        Assert.Equal(auto.Id, new SurfaceConstruction("key", example.Layers).Id);
        Assert.Throws<ArgumentException>(() => new SurfaceConstruction("empty", []));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SurfaceConstructionLayer(example.Layers[0].Material, 0d));
        object boundaries = new { deterministic_id = auto.Id.Value, rejects_empty = true, rejects_zero = true };
        Surface("__init__", boundaries);
        Surface("ID", auto.Id.Value);
        Add("SurfaceConstruction", boundaries);

        SimpleDragonDatabase database = SimpleDragonDatabase.LoadEmbedded();
        foreach (JsonElement item in root.GetProperty("simple").EnumerateArray())
        {
            double u = item.GetProperty("input").GetDouble();
            JsonElement expected = item.GetProperty("result");
            SurfaceConstruction Make() => SurfaceConstruction.CreateSimple("simple", u, database.Materials.Find("insulation").Require(), database.Materials.Find("concrete").Require(), id: new EntityId("simple-opaque"));
            if (expected.TryGetProperty("error", out _))
            {
                Assert.Throws<ArgumentOutOfRangeException>(() => Make());
                Surface("create_simply", new { u, rejected = true });
            }
            else
            {
                SurfaceConstruction actual = Make();
                Match(expected, actual);
                Surface("create_simply", Shape(actual));
            }
        }
        SurfaceConstruction factoryWall = SurfaceConstruction.CreateDefaultInnerWall(database.Materials);
        Match(root.GetProperty("inner"), factoryWall);
        JsonNode innerModel = LoadGrm("CurrentUsageKitchen.grm");
        JsonNode innerSurface = innerModel["building"]!["floors"]!.AsArray().SelectMany(f => f!["zones"]!.AsArray())
            .SelectMany(z => z!["surfaces"]!.AsArray()).Single(s => (string?)s!["boundary_condition"] == "zone" && (string?)s["type"] == "wall")!;
        innerSurface["construction_id"] = "@vintage_regulation";
        var innerConverted = GreenRetrofitConverter.Convert(GrmReader.Read(innerModel.ToJsonString()).RequireModel()).RequireEnergyModel();
        var inner = Assert.IsType<Opaque>(innerConverted.Surfaces.Single(s => s.Id.Value == (string)innerSurface["id"]!).Construction);
        JsonElement innerExpected = root.GetProperty("inner").GetProperty("layers");
        Assert.Equal(innerExpected.GetArrayLength(), inner.Layers.Count);
        for (int index = 0; index < inner.Layers.Count; index++)
        {
            var layer = inner.Layers[index];
            JsonElement e = innerExpected[index];
            Assert.Equal(e.GetProperty("thickness").GetDouble(), layer.ThicknessMetres);
            Assert.Equal(e.GetProperty("conductivity").GetDouble(), layer.Material.ConductivityWattsPerMetreKelvin);
            Assert.Equal(e.GetProperty("density").GetDouble(), layer.Material.DensityKilogramsPerCubicMetre);
            Assert.Equal(e.GetProperty("specific_heat").GetDouble(), layer.Material.SpecificHeatJoulesPerKilogramKelvin);
        }
        Surface("create_default_innerwall", new { factory = Shape(factoryWall), converted = inner.Name, layers = inner.Layers.Select(l => new { l.Name, l.ThicknessMetres }).ToArray() });

        SurfaceConstructionDatabase db = database.SurfaceConstructions;
        Assert.Equal(root.GetProperty("db_dates").EnumerateArray().Select(d => d.GetString()), db.RegulationDates.Select(d => d.ToString("yyyyMMdd", CultureInfo.InvariantCulture)));
        var nativeRows = db.Entries.ToDictionary(row => row.Key.ToString(), StringComparer.Ordinal);
        JsonElement rows = root.GetProperty("db");
        Assert.Equal(rows.GetArrayLength(), nativeRows.Count);
        foreach (JsonElement row in rows.EnumerateArray())
        {
            string name = string.Join("&", row.GetProperty("key").EnumerateArray().Select(w => w.GetString()));
            SurfaceConstructionEntry entry = nativeRows[name];
            SurfaceConstruction actual = db.Find(entry.Key).Require();
            Assert.Same(entry.Construction, actual);
            Assert.Equal(row.GetProperty("id").GetString(), actual.Id.Value);
            Assert.Equal(row.GetProperty("u").GetDouble(), actual.GetUValue(), 10);
            Assert.Equal(row.GetProperty("thickness").GetArrayLength(), actual.Layers.Count);
            for (int index = 0; index < actual.Layers.Count; index++)
                Assert.Equal(row.GetProperty("thickness")[index].GetDouble(), actual.Layers[index].Thickness, 12);
            object measure = new { key = name, u = actual.GetUValue(), depths = actual.Layers.Select(l => l.Thickness).ToArray() };
            Surface("get_DB", measure);
            Surface("load_DB", measure);
        }
        foreach (JsonElement row in root.GetProperty("regulation").EnumerateArray())
        {
            DateTime date = DateTime.ParseExact(row.GetProperty("date").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            SurfaceType type = Enum.Parse<SurfaceType>(row.GetProperty("type").GetString()!, true);
            string external = row.GetProperty("state").GetString()!;
            SurfaceBoundaryCondition cond = external == "OUTDOOR" ? SurfaceBoundaryCondition.Outdoors : Enum.Parse<SurfaceBoundaryCondition>(external, true);
            string climate = row.GetProperty("climate").GetString()!;
            bool radiant = row.GetProperty("radiant").GetBoolean(), housing = row.GetProperty("housing").GetBoolean();
            var key = db.GetRegulationKey(date, type, cond, climate, radiant, housing);
            var estimate = db.FindRegulated(date, type, cond, climate, radiant, housing);
            JsonElement keyExpected = row.GetProperty("key"), estimateExpected = row.GetProperty("selected");
            if (keyExpected.TryGetProperty("value", out JsonElement expected))
                Assert.Equal(string.Join("&", expected.EnumerateArray().Select(s => s.GetString())), key.Require().ToString());
            else
                Assert.Equal("SD.DB.SURFACE_VINTAGE_NOT_COVERED", Assert.Single(key.Diagnostics).Code);
            if (estimateExpected.TryGetProperty("value", out JsonElement expectedValue))
                Assert.Equal(expectedValue.GetDouble(), estimate.Require().GetUValue(), 10);
            else
                Assert.False(estimate.Found);
            Surface("get_regulation_key", new { key = key.Value?.ToString(), diagnostic = key.Diagnostics.Count == 0 ? null : key.Diagnostics[0].Code });
            Surface("get_regulated_construction", new { u = estimate.Value?.GetUValue(), diagnostic = estimate.Diagnostics.Count == 0 ? null : estimate.Diagnostics[0].Code });
        }
        foreach (JsonElement row in root.GetProperty("windows").EnumerateArray())
        {
            string prop = row.GetProperty("prop").GetString()!, input = row.GetProperty("input").GetString()!;
            double? value = input switch { "null" => null, "negative" => -1d, "zero" => 0d, "tiny" => double.Epsilon,
                "mid" => 0.44d, "below_one" => Math.BitDecrement(1d), "one" => 1d, "nan" => double.NaN, "infinity" => double.PositiveInfinity,
                "ordinary" => 1.7d, _ => throw new InvalidDataException(input) };
            FenestrationConstruction Make() => new("window", prop == "u" ? value!.Value : 1.7d, prop == "g" ? value : 0.44d);
            object observed;
            if (row.GetProperty("error").ValueKind != JsonValueKind.Null || (value.HasValue && !double.IsFinite(value.Value)))
            {
                Assert.Throws<ArgumentOutOfRangeException>(() => Make());
                observed = new { prop, input, rejected = true };
            }
            else
            {
                FenestrationConstruction window = Make();
                double? actual = prop == "u" ? window.UValue : window.SolarHeatGainCoefficient;
                Assert.Equal(row.GetProperty("value").ValueKind == JsonValueKind.Null ? null : row.GetProperty("value").GetDouble(), actual);
                Assert.Equal(row.GetProperty("transparent").GetBoolean(), window.IsTransparent);
                observed = new { prop, input, actual, transparent = window.IsTransparent };
                Add("FenestrationConstruction.is_transparent", observed);
            }
            Add("FenestrationConstruction." + prop, observed);
        }
        foreach ((string name, List<object> observations) in outputs)
        {
            Assert.NotEmpty(observations);
            string hash = root.GetProperty("symbols").GetProperty(name).GetString()!;
            string slug = name.Replace("__", "", StringComparison.Ordinal).Replace('.', '-').Replace('_', '-').ToLowerInvariant();
            TrustedEvidenceRecorder.Record($"epsimple-physical-{slug}-{hash.AsSpan(7, 8)}", typeof(CurrentPhysicalConstructionsTests).FullName + "." + nameof(ComparesAssembliesGlazingAndRegulatedConstructions),
                "not_applicable", new { upstream_symbol = name, upstream_symbol_sha256 = hash, fixture_sha256 = fixtureHash, observations });
        }
    }

    private static void Match(JsonElement expected, SurfaceConstruction actual)
    {
        Assert.Equal(expected.GetProperty("name").GetString(), actual.Name);
        Assert.Equal(expected.GetProperty("position").GetString(), actual.VintageLayerPosition);
        Assert.Equal(expected.GetProperty("u").GetDouble(), actual.GetUValue(), 10);
        JsonElement layers = expected.GetProperty("layers");
        Assert.Equal(layers.GetArrayLength(), actual.Layers.Count);
        for (int index = 0; index < actual.Layers.Count; index++)
        {
            JsonElement e = layers[index];
            SurfaceConstructionLayer layer = actual.Layers[index];
            Assert.Equal(e.GetProperty("name").GetString(), layer.Material.Name);
            Assert.Equal(e.GetProperty("thickness").GetDouble(), layer.Thickness, 12);
            Assert.Equal(e.GetProperty("density").GetDouble(), layer.Material.Density);
            Assert.Equal(e.GetProperty("specific_heat").GetDouble(), layer.Material.SpecificHeat);
            Assert.Equal(e.GetProperty("conductivity").GetDouble(), layer.Material.Conductivity);
        }
    }

    private static object Shape(SurfaceConstruction c) => new { id = c.Id.Value, c.Name, c.VintageLayerPosition,
        layers = c.Layers.Select(l => new { l.Material.Name, l.Thickness }).ToArray() };

    private static JsonNode LoadGrm(string name)
    {
        using Stream stream = typeof(CurrentPhysicalConstructionsTests).Assembly.GetManifestResourceStream(name)!;
        return JsonNode.Parse(stream)!;
    }
}
