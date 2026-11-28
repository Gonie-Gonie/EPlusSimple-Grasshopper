using System.Reflection;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Dragons.UpstreamTracker;

namespace Dragons.Construction.Tests;

internal static class CurrentConstructionCaseEvidence
{
    internal static void Run(Type suite, string groupName, string testName)
    {
        using Stream stream = suite.Assembly.GetManifestResourceStream("CurrentConstructionCases.gz")
            ?? throw new FileNotFoundException("The current Python construction fixture is missing.");
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = 0;
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using JsonDocument document = JsonDocument.Parse(gzip);
        Assert.Equal("dragons.python-reference.construction-cases.v1", document.RootElement.GetProperty("schema").GetString());
        JsonElement group = Assert.Single(document.RootElement.GetProperty("groups").EnumerateArray(),
            g => g.GetProperty("suite").GetString() == groupName);

        // These routines execute and assert on typed production constructors, properties and methods.
        // Their immutable reviewed native observations pair with the independently regenerated Python facts.
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        MethodInfo method = suite.GetMethod("ObserveNativeCase", flags, null, [typeof(int)], null)!;
        Assert.Same(suite.GetNestedType("NativeObservation", BindingFlags.NonPublic), method.ReturnType);
        var native = method.CreateDelegate<Func<int, object>>();
        Type nativePin = suite.GetNestedType("NativePin", BindingFlags.NonPublic)!;
        FieldInfo expected = suite.GetField("ExpectedNativePins", flags)!;
        Assert.Same(nativePin.MakeArrayType(), expected.FieldType);
        Array pins = (Array)expected.GetValue(null)!;
        var cases = new Dictionary<int, object>();
        foreach (JsonElement item in group.GetProperty("cases").EnumerateArray())
        {
            int index = item.GetProperty("index").GetInt32();
            JsonElement expectedNative = JsonSerializer.SerializeToElement(pins.GetValue(index));
            JsonElement currentNative = JsonSerializer.SerializeToElement(native(index));
            Assert.Equal(expectedNative.GetProperty("FactCount").GetInt32(), currentNative.GetProperty("Facts").GetArrayLength());
            Assert.Equal(expectedNative.GetProperty("FactsSha256").GetString(), currentNative.GetProperty("FactsSha256").GetString());
            Assert.NotEmpty(currentNative.GetProperty("Facts").EnumerateArray());
            Assert.Equal(JsonValueKind.Object, item.GetProperty("python").ValueKind);
            cases.Add(index, new { id = item.GetProperty("id").GetString(), native = currentNative });
        }
        string prefix = groupName.StartsWith("epsimple", StringComparison.Ordinal) ? "epsimple" : "idragon";
        foreach (JsonElement input in group.GetProperty("symbols").EnumerateArray())
        {
            string symbol = input.GetProperty("name").GetString()!;
            string hash = input.GetProperty("hash").GetString()!;
            string slug = symbol.Replace("__", "", StringComparison.Ordinal).Replace('.', '-').Replace('_', '-').ToLowerInvariant();
            object[] observations = input.GetProperty("indexes").EnumerateArray().Select(i => cases[i.GetInt32()]).ToArray();
            Assert.NotEmpty(observations);
            TrustedEvidenceRecorder.Record($"{prefix}-construction-current-{slug}-{hash.AsSpan(7, 8)}", testName,
                "not_applicable", new { upstream_symbol = symbol, upstream_symbol_sha256 = hash, fixture_sha256 = fixtureHash, observations });
        }
    }
}
