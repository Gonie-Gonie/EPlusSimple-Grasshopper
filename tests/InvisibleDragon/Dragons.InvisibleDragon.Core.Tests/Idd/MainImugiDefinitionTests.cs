using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dragons.InvisibleDragon.Idd;
using Dragons.UpstreamTracker;

namespace Dragons.InvisibleDragon.Tests.Idd;

public sealed class MainImugiDefinitionTests
{
    [Fact]
    public void ComparesIddDefinitionsAndTheirPropertiesOnIdenticalText()
    {
        using Stream stream = typeof(MainImugiDefinitionTests).Assembly.GetManifestResourceStream("imugi-definitions-oracle.json")!;
        using JsonDocument fixture = JsonDocument.Parse(stream);
        stream.Position = 0;
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        JsonElement root = fixture.RootElement;
        var schema = IddParser.Parse(string.Join("\n", root.GetProperty("objects").EnumerateArray().Select(x => x.GetString())));
        IddObjectDefinition[] objects = schema.Objects.ToArray();
        IddFieldDefinition[] fields = objects.SelectMany(o => o.Fields).ToArray();
        Assert.Equal(2, objects.Length);
        Assert.Equal(4, fields.Length);
        var observations = new Dictionary<string, object?>(StringComparer.Ordinal);

        // Compare each Python property with its public production getter or documented typed projection.
        void Check(string name, object? native, Func<JsonElement, object?>? normalizePython = null)
        {
            JsonElement python = root.GetProperty("values").GetProperty(name);
            object? expected = normalizePython is null ? python : normalizePython(python);
            EqualJson(expected, native, name);
            observations.Add(name, new { python, native });
        }
        void Field(string name, Func<IddFieldDefinition, object?> get, Func<JsonElement, object?>? normalize = null) =>
            Check("IddField." + name, fields.Select(get).ToArray(), normalize);
        void Obj(string name, Func<IddObjectDefinition, object?> get, Func<JsonElement, object?>? normalize = null) =>
            Check("IddObject." + name, objects.Select(get).ToArray(), normalize);

        Field("name", f => f.Name);
        Field("external_list", f => f.ExternalList);
        Field("is_autocalculatable", f => f.IsAutocalculatable);
        Field("is_autosizable", f => f.IsAutosizable);
        Field("is_deprecated", f => f.IsDeprecated);
        Field("is_extensible", f => f.BeginsExtensible);
        Field("is_required", f => f.IsRequired);
        Field("is_retaincase", f => f.RetainsCase);
        Field("key", f => f.Choices);
        Field("object_list", f => f.ObjectLists);
        Field("reference", f => f.References);
        Field("reference_cls", f => f.ReferenceClassNames);
        Field("memo", f => f.Notes, MemoLines);
        Field("unit", f => f.UnitsBasedOnField is string token ? "BasedOn:" + token : f.Units ?? "");
        Assert.Equal("ft3/s", fields[1].IpUnits);
        Field("default", f => f.DefaultValue, array => array.EnumerateArray().Select(DefaultText));
        Field("minimum", f => f.Minimum is IddNumericBound b ? b.IsInclusive ? b.Value : Math.BitIncrement(b.Value) : null, NumericBounds);
        Field("maximum", f => f.Maximum is IddNumericBound b ? b.IsInclusive ? b.Value : Math.BitDecrement(b.Value) : null, NumericBounds);
        Assert.False(fields[1].Minimum!.IsInclusive);
        Assert.False(fields[1].Maximum!.IsInclusive);
        Assert.True(fields[3].Minimum!.IsInclusive);
        Assert.True(fields[3].Maximum!.IsInclusive);
        Field("type", f => f.DataType switch
        {
            IddDataType.Choice => "choice", IddDataType.Real => "real",
            IddDataType.ObjectList => "object-list", IddDataType.IntegerNumber => "integer",
            _ => throw new InvalidDataException("Unexpected IDD type " + f.DataType),
        });
        Field("referenceable", f => objects.SelectMany(o => o.Fields
            .Where(candidate => candidate.ObjectLists.Intersect(f.References, StringComparer.Ordinal).Any())
            .Select(candidate => new { @object = o.Name, field = candidate.Name })));

        Obj("name", o => o.Name);
        Obj("is_unique", o => o.IsUnique);
        Obj("is_required", o => o.IsRequired);
        Obj("is_obsolete", o => o.ObsoleteMessage is not null);
        Assert.Equal("Use New:Control", objects[0].ObsoleteMessage);
        Obj("min_fields", o => o.MinimumFields);
        Obj("extensible", o => o.ExtensibleGroupSize);
        Obj("format", o => o.Format);
        Obj("memo", o => o.Memo, MemoLines);
        Obj("reference", o => o.AdditionalDirectives.TryGetValue("reference-class-name", out var names) ? names.Single() : null);
        Obj("idd_index", o => o.Fields.Select(f => f.Token));
        Obj("default", o => o.Fields.Select(f => f.DefaultValue),
            array => array.EnumerateArray().Select(row => row.EnumerateArray().Select(DefaultText)));
        Obj("required_fields", o => o.Fields.Where(f => f.IsRequired).Select(f => f.Name));
        // Python exposes the optional object directive. The native index also resolves a field-level marker.
        var starts = objects.Select(o => o.ExtensibleStartIndex).ToArray();
        Assert.Equal(new int?[] { 1, 1 }, starts);
        string?[] declaredStarts = objects.Select(o =>
            o.AdditionalDirectives.TryGetValue("begin-extensible", out var values) ? values.Single() : null).ToArray();
        Check("IddObject.begin_extensible", declaredStarts);
        observations["IddObject.begin_extensible"] = new { declaredStarts, native_indices = starts };

        var parsed = IddParser.Parse("Standalone,\n  A1; " + root.GetProperty("field_text").GetString()).Objects.Single().Fields.Single();
        JsonElement standalone = root.GetProperty("standalone");
        Assert.Equal(standalone.GetProperty("name").GetString(), parsed.Name);
        Assert.Equal(DefaultText(standalone.GetProperty("default")), parsed.DefaultValue);
        observations.Add("IddField.from_text", new { parsed.Name, parsed.DefaultValue });
        observations.Add("IddObject.from_text", objects.Select(o => new { o.Name, fields = o.Fields.Select(f => f.Name) }));

        var explicitFields = new[] { "On", "On", "Off" }
            .Select(value => new IddFieldDefinition("A1", 0, IddFieldKind.Alpha, "Mode", choices: ["On", "Off"], defaultValue: value)).ToArray();
        var explicitObjects = explicitFields.Select(f => new IddObjectDefinition("Example", "Group", [f])).ToArray();
        void Constructor<T>(string symbol, T[] samples, Func<T, string> name, Func<T, object?> defaults) where T : class
        {
            JsonElement python = root.GetProperty("constructors").GetProperty(symbol);
            string[] names = samples.Select(name).ToArray();
            object?[] defaultValues = samples.Select(defaults).ToArray();
            EqualJson(python.GetProperty("names"), names, symbol);
            EqualJson(python.GetProperty("defaults"), defaultValues, symbol);
            bool sameReference = samples[0].Equals(samples[0]);
            bool sameValuesEqual = samples[0].Equals(samples[1]);
            bool differentValuesEqual = samples[0].Equals(samples[2]);
            Assert.Equal(python.GetProperty("identity_equals").GetBoolean(), sameReference);
            Assert.True(python.GetProperty("same_values_equal").GetBoolean());
            Assert.False(sameValuesEqual);
            Assert.Equal(python.GetProperty("different_values_equal").GetBoolean(), differentValuesEqual);
            var observed = new { names, defaults = defaultValues, sameReference, sameValuesEqual, differentValuesEqual };
            observations.Add(symbol, observed);
            observations.Add(symbol + ".__init__", observed);
            observations.Add(symbol + ".__eq__", observed);
        }
        Constructor("IddField", explicitFields, f => f.Name, f => f.DefaultValue);
        Constructor("IddObject", explicitObjects, o => o.Name, o => o.Fields.Select(f => f.DefaultValue).ToArray());
        Assert.Equal(40, observations.Count);
        foreach (JsonProperty item in root.GetProperty("symbols").EnumerateObject())
        {
            string name = item.Name;
            string hash = item.Value.GetString()!;
            JsonProperty scenario = Assert.Single(root.GetProperty("scenario_facts").EnumerateObject(), s =>
                s.Value.GetProperty("symbols").EnumerateArray().Any(x => x.GetString() == name));
            TrustedEvidenceRecorder.Record("imugi-definitions-" + name.Replace('.', '-').Replace("_", "").ToLowerInvariant() + "-" + hash[7..15],
                typeof(MainImugiDefinitionTests).FullName + "." + nameof(ComparesIddDefinitionsAndTheirPropertiesOnIdenticalText),
                "not_applicable", new { symbol = name, symbol_hash = hash, fixture_sha256 = fixtureHash, scenario = scenario.Name, native = observations[name] });
        }
    }

    private static object MemoLines(JsonElement array) => array.EnumerateArray().Select(value =>
        value.GetString()!.Trim().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.StartsWith("- ", StringComparison.Ordinal) ? line[2..] : line).ToArray());

    private static object NumericBounds(JsonElement array) => array.EnumerateArray()
        .Select(value => value.ValueKind == JsonValueKind.Null ? (double?)null : value.GetDouble()).ToArray();

    private static string? DefaultText(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null => null, JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.GetDouble().ToString("R", CultureInfo.InvariantCulture),
        _ => throw new InvalidDataException("Unexpected IDD default " + element),
    };

    private static void EqualJson(object? expected, object? actual, string symbol)
    {
        var left = JsonSerializer.SerializeToNode(expected);
        var right = JsonSerializer.SerializeToNode(actual);
        Assert.True(JsonNode.DeepEquals(left, right), $"{symbol}: Python {left} / native {right}");
    }
}
