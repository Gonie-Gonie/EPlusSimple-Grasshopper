using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dragons.EnergyPlus.Runtime;
using Dragons.InvisibleDragon.Idd;
using Dragons.InvisibleDragon.Idf;
using Dragons.UpstreamTracker;

namespace Dragons.InvisibleDragon.Tests.Idf;

public sealed class MainImugiObjectTests
{
    [Fact]
    public async Task ComparesDocumentObjectAndCollectionBehavior()
    {
        using Stream input = typeof(MainImugiObjectTests).Assembly.GetManifestResourceStream("imugi-objects-oracle.json")!;
        using JsonDocument fixture = JsonDocument.Parse(input);
        input.Position = 0;
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
        JsonElement root = fixture.RootElement;
        var observations = new Dictionary<string, object?>(StringComparer.Ordinal);
        void Record(object? observation, params string[] names)
        {
            foreach (string name in names)
            {
                observations.Add(name, observation);
            }
        }
        await CompareDocument(root, Record);
        CompareObjects(root, Record);
        Assert.Equal(41, observations.Count);
        foreach (var (name, actual) in observations)
        {
            string hash = root.GetProperty("symbols").GetProperty(name).GetString()!;
            TrustedEvidenceRecorder.Record("imugi-object-" + name.Replace('.', '-').Replace("_", "").ToLowerInvariant() + "-" + hash[7..15],
                typeof(MainImugiObjectTests).FullName + "." + nameof(ComparesDocumentObjectAndCollectionBehavior), "not_applicable",
                new { symbol = name, symbol_hash = hash, fixture_sha256 = fixtureHash, actual });
        }
    }

    private static async Task CompareDocument(JsonElement root, Action<object?, string[]> record)
    {
        JsonElement python = root.GetProperty("document");
        var schema = IddParser.Parse("""
            !IDD_Version 26.2.0
            Version,
              A1; \field Version Identifier
            Zone,
              A1, \field Name
              N1; \field Direction of Relative North
            Building,
              \required-object
              A1; \field Name
            """);
        var doc = IdfParser.Parse(python.GetProperty("input").GetString()!, schema);
        var empty = new IdfDocument();
        Assert.Equal(python.GetProperty("empty_count").GetInt32(), empty.Count);
        Assert.Null(empty.Schema);
        Assert.Null(empty.EnergyPlusVersion);
        int[] expectedVersion = python.GetProperty("default_version").EnumerateArray().Select(x => x.GetInt32()).ToArray();
        Assert.Equal(expectedVersion, EnergyPlusDefaults.DefaultVersion.ToArray());
        Assert.Equal("26.2", doc.EnergyPlusVersion);
        Assert.Equal(string.Join(".", expectedVersion), doc.Schema!.Version);
        record(new { empty.Count, empty_schema = empty.Schema is null, native_version = doc.EnergyPlusVersion, expectedVersion },
            ["IDF", "IDF.__init__", "IDF.idd", "IDF.version"]);

        object[][] ZoneValues(IdfDocument d) => d["Zone"].Select(o => new object[]
            { o["Name"], double.Parse(o["Direction of Relative North"], CultureInfo.InvariantCulture) }).ToArray();
        object[][] values = ZoneValues(doc);
        EqualNumbersAndNames(python.GetProperty("names_and_angles"), values);
        string text = IdfWriter.Write(doc);
        Assert.Equal(text, IdfWriter.Write(doc));
        EqualNumbersAndNames(python.GetProperty("roundtrip"), ZoneValues(IdfParser.Parse(text, schema)));
        EqualNumbersAndNames(python.GetProperty("names_and_angles"),
            ZoneValues(IdfParser.Parse(python.GetProperty("rendered_body").GetString()!, schema)));
        record(values, ["IDF.__str__"]);
        var missingBuilding = Assert.Single(IdfValidator.Validate(doc).Diagnostics, d => d.Message.Contains("Building", StringComparison.Ordinal));
        JsonElement validity = Scenario(root, "imugi-idf-object-core.idf-text-append-and-validity").GetProperty("check_validity_without_required");
        Assert.Equal("ValueError", validity.GetProperty("type").GetString());
        Assert.Contains("Building", validity.GetProperty("message").GetString(), StringComparison.Ordinal);
        record(new { missingBuilding.Code, python = "ValueError" }, ["IDF.check_validity"]);
        string work = Path.Combine(Path.GetTempPath(), "dragons-object-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            string target = Path.Combine(work, "authored.idf");
            IdfWriter.WriteFile(target, doc);
            Assert.True(python.GetProperty("automatic_filenames_distinct").GetBoolean());
            Assert.True(python.GetProperty("written_has_runtime_header").GetBoolean());
            string written = File.ReadAllText(target);
            Assert.DoesNotContain("! at ", written, StringComparison.Ordinal);
            EqualNumbersAndNames(python.GetProperty("roundtrip"), ZoneValues(IdfParser.ParseFile(target, schema)));
            record(new { caller_filename = Path.GetFileName(target), has_header_timestamp = written.Contains("! at ", StringComparison.Ordinal), values },
                ["IDF.default_filename", "IDF.write"]);
            JsonElement absence = python.GetProperty("missing_runtime");
            Assert.Equal("FileNotFoundError", absence.GetProperty("type").GetString());
            Assert.Equal("ExpandObjects.exe", absence.GetProperty("file").GetString());
            var resolution = await new RuntimeResolver().ResolveAsync(new EnergyPlusRuntimeResolveOptions { RuntimeRoot = Path.Combine(work, "missing-runtime") });
            Assert.False(resolution.IsSuccess);
            Assert.NotNull(resolution.Failure);
            record(new { python = "FileNotFoundError", native = resolution.Failure!.Code, attempted = resolution.AttemptedRoots.Count }, ["IDF.run"]);
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    private static void CompareObjects(JsonElement root, Action<object?, string[]> record)
    {
        JsonElement attached = root.GetProperty("attached");
        JsonElement grouped = root.GetProperty("grouped");
        string[] names = attached.GetProperty("fields").EnumerateArray().Select(x => x.GetString()!).ToArray();
        var fields = new[]
        {
            new IddFieldDefinition("A1", 0, IddFieldKind.Alpha, "Name", isRequired: true, dataType: IddDataType.Alpha),
            new IddFieldDefinition("A2", 1, IddFieldKind.Alpha, "Mode", dataType: IddDataType.Choice, choices: ["On", "Off"], defaultValue: "Off"),
            new IddFieldDefinition("N1", 2, IddFieldKind.Numeric, "Size", dataType: IddDataType.Real, defaultValue: "1.5",
                minimum: new IddNumericBound(0, true), maximum: new IddNumericBound(10, true)),
        };
        var definition = new IddObjectDefinition("Oracle:Object", "", fields);
        var schema = new IddSchema("26.2.0", "", new string('a', 64), [definition]);
        var doc = new IdfDocument(schema);
        IdfObjectCollection rows = doc["Oracle:Object"];
        IdfObject Make(string name, string mode, string size) => new("Oracle:Object", [name, mode, size], definition);
        var isolated = Make("Oracle Name", "on", "3.0");
        JsonElement core = Scenario(root, "imugi-idf-object-core.idf-object-construction-indexing-and-text");
        Assert.Equal(core.GetProperty("getitem_name").GetProperty("value").GetString(), isolated["Name"]);
        Assert.Equal(isolated["Name"], isolated[0]);
        record(new { isolated.Name, native_raw_mode = isolated["Mode"], native_numeric_token = isolated["Size"] },
            ["IdfObject", "IdfObject.__init__", "IdfObject.__getitem__"]);
        isolated["Mode"] = "OFF";
        isolated["Size"] = "4.5";
        Assert.Equal(core.GetProperty("normalized_mode").GetProperty("value").GetString()!.ToUpperInvariant(), isolated["Mode"]);
        Assert.Equal(core.GetProperty("normalized_size").GetProperty("repr").GetString(), isolated["Size"]);
        record(new { mode = isolated["Mode"], size = isolated["Size"] }, ["IdfObject.__setitem__"]);
        Assert.Same(definition, isolated.Definition);
        record(definition.Name, ["IdfObject.idd"]);
        Assert.True(Scenario(root, "imugi-idf-object-core.idf-object-relationships-and-rename").GetProperty("rename_without_referenceable_is_noop").GetBoolean());
        isolated["Name"] = "Renamed";
        Assert.Equal("Renamed", isolated.Name);
        record(isolated.Name, ["IdfObject.rename"]);

        var first = Make("First", "On", "1.0");
        var zero = Make("Zero", "Off", "0.0");
        rows.Append(first);
        rows.Insert(0, zero);
        var second = Make("Second", "On", "2.0");
        Assert.True(doc.Remove(first));
        rows.Insert(1, second);
        Assert.Equal(2, rows.Count);
        Assert.Same(second, rows["Second"]);
        Same(attached.GetProperty("names"), rows.Select(o => o.Name));
        Assert.Equal(attached.GetProperty("named").GetString(), rows[1].Name);
        Assert.Equal(names, rows[1].Definition!.Fields.Select(f => f.Name));
        Assert.True(attached.GetProperty("has_parent").GetBoolean());
        Assert.True(attached.GetProperty("is_owner").GetBoolean());
        Assert.True(attached.GetProperty("schema_identity").GetBoolean());
        Assert.Same(definition, doc[1].Definition);
        Assert.Same(second, doc[1]);
        var ownership = new { document_count = doc.Count, collection_count = rows.Count, item = rows[1].Name, definition.Name,
            shared_document_view = ReferenceEquals(doc[1], rows[1]), independent_python_list = !attached.GetProperty("has_document").GetBoolean() };
        record(ownership, ["IdfObject.grandparent", "IdfObject.has_parent", "IdfObject.parent", "IdfObjectList",
            "IdfObjectList.__init__", "IdfObjectList.has_parent", "IdfObjectList.idd", "IdfObjectList.parent", "IdfObjectList.is_containor"]);
        string?[] ordered = rows.Select(o => o.Name).ToArray();
        record(new { ordered, name = rows["Second"].Name }, ["IdfObjectList.__getitem__", "IdfObjectList.__setitem__", "IdfObjectList.insert", "IdfObjectList.names"]);
        Assert.True(rows.TryGetByName("Zero", out var found));
        Assert.Same(zero, found);
        Assert.True(definition.TryGetField("Name", out _));
        record(new { names, found = found!.Name }, ["IdfObjectList.fieldnames", "IdfObjectList.has_name"]);
        string[] before = rows.Select(o => o["Mode"]).ToArray();
        Same(grouped.GetProperty("before"), before);
        foreach (var item in rows)
        {
            item["Mode"] = "On";
        }
        string[] after = rows.Select(o => o["Mode"]).ToArray();
        Same(grouped.GetProperty("after"), after);
        record(new { before, after }, ["IdfObjectList.get_fields", "IdfObjectList.set_fields"]);

        JsonElement validation = Scenario(root, "imugi-idf-object-core.idf-object-validation-and-choices");
        Assert.True(IdfValidator.Validate(doc).IsValid);
        Assert.Equal(new[] { "On", "Off" }, validation.GetProperty("choices_mode").EnumerateArray().Select(x => x.GetProperty("value").GetString()));
        Assert.Equal(new[] { "On", "Off" }, definition["Mode"].Choices);
        second["Mode"] = "Maybe";
        string code = Assert.Single(IdfValidator.Validate(doc).Diagnostics, d => d.Code.EndsWith("_CHOICE", StringComparison.Ordinal)).Code;
        Assert.Equal("InvalidFieldValue", validation.GetProperty("static_invalid").GetProperty("type").GetString());
        second["Mode"] = "On";
        Assert.True(IdfValidator.Validate(doc).IsValid);
        record(new { code, recovered = true, choices = definition["Mode"].Choices }, ["IdfObject.check_field_validity", "IdfObject.check_validity",
            "IdfObject.choices", "IdfObject.ensure_validity", "IdfObjectList.check_validity", "IdfObjectList.ensure_validity"]);

        string nativeText = IdfWriter.Write(doc);
        var nativeRoundtrip = IdfParser.Parse(nativeText, schema);
        var pythonRoundtrip = IdfParser.Parse(grouped.GetProperty("rendered").GetString()!, schema);
        Assert.Equal(rows.Count, pythonRoundtrip.Count);
        foreach (var item in nativeRoundtrip)
        {
            var other = pythonRoundtrip["Oracle:Object"][item.Name!];
            Assert.Equal(item["Mode"], other["Mode"]);
            Assert.Equal(double.Parse(item["Size"], CultureInfo.InvariantCulture), double.Parse(other["Size"], CultureInfo.InvariantCulture));
        }
        record(new { ordered, after, rendered_size = nativeRoundtrip[0]["Size"] }, ["IdfObject.__str__", "IdfObjectList.__str__"]);
        JsonElement wwr = grouped.GetProperty("wwr");
        Assert.True(wwr.GetProperty("names_preserved").GetBoolean());
        Assert.Equal(JsonValueKind.Null, wwr.GetProperty("result").ValueKind);
        Assert.Equal(wwr.GetProperty("fields_after")[0].GetString(), nativeRoundtrip[0].Name);
        Assert.Null(typeof(IdfObjectCollection).GetMethod("SetWwr"));
        record(new { ordered, after, native_wwr_member = false, upstream_wwr_return = "None" }, ["IdfObjectList.set_wwr"]);
    }

    private static JsonElement Scenario(JsonElement root, string id) => root.GetProperty("scenarios").GetProperty(id).GetProperty("python");

    private static void Same(JsonElement expected, object actual) =>
        Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(expected), JsonSerializer.SerializeToNode(actual)));

    private static void EqualNumbersAndNames(JsonElement expected, object[][] actual)
    {
        Assert.Equal(expected.GetArrayLength(), actual.Length);
        for (int i = 0; i < actual.Length; i++)
        {
            Assert.Equal(expected[i][0].GetString(), actual[i][0]);
            Assert.Equal(expected[i][1].GetDouble(), actual[i][1]);
        }
    }
}
