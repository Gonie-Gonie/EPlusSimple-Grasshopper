using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dragons.InvisibleDragon.Idd;
using Dragons.InvisibleDragon.Idf;
using Dragons.UpstreamTracker;

namespace Dragons.SimpleDragon.Tests;

public sealed class MainHvacAppendersTests
{
    [Fact]
    public void RecompilesThePinnedHvacConnectionsWithoutMutatingEarlierDocuments()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName,"upstream","main.lock.json"))) root = root.Parent;
        string path = Path.Combine(root!.FullName, "fixtures", "reference", "python-0.8.2", "hvac-appender-runtime.json");
        byte[] bytes = File.ReadAllBytes(path);
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        using JsonDocument corpus = JsonDocument.Parse(bytes);
        var failures = new List<string>();
        var observations = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
        foreach (JsonElement example in corpus.RootElement.GetProperty("examples").EnumerateArray())
        {
            string grm = example.GetProperty("grm").GetString()!;
            byte[] grmBytes = File.ReadAllBytes(Path.Combine(root.FullName, grm));
            Assert.Equal(example.GetProperty("sha256").GetString(), Convert.ToHexString(SHA256.HashData(grmBytes)).ToLowerInvariant());
            var converted = GreenRetrofitConverter.Convert(GrmReader.Read(Encoding.UTF8.GetString(grmBytes)).RequireModel());
            var graph = converted.RequireEnergyModel();
            foreach (var assignment in graph.HvacAssignments)
            {
                Assert.Contains(graph.Zones, zone => zone.Id == assignment.ZoneId);
                foreach (var system in assignment.Supply.Systems.Where(item => item.Source is not null))
                {
                    Assert.Same(system.Source, Assert.Single(assignment.Supply.Sources, item => item.Id == system.Source!.Id));
                }
            }
            IdfDocument first = converted.ToIdfDocument();
            string original = IdfWriter.Write(first);
            IdfDocument second = converted.ToIdfDocument();
            Assert.NotSame(first, second);
            Assert.Equal(original, IdfWriter.Write(first));
            Assert.Equal(original, IdfWriter.Write(second));
            Assert.False(typeof(ICollection<IdfObject>).IsAssignableFrom(first.GetType()));
            JsonNode missingReference = JsonNode.Parse(grmBytes)!;
            missingReference["building"]!["floors"]![0]!["zones"]![0]!["supply_system_ids"] = new JsonArray("SUPL-NOT-IN-THIS-GRM");
            GrmReadResult rejected = GrmReader.Read(missingReference.ToJsonString());
            Assert.False(rejected.Success);
            Assert.Contains(rejected.Diagnostics, item => item.IsFailure);
            Assert.Throws<InvalidDataException>(rejected.RequireModel);
            Assert.Equal(original, IdfWriter.Write(first));
            var facts = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (JsonProperty category in example.GetProperty("objects").EnumerateObject())
            {
                string kind = category.Name;
                string[][] rows = first[kind]
                    .Where(obj => kind != "Schedule:Compact" || obj[0].Contains("_fraction_for_", StringComparison.Ordinal))
                    .Select(obj => obj.Fields.Select(field => kind == "Schedule:Compact" && double.TryParse(field.Value,
                        NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
                        ? "f64:" + BitConverter.DoubleToInt64Bits(number).ToString("x16", CultureInfo.InvariantCulture)
                        : field.Value).ToArray())
                    .Where(fields => kind is not ("BranchList" or "Connector:Splitter" or "Connector:Mixer")
                        || fields[0].Contains(" Demand ", StringComparison.Ordinal))
                    .Select(fields => fields.Reverse().SkipWhile(string.IsNullOrEmpty).Reverse().ToArray())
                    .OrderBy(fields => fields[0], StringComparer.Ordinal).ToArray();
                string[][] expected = category.Value.EnumerateArray()
                    .Select(row => row.EnumerateArray().Select(v => v.GetString()!).ToArray()).ToArray();
                string seen = string.Join('\n', rows.Select(values => string.Join('\u001f', values)));
                string expectedText = string.Join('\n', expected.Select(values => string.Join('\u001f', values)));
                if (!StringComparer.Ordinal.Equals(seen, expectedText))
                {
                    failures.Add($"{grm}/{kind}: Python={expectedText}; native={seen}");
                }
                facts[kind] = new { count = rows.Length, sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seen))).ToLowerInvariant() };
            }
            observations.Add(grm,facts);
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        var capacity = new List<object>();
        string schemaFile = Path.Combine(root.FullName, "fixtures", "reference", "python-0.8.2", "capacity-boundaries.idd.gz");
        using FileStream packed = File.OpenRead(schemaFile);
        using var reader = new StreamReader(new GZipStream(packed, CompressionMode.Decompress));
        IddSchema schema = IddParser.Parse(reader.ReadToEnd());
        const string equipmentList = "ZoneHVAC:EquipmentList";
        foreach (int count in new[] { 998, 999 })
        {
            var fields = new List<string> { "Capacity Equipment", "SequentialLoad" };
            for (int i = 1; i <= count; i++)
            {
                string number = i.ToString(CultureInfo.InvariantCulture);
                fields.AddRange(["ZoneHVAC:Baseboard:Convective:Electric", "Unit " + number, number, number, "", ""]);
            }
            var document = new IdfDocument(schema, [new IdfObject(equipmentList, fields, schema[equipmentList])]);
            var validation = IdfValidator.Validate(document, new IdfValidationOptions { ValidateReferences = false, ValidateSchemaDefaults = false });
            Assert.True(validation.IsValid, string.Join(Environment.NewLine, validation.Diagnostics));
            IdfObject actual = IdfParser.Parse(IdfWriter.Write(document), schema)[0];
            Assert.Equal(fields, actual.Fields.Select(field => field.Value));
            capacity.Add(new { groups = count, native_fields = actual.Count, last = actual[actual.Count - 5] });
        }
        foreach (JsonElement family in corpus.RootElement.GetProperty("families").EnumerateArray())
        {
            string[] kinds = family.GetProperty("types").EnumerateArray().Select(x => x.GetString()!).ToArray();
            var topology = observations.ToDictionary(pair => pair.Key, pair => pair.Value
                .Where(row => kinds.Contains(row.Key,StringComparer.Ordinal)).ToDictionary(),StringComparer.Ordinal);
            JsonElement probe = family.GetProperty("python_postprocessor");
            foreach (JsonProperty symbol in family.GetProperty("symbols").EnumerateObject())
            {
                string hash = symbol.Value.GetString()!;
                string key = symbol.Name.Replace("__", string.Empty, StringComparison.Ordinal).Replace('.', '-').Replace('_','-').ToLowerInvariant();
                List<object>? bounds = symbol.Name is "EquipmentListAppender.count_current_equipments"
                    or "SequentialLoadFractionController.find_target_equipment_number" ? capacity : null;
                TrustedEvidenceRecorder.Record($"idragon-hvac-appender-{key}-{hash[7..15]}", typeof(MainHvacAppendersTests).FullName + "." +
                    nameof(RecompilesThePinnedHvacConnectionsWithoutMutatingEarlierDocuments), "not_applicable",
                    new { upstream_symbol=symbol.Name, upstream_symbol_sha256=hash, fixture_sha256=fixtureHash, topology, fresh_document=true,
                        previous_document_unchanged=true, rejected_missing_reference=true, boundary=bounds,
                        python_observations=probe.GetProperty(symbol.Name) });
            }
        }
    }
}
