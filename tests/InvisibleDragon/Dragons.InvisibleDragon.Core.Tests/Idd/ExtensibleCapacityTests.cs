using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dragons.InvisibleDragon.Idd;
using Dragons.InvisibleDragon.Idf;
using Dragons.UpstreamTracker;

namespace Dragons.InvisibleDragon.Tests.Idd;

public sealed class ExtensibleCapacityTests
{
    [Fact]
    public void PreservesEquipmentAndBranchGroupsBeyondThePythonDefault()
    {
        const string symbolHash = "sha256:14808d8633f836ef7d35b4bde796b82cbd6c62e86cfdfa6c3922d5aaa88c9449";
        var assembly = typeof(ExtensibleCapacityTests).Assembly;
        using Stream oracle = assembly.GetManifestResourceStream("idf-capacity-oracle.json")!;
        using JsonDocument fixture = JsonDocument.Parse(oracle);
        JsonElement root = fixture.RootElement;
        Assert.Equal("check_idf", root.GetProperty("symbol").GetString());
        Assert.Equal(symbolHash, root.GetProperty("symbol_sha256").GetString());
        Assert.Equal("c307d88afba83fba3603c04899b0ec063f7472879d80d5cfa75020202707d55f",
            root.GetProperty("official_idd_sha256").GetString());
        using Stream packed = assembly.GetManifestResourceStream("capacity-boundaries.idd.gz")!;
        using var gzip = new GZipStream(packed, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        IddSchema schema = IddParser.Parse(reader.ReadToEnd());
        Assert.Equal(root.GetProperty("excerpt_sha256").GetString(), schema.SourceSha256);
        var options = new IdfValidationOptions { ValidateReferences = false, ValidateSchemaDefaults = false };
        var observations = new List<object>();
        foreach (JsonElement item in root.GetProperty("cases").EnumerateArray())
        {
            string profile = item.GetProperty("profile").GetString()!;
            string objectType = item.GetProperty("object").GetString()!;
            int groups = item.GetProperty("groups").GetInt32();
            bool branches = objectType == "BranchList";
            var fields = new List<string>(branches ? ["Branches"] : ["Equipment", "SequentialLoad"]);
            for (int n = 1; n <= groups; n++)
            {
                string number = n.ToString(CultureInfo.InvariantCulture);
                if (branches)
                {
                    fields.Add("Branch " + number);
                }
                else
                {
                    fields.AddRange(["ZoneHVAC:Baseboard:Convective:Electric", "Unit " + number, number, number, "", ""]);
                }
            }
            var definition = schema[objectType];
            var document = new IdfDocument(schema, [new IdfObject(objectType, fields, definition)]);
            Assert.NotNull(definition.ResolveField(fields.Count - 1));
            Assert.Equal(item.GetProperty("fields").GetInt32(), fields.Count);
            var validation = IdfValidator.Validate(document, options);
            Assert.True(validation.IsValid, string.Join(Environment.NewLine, validation.Diagnostics));
            string serialized = IdfWriter.Write(document);
            IdfDocument restored = IdfParser.Parse(serialized, schema);
            Assert.Equal(fields, restored[0].Fields.Select(field => field.Value).ToArray());
            bool pythonAccepted = item.GetProperty("accepted").GetBoolean();
            Assert.Equal(profile == "increased" || groups <= (branches ? 1200 : 80), pythonAccepted);
            if (!pythonAccepted)
            {
                Assert.Contains("exceeds named capacity", item.GetProperty("error").GetString(), StringComparison.Ordinal);
            }
            observations.Add(new { profile, type = objectType, groups, python_accepted = pythonAccepted,
                native_fields = restored[0].Count, last_name = restored[0][branches ? fields.Count - 1 : fields.Count - 5] });
        }

        var fixedDocument = new IdfDocument(schema, [new IdfObject("Version", new[] { "26.2", "extra" }, schema["Version"])]);
        Assert.Contains("1 hidden tail fields", root.GetProperty("nonextensible_version_error").GetString(), StringComparison.Ordinal);
        Assert.Contains(IdfValidator.Validate(fixedDocument, options).Diagnostics, d => d.Code == "IDF_TOO_MANY_FIELDS");
        Assert.Equal(8, observations.Count);
        oracle.Position = 0;
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(oracle)).ToLowerInvariant();
        TrustedEvidenceRecorder.Record("idragon-idf-capacity-check-14808d86",
            typeof(ExtensibleCapacityTests).FullName + "." + nameof(PreservesEquipmentAndBranchGroupsBeyondThePythonDefault),
            "not_applicable", new { upstream_symbol = "check_idf", upstream_symbol_sha256 = symbolHash,
                fixture_sha256 = fixtureHash, nonextensible_overflow = "IDF_TOO_MANY_FIELDS", observations });
    }
}
