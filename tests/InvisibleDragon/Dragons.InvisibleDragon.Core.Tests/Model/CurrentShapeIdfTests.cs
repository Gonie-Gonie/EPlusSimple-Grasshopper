using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Dragons.InvisibleDragon.Idd;
using Dragons.InvisibleDragon.Idf;
using Dragons.InvisibleDragon.Model;
using Dragons.InvisibleDragon.Shape;
using Dragons.UpstreamTracker;

namespace Dragons.InvisibleDragon.Tests.Model;

public sealed class CurrentShapeIdfTests
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    [Fact]
    public void ComparesShapeAndZoneEmissionWithCurrentPython()
    {
        using Stream reference = typeof(CurrentShapeIdfTests).Assembly.GetManifestResourceStream("CurrentShapeIdf.gz")!;
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(reference)).ToLowerInvariant();
        reference.Position = 0;
        using var gzip = new GZipStream(reference, CompressionMode.Decompress);
        using JsonDocument fixture = JsonDocument.Parse(gzip);
        JsonElement root = fixture.RootElement;
        var outputs = root.GetProperty("symbols").EnumerateObject().ToDictionary(s => s.Name, _ => new List<object>(), StringComparer.Ordinal);
        foreach (JsonElement item in root.GetProperty("cases").EnumerateArray())
        {
            string family = item.GetProperty("family").GetString()!;
            string name = item.GetProperty("symbol").GetString()!;
            int index = item.GetProperty("index").GetInt32();
            if (family == "shading-material")
            {
                object observation = Shading(item, index);
                outputs[name].Add(new { index, observation });
                continue;
            }
            Type suite = family == "zone" ? typeof(ZoneIdfOracleParityTests) : typeof(SurfaceToIdfObjectOracleParityTests);
            Type scenarioType = suite.GetNestedType("Scenario", BindingFlags.NonPublic)!;
            MethodInfo make = suite.GetMethod("CreateScenario", Static, null, [typeof(int)], null)!;
            Assert.Same(scenarioType, make.ReturnType);
            object scenario = make.Invoke(null, [index])!;
            var model = (EnergyModel)scenarioType.GetProperty("Model")!.GetValue(scenario)!;
            EnergyModelIdfOptions options = suite.GetMethod("CreateOptions", Static, null, Type.EmptyTypes, null)!.CreateDelegate<Func<EnergyModelIdfOptions>>()();
            IdfDocument document = model.ToIdfDocument(options: options);
            if (item.TryGetProperty("conditioned", out JsonElement expected))
            {
                Zone zone = Assert.Single(model.Zones);
                bool conditioned = model.ConditionedZones.Contains(zone);
                Assert.Equal(expected.GetBoolean(), conditioned);
                outputs["Zone.is_conditioned"].Add(new { index, conditioned });
            }
            JsonElement targets = item.GetProperty("objects");
            var matched = new List<object>();
            foreach (JsonElement target in targets.EnumerateArray())
            {
                string type = target.GetProperty("type").GetString()!;
                JsonElement fields = target.GetProperty("fields");
                string id = fields[0][1].GetString()!;
                IdfObject native = Assert.Single(document[type], o => string.Equals(o.Name, id, StringComparison.Ordinal));
                JsonElement defaults = root.GetProperty("defaults").GetProperty(type);
                for (int field = 0; field < Math.Max(fields.GetArrayLength(), native.Count); field++)
                {
                    string? python = field < fields.GetArrayLength() ? Scalar(fields[field][1]) : null;
                    string? actual = field < native.Count ? native[field] : null;
                    if (family == "surface" && index == 0 && type == "BuildingSurface:Detailed" && field == 2)
                    {
                        Assert.Equal("DefaultAirBoundary", python);
                        Assert.Equal("Custom Transfer Air Boundary", actual);
                        Assert.Contains(document["Construction:AirBoundary"], air => air.Name == actual);
                        continue;
                    }
                    if (family == "zone" && index == 0 && type == "ZoneHVAC:EquipmentList" && field >= 2)
                    {
                        Assert.Null(python);
                        string[] complete = ["ZoneHVAC:Baseboard:RadiantConvective:Electric", "ElectricRadiator_named_Panel_for_Conditioned Zone",
                            "1", "1", "ALLOFF", "heating_fraction_for_ElectricRadiator_named_Panel_for_Conditioned Zone"];
                        Assert.Equal(complete[field - 2], actual);
                        Assert.Single(document[complete[0]], equipment => equipment.Name == complete[1]);
                        continue;
                    }
                    string? fallback = field < defaults.GetArrayLength() ? Scalar(defaults[field]) : null;
                    Assert.True(Equivalent(string.IsNullOrEmpty(python) ? fallback : python, string.IsNullOrEmpty(actual) ? fallback : actual),
                        $"{family}/{index} {type} {id} [{field}] Python={python}, native={actual}, default={fallback}");
                }
                matched.Add(new { type = native.ObjectType, name = native.Name, fields = native.Fields.Select(f => f.Value).ToArray() });
            }
            if (family == "zone")
            {
                Zone zone = Assert.Single(model.Zones);
                if (targets.GetArrayLength() == 0)
                {
                    suite.GetMethod("AssertAbsentTargetSlice", Static, null, [typeof(IdfDocument), typeof(string), typeof(string)], null)!
                        .CreateDelegate<Action<IdfDocument, string, string>>()(document, name, zone.Name);
                }
                if (name == "Zone.to_idf_object")
                {
                    string[] traced = item.GetProperty("traces").EnumerateArray().Select(t => t.GetProperty("label").GetString()!)
                        .Where(t => t.StartsWith("surface:", StringComparison.Ordinal)).Select(t => t.Split(':')[1]).Distinct(StringComparer.Ordinal).ToArray();
                    string[] cases = document["BuildingSurface:Detailed"].Where(o => o[3] == zone.Name).Select(o => o.Name!).ToArray();
                    Assert.Equal(item.GetProperty("surfaces").EnumerateArray().Select(s => s.GetString()), cases);
                    Assert.Equal(traced, cases.Where(c => traced.Contains(c, StringComparer.Ordinal)));
                    matched.Add(new { geometry = cases });
                }
            }
            outputs[name].Add(new { index, matched });
        }
        foreach ((string name, List<object> observations) in outputs)
        {
            Assert.NotEmpty(observations);
            string hash = root.GetProperty("symbols").GetProperty(name).GetString()!;
            string slug = name.Replace('.', '-').Replace('_', '-').ToLowerInvariant();
            TrustedEvidenceRecorder.Record($"idragon-shape-idf-{slug}-{hash.AsSpan(7, 8)}", typeof(CurrentShapeIdfTests).FullName + "." + nameof(ComparesShapeAndZoneEmissionWithCurrentPython),
                "not_applicable", new { upstream_symbol = name, upstream_symbol_sha256 = hash, fixture_sha256 = fixtureHash, observations });
        }
    }

    private static string? Scalar(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => element.GetString(),
        _ => element.GetRawText(),
    };

    private static bool Equivalent(string? python, string? native)
    {
        if (string.Equals(python, native, StringComparison.OrdinalIgnoreCase) || (string.IsNullOrEmpty(python) && string.IsNullOrEmpty(native)))
            return true;
        return double.TryParse(python, NumberStyles.Float, CultureInfo.InvariantCulture, out double expected)
            && double.TryParse(native, NumberStyles.Float, CultureInfo.InvariantCulture, out double observed)
            && Math.Abs(expected - observed) <= 1e-12 * Math.Max(1d, Math.Abs(expected));
    }

    private static object Shading(JsonElement item, int index)
    {
        var suite = typeof(ShadingMaterialIdfOracleParityTests);
        var assembler = typeof(EnergyModel).Assembly.GetType("Dragons.InvisibleDragon.Model.EnergyModelIdfAssembler", true)!;
        var generation = typeof(EnergyModel).Assembly.GetType("Dragons.InvisibleDragon.Model.IdfGenerationContext", true)!;
        MethodInfo material = assembler.GetMethod("ShadingMaterial", Static, null, [generation, typeof(IShadingDevice)], null)!;
        MethodInfo append = assembler.GetMethod("AppendWindowShading", Static, null, [typeof(IdfDocument), generation, typeof(Zone), typeof(Window), typeof(Dictionary<string, object>)], null)!;
        var methodsType = suite.GetNestedType("NativeMethods", BindingFlags.NonPublic)!;
        object methods = methodsType.GetConstructor([typeof(MethodInfo), typeof(MethodInfo)])!.Invoke([append, material]);
        IddSchema schema = suite.GetMethod("CreateShadingMaterialSchema", Static, null, Type.EmptyTypes, null)!.CreateDelegate<Func<IddSchema>>()();
        Type bindingType = suite.GetNestedType("CaseBinding", BindingFlags.NonPublic)!;
        FieldInfo cases = suite.GetField("ExpectedCases", Static)!;
        Assert.Same(bindingType.MakeArrayType(), cases.FieldType);
        object binding = ((Array)cases.GetValue(null)!).GetValue(index)!;
        Assert.Equal(item.GetProperty("id").GetString(), bindingType.GetProperty("CaseId")!.GetValue(binding));
        MethodInfo execute = suite.GetMethod("ExecuteNativeCase", Static, null, [bindingType, typeof(JsonElement), methodsType, typeof(IddSchema)], null)!;
        return execute.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [binding, item, methods, schema], System.Globalization.CultureInfo.InvariantCulture)!;
    }
}
