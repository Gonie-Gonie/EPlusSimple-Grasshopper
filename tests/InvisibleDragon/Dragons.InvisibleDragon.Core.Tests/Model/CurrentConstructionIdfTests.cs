using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Dragons.InvisibleDragon.Idf;
using Dragons.InvisibleDragon.Model;
using Dragons.UpstreamTracker;

namespace Dragons.InvisibleDragon.Tests.Model;

public sealed class CurrentConstructionIdfTests
{
    [Fact]
    public void EmitsCurrentConstructionRecordsThroughTheModel()
    {
        using Stream stream = typeof(CurrentConstructionIdfTests).Assembly.GetManifestResourceStream("CurrentConstructionIdf.gz")
            ?? throw new FileNotFoundException("The current construction IDF cases are missing.");
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = 0;
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using JsonDocument document = JsonDocument.Parse(gzip);
        JsonElement root = document.RootElement;
        Assert.Equal("dragons.python-reference.current-construction-idf.v1", root.GetProperty("schema").GetString());
        var collected = new Dictionary<string, List<object>>(StringComparer.Ordinal);

        Type suite = typeof(ConstructionFamilyIdfOracleParityTests);
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        Type scenarioType = suite.GetNestedType("Scenario", BindingFlags.NonPublic)!;
        Type bindingType = suite.GetNestedType("CaseBinding", BindingFlags.NonPublic)!;
        MethodInfo factory = suite.GetMethod("CreateScenario", flags, null, [typeof(int)], null)!;
        Assert.Same(scenarioType, factory.ReturnType);
        var create = factory.CreateDelegate<Func<int, object>>();
        MethodInfo selector = suite.GetMethod("SelectNativeTargets", flags, null, [typeof(IdfDocument), typeof(JsonElement)], null)!;
        var select = selector.CreateDelegate<Func<IdfDocument, JsonElement, IdfObject[]>>();
        MethodInfo links = suite.GetMethod("AssertNativeLinkage", flags, null,
            [bindingType, scenarioType, typeof(IdfDocument), typeof(IReadOnlyList<IdfObject>)], null)!;
        foreach (JsonElement item in root.GetProperty("cases").EnumerateArray())
        {
            object scenario = create(item.GetProperty("index").GetInt32());
            var model = (EnergyModel)scenarioType.GetProperty("Model")!.GetValue(scenario)!;
            object binding = scenarioType.GetProperty("Binding")!.GetValue(scenario)!;
            JsonElement emission = item.GetProperty("facts").GetProperty("emission");
            JsonElement records = emission.GetProperty("first_object_records");
            Assert.True(emission.GetProperty("fresh_return_value").GetBoolean());
            Assert.All(emission.GetProperty("fresh_idf_object_flags").EnumerateArray(), v => Assert.True(v.GetBoolean()));
            Assert.All(emission.GetProperty("second_fields_equal_flags").EnumerateArray(), v => Assert.True(v.GetBoolean()));
            Assert.True(model.Validate().IsValid);
            IdfDocument first = model.ToIdfDocument();
            IdfDocument second = model.ToIdfDocument();
            Assert.NotSame(first, second);
            IdfObject[] objects = select(first, records);
            IdfObject[] repeated = select(second, records);
            Assert.Equal(records.GetArrayLength(), objects.Length);
            for (int i = 0; i < objects.Length; i++)
            {
                Assert.NotSame(objects[i], repeated[i]);
                Assert.Equal(objects[i].Fields.Select(f => f.Value), repeated[i].Fields.Select(f => f.Value));
                JsonElement pyObject = records[i];
                Assert.Equal(pyObject.GetProperty("object_type").GetString(), objects[i].ObjectType);
                JsonElement fields = pyObject.GetProperty("ordered_fields");
                Assert.Equal(pyObject.GetProperty("field_count").GetInt32(), fields.GetArrayLength());
                Assert.True(objects[i].Count <= fields.GetArrayLength());
                for (int index = 0; index < fields.GetArrayLength(); index++)
                {
                    string? native = index < objects[i].Count ? objects[i][index] : null;
                    JsonElement python = fields[index].GetProperty("value");
                    switch (python.GetProperty("kind").GetString())
                    {
                        case "none":
                            Assert.True(string.IsNullOrEmpty(native));
                            break;
                        case "str":
                            Assert.Equal(python.GetProperty("value").GetString(), native ?? string.Empty);
                            break;
                        case "float":
                            Assert.True(double.TryParse(native, NumberStyles.Float, CultureInfo.InvariantCulture, out double value));
                            double expected = double.Parse(python.GetProperty("repr").GetString()!, CultureInfo.InvariantCulture);
                            Assert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(value));
                            break;
                        default:
                            throw new InvalidDataException("Unknown construction field value.");
                    }
                }
            }
            string[] graph = (string[])links.Invoke(null, BindingFlags.DoNotWrapExceptions, null,
                [binding, scenario, first, objects], CultureInfo.InvariantCulture)!;
            Assert.NotEmpty(graph);
            string name = item.GetProperty("symbol").GetString()!;
            if (!collected.TryGetValue(name, out List<object>? list))
            {
                list = new List<object>();
                collected.Add(name, list);
            }
            list.Add(new { id = item.GetProperty("id").GetString(), graph, records = objects.Select(o =>
                new { type = o.ObjectType, fields = o.Fields.Select(f => f.Value).ToArray() }).ToArray() });
        }
        Assert.Equal(5, collected.Count);
        foreach ((string symbol, List<object> observations) in collected)
        {
            Assert.Equal(2, observations.Count);
            string hash = root.GetProperty("symbols").GetProperty(symbol).GetString()!;
            string slug = symbol.Replace('.', '-').Replace('_', '-').ToLowerInvariant();
            TrustedEvidenceRecorder.Record($"idragon-construction-idf-{slug}-{hash.AsSpan(7, 8)}",
                typeof(CurrentConstructionIdfTests).FullName + "." + nameof(EmitsCurrentConstructionRecordsThroughTheModel),
                "not_applicable", new { upstream_symbol = symbol, upstream_symbol_sha256 = hash, fixture_sha256 = fixtureHash, observations });
        }
    }
}
