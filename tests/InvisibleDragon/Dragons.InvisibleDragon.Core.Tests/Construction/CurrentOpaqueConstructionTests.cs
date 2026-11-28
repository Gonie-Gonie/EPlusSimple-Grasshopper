using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Dragons.InvisibleDragon.Construction;
using Dragons.UpstreamTracker;
using OpaqueConstruction = Dragons.InvisibleDragon.Construction.Construction;

namespace Dragons.InvisibleDragon.Tests.Construction;

public sealed class CurrentOpaqueConstructionTests
{
    private static readonly double[] Baseline = [0.42, 810, 900, 0.8, 0.45, 0.63];
    private static readonly string[] MaterialProperties =
    [
        nameof(Material.ConductivityWattsPerMetreKelvin), nameof(Material.DensityKilogramsPerCubicMetre),
        nameof(Material.SpecificHeatJoulesPerKilogramKelvin), nameof(Material.ThermalAbsorptance),
        nameof(Material.SolarAbsorptance), nameof(Material.VisibleAbsorptance),
    ];

    [Fact]
    public void MatchesOpaquePropertiesAndValidationBoundaries()
    {
        using Stream stream = typeof(CurrentOpaqueConstructionTests).Assembly.GetManifestResourceStream("OpaqueConstructionCases.json")
            ?? throw new FileNotFoundException("The active opaque construction reference is missing.");
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = 0;
        using JsonDocument document = JsonDocument.Parse(stream);
        JsonElement root = document.RootElement;
        Assert.Equal("dragons.python-reference.current-opaque-construction.v1", root.GetProperty("schema").GetString());
        var collected = new Dictionary<string, List<object>>(StringComparer.Ordinal);
        foreach (JsonElement item in root.GetProperty("cases").EnumerateArray())
        {
            string id = item.GetProperty("id").GetString()!;
            JsonElement input = item.GetProperty("inputs");
            JsonElement python = item.GetProperty("python");
            JsonElement actual = Evaluate(id, input, python);
            foreach (JsonElement target in item.GetProperty("targets").EnumerateArray())
            {
                string name = target.GetString()!;
                if (!collected.TryGetValue(name, out List<object>? records))
                {
                    records = new List<object>();
                    collected.Add(name, records);
                }
                records.Add(new { id, native = actual });
            }
        }
        Assert.Equal(25, collected.Count);
        foreach ((string name, List<object> observations) in collected)
        {
            string hash = root.GetProperty("symbols").GetProperty(name).GetString()!;
            string slug = name.Replace("__", "", StringComparison.Ordinal).Replace('.', '-').Replace('_', '-').ToLowerInvariant();
            TrustedEvidenceRecorder.Record($"idragon-opaque-{slug}-{hash.AsSpan(7, 8)}",
                typeof(CurrentOpaqueConstructionTests).FullName + "." + nameof(MatchesOpaquePropertiesAndValidationBoundaries),
                "not_applicable", new { upstream_symbol = name, upstream_symbol_sha256 = hash, fixture_sha256 = fixtureHash, observations });
        }
    }

    private static Material Build(double[] values, string name = "M") =>
        new(name, values[0], values[1], values[2], values[3], values[4], values[5]);

    private static string Bits(double value) => BitConverter.DoubleToUInt64Bits(value).ToString("x16", CultureInfo.InvariantCulture);
    private static double Value(JsonElement input) => BitConverter.UInt64BitsToDouble(
        ulong.Parse(input.GetProperty("bits").GetString()!, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    private static double[] Numbers(JsonElement data, string key) =>
        data.GetProperty(key).EnumerateArray().Select(n => n.GetDouble()).ToArray();
    private static string[] Texts(JsonElement data, string key) =>
        data.GetProperty(key).EnumerateArray().Select(n => n.GetString()!).ToArray();
    private static string[] LayerState(Layer layer) =>
        [Bits(layer.ThicknessMetres), Bits(layer.UValue), Bits(layer.HeatCapacityJoulesPerSquareMetreKelvin)];

    private static JsonElement Evaluate(string id, JsonElement input, JsonElement python)
    {
        Material material = Build(Baseline);
        Material other = Build([0.05, 680, 1200, 0.5, 0.4, 0.3], "N");
        if (id.StartsWith("material-state-", StringComparison.Ordinal))
        {
            Material current = Build(Numbers(input, "values"));
            string[] values = [Bits(current.ConductivityWattsPerMetreKelvin), Bits(current.DensityKilogramsPerCubicMetre),
                Bits(current.SpecificHeatJoulesPerKilogramKelvin), Bits(current.ThermalAbsorptance),
                Bits(current.SolarAbsorptance), Bits(current.VisibleAbsorptance)];
            Assert.Equal(Texts(python, "values"), values);
            return JsonSerializer.SerializeToElement(values);
        }
        if (id.StartsWith("material-", StringComparison.Ordinal) || id.StartsWith("layer-thickness-", StringComparison.Ordinal))
        {
            double value = Value(input);
            bool immutable;
            Exception? error;
            if (input.TryGetProperty("property", out JsonElement property))
            {
                double[] values = (double[])Baseline.Clone();
                int index = property.GetInt32();
                values[index] = value;
                immutable = typeof(Material).GetProperty(MaterialProperties[index])!.SetMethod is null;
                error = Record.Exception(() => { _ = Build(values); });
            }
            else
            {
                immutable = typeof(Layer).GetProperty(nameof(Layer.ThicknessMetres))!.SetMethod is null;
                error = Record.Exception(() => { _ = new Layer("L", material, value); });
            }
            Assert.True(immutable);
            string created = python.GetProperty("created").GetString()!;
            Assert.Equal(created, python.GetProperty("assigned").GetString());
            if (double.IsFinite(value) && created == "accepted")
            {
                Assert.Null(error);
            }
            else
            {
                Assert.IsType<ArgumentOutOfRangeException>(error);
            }
            return JsonSerializer.SerializeToElement(new { accepted = error is null, immutable, python = created });
        }
        if (id.StartsWith("layer-state-", StringComparison.Ordinal))
        {
            double thickness = input.GetProperty("thickness").GetDouble();
            var original = new Layer("L", material, thickness);
            var changed = new Layer("L", other, thickness);
            Assert.Same(material, original.Material);
            Assert.Same(other, changed.Material);
            Assert.Null(typeof(Layer).GetProperty(nameof(Layer.Material))!.SetMethod);
            Assert.True(python.GetProperty("retained").GetBoolean());
            Assert.True(python.GetProperty("reassigned").GetBoolean());
            string[] before = LayerState(original);
            string[] after = LayerState(changed);
            Assert.Equal(Texts(python, "before"), before);
            Assert.Equal(Texts(python, "after"), after);
            return JsonSerializer.SerializeToElement(new { before, after });
        }
        if (id.StartsWith("assembly-state-", StringComparison.Ordinal))
        {
            Layer[] layers = Numbers(input, "thicknesses").Select((v, i) =>
                new Layer("Layer" + i.ToString(CultureInfo.InvariantCulture), i % 2 == 0 ? material : other, v)).ToArray();
            var wall = new OpaqueConstruction("Wall", layers);
            OpaqueConstruction reversed = wall.Reverse();
            Assert.Equal(Texts(python, "layer_names"), wall.Layers.Select(l => l.Name));
            Assert.Equal(Texts(python, "reversed_names"), reversed.Layers.Select(l => l.Name));
            Assert.Equal(python.GetProperty("reversed_name").GetString(), reversed.Name);
            Assert.Equal(python.GetProperty("explicit_name").GetString(), wall.Reverse("Named").Name);
            Assert.True(python.GetProperty("original_alias").GetBoolean());
            Assert.True(python.GetProperty("reversed_alias").GetBoolean());
            for (int i = 0; i < layers.Length; i++)
            {
                Assert.Same(layers[i], wall.Layers[i]);
                Assert.Same(layers[i], reversed.Layers[layers.Length - 1 - i]);
            }
            string[] aggregate = [Bits(wall.UValue), Bits(wall.HeatCapacityJoulesPerSquareMetreKelvin), Bits(wall.ThicknessMetres)];
            Assert.Equal(Texts(python, "aggregate"), aggregate);
            return JsonSerializer.SerializeToElement(new { aggregate, reversed.Name });
        }
        if (id == "empty-construction")
        {
            Assert.True(python.GetProperty("accepted").GetBoolean());
            Assert.Throws<ArgumentException>(() => new OpaqueConstruction("Empty", []));
            return JsonSerializer.SerializeToElement(new { accepted = false });
        }

        var first = new Layer("First", material, 0.01);
        var second = new Layer("Second", Build(Baseline), 0.01);
        var originalWall = new OpaqueConstruction("A", [first]);
        var copy = new OpaqueConstruction("A", [second]);
        if (id.StartsWith("equality-", StringComparison.Ordinal))
        {
            object firstValue, secondValue, differentValue;
            switch (id)
            {
                case "equality-Material":
                    (firstValue, secondValue, differentValue) = (material, Build(Baseline), other);
                    break;
                case "equality-Layer":
                    (firstValue, secondValue, differentValue) = (first, second, new Layer("First", other, .01));
                    break;
                case "equality-Construction":
                    (firstValue, secondValue, differentValue) = (originalWall, copy, new OpaqueConstruction("Other", [first]));
                    break;
                default:
                    throw new InvalidDataException(id);
            }
            Assert.Equal(python.GetProperty("same").GetBoolean(), firstValue.Equals(firstValue));
            Assert.Equal(python.GetProperty("equal").GetBoolean(), firstValue.Equals(secondValue));
            Assert.Equal(python.GetProperty("different").GetBoolean(), firstValue.Equals(differentValue));
            Assert.Equal(id == "equality-Material" ? "TypeError" : "AttributeError", python.GetProperty("null").GetString());
            Assert.False(firstValue.Equals(null));
            return JsonSerializer.SerializeToElement(new { equal = firstValue.Equals(secondValue), different = firstValue.Equals(differentValue), native_null = false });
        }
        (string nameA, string nameB, object a, object b) = id switch
        {
            "hash-Layer" => (first.Name, second.Name, (object)first, (object)second),
            "hash-Construction" => (originalWall.Name, copy.Name, (object)originalWall, (object)copy),
            _ => throw new InvalidDataException(id),
        };
        Assert.Equal(python.GetProperty("a_name").GetBoolean(), a.GetHashCode() == StringComparer.Ordinal.GetHashCode(nameA));
        Assert.Equal(python.GetProperty("b_name").GetBoolean(), b.GetHashCode() == StringComparer.Ordinal.GetHashCode(nameB));
        bool sameHash = a.GetHashCode() == b.GetHashCode();
        Assert.Equal(python.GetProperty("same_hash").GetBoolean(), sameHash);
        Assert.Equal(python.GetProperty("equal").GetBoolean(), a.Equals(b));
        return JsonSerializer.SerializeToElement(new { same_hash = sameHash, equal = a.Equals(b) });
    }
}
