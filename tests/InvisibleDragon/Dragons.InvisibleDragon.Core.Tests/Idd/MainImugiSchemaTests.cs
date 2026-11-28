using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dragons.InvisibleDragon.Idd;
using Dragons.InvisibleDragon.Idf;
using Dragons.UpstreamTracker;

namespace Dragons.InvisibleDragon.Tests.Idd;

public sealed class MainImugiSchemaTests
{
    [Fact]
    public void ComparesSchemaLookupsReferencesAndCacheWithPython()
    {
        using Stream stream = typeof(MainImugiSchemaTests).Assembly.GetManifestResourceStream("imugi-schema-oracle.json")!;
        using JsonDocument fixture = JsonDocument.Parse(stream);
        stream.Position = 0;
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        JsonElement root = fixture.RootElement;
        var observations = new Dictionary<string, object?>(StringComparer.Ordinal);
        string temporary = Path.Combine(Path.GetTempPath(), "dragons-idd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            string path = Path.Combine(temporary, "input.idd");
            File.WriteAllText(path, root.GetProperty("idd").GetString(), new UTF8Encoding(false));
            var schema = IddParser.ParseFile(path);
            string[] names = schema.Objects.Select(o => o.Name).ToArray();
            var version = Version.Parse(schema.Version);
            int[] components = [version.Major, version.Minor, version.Build];
            Same(root.GetProperty("version"), components);
            Same(root.GetProperty("names"), names);
            var required = schema.Objects.Where(o => o.IsRequired).Select(o => o.Name).ToArray();
            Same(root.GetProperty("required_objects"), required);
            var references = schema.Objects.SelectMany(o => o.Fields.SelectMany(f =>
                f.References.Select(reference => (reference, entry: new { @object = o.Name, field = f.Name }))))
                .GroupBy(e => e.reference).ToDictionary(g => g.Key, g => g.Select(e => e.entry));
            var classReferences = schema.Objects.SelectMany(o => o.Fields.SelectMany(f =>
                f.ReferenceClassNames.Select(reference => (reference, o.Name))))
                .GroupBy(e => e.reference).ToDictionary(g => g.Key, g => g.Select(e => e.Name));
            Same(root.GetProperty("reference_map_obj"), references);
            Same(root.GetProperty("reference_map_cls"), classReferences);
            var reverse = schema.Objects.SelectMany(o => o.Fields
                .Where(f => f.ObjectLists.Contains("ControlNames", StringComparer.Ordinal))
                .Select(f => new { @object = o.Name, field = f.Name })).Single();
            Assert.Equal("Consumer:Example", reverse.@object);
            Assert.Equal("Control", reverse.field);
            JsonElement reverseProperty = root.GetProperty("referenced_map_obj");
            Assert.Equal("AttributeError", reverseProperty.GetProperty("error").GetString());
            observations.Add("IDD.referenced_map_obj", new { python = reverseProperty, native = reverse });
            observations.Add("IDD.reference_map_obj", references);
            observations.Add("IDD.reference_map_cls", classReferences);
            observations.Add("IDD.required_objects", required);
            observations.Add("IDD.version", components);
            observations.Add("IDD.read_idd", new { names, required, components });
            var constructed = new IddSchema(schema.Version, schema.Build, schema.SourceSha256, schema.Objects);
            Assert.Equal(names, constructed.Objects.Select(o => o.Name));
            Assert.Same(schema[0], constructed[names[0]]);
            string duplicateError = Assert.Throws<ArgumentException>(() =>
                new IddSchema(schema.Version, schema.Build, schema.SourceSha256, [schema[0], schema[0]])).GetType().Name;
            JsonElement pythonDuplicate = root.GetProperty("scenarios")
                .GetProperty("imugi-idd-schema-static-core.f-idd-construction-and-maps")
                .GetProperty("python").GetProperty("duplicate_object_resolution");
            Assert.Equal(1, pythonDuplicate.GetProperty("count").GetInt32());
            Assert.True(pythonDuplicate.GetProperty("stored_second_identity").GetBoolean());
            var construction = new { names, components, duplicateError, pythonDuplicate };
            observations.Add("IDD", construction);
            observations.Add("IDD.__init__", construction);

            string cachePath = Path.Combine(temporary, "schema.gz");
            IddSchemaCache.Write(cachePath, schema);
            var first = IddSchemaCache.Read(cachePath, schema.SourceSha256);
            var second = IddSchemaCache.Read(cachePath, schema.SourceSha256);
            string[] restoredNames = first.Objects.Select(o => o.Name).ToArray();
            JsonElement cache = root.GetProperty("cache");
            Same(cache.GetProperty("names"), restoredNames);
            Same(cache.GetProperty("versions"), components);
            Assert.Equal(schema.Version, first.Version);
            Assert.True(cache.GetProperty("same_cached_object").GetBoolean());
            Assert.NotSame(first, second);
            Assert.Throws<InvalidDataException>(() => IddSchemaCache.Read(cachePath, new string('a', 64)));
            var cached = new { restoredNames, components, native_same_instance = ReferenceEquals(first, second) };
            observations.Add("IDD.load", cached);
            observations.Add("IDD.to_pickle", cached);

            var alpha = new IddObjectDefinition("Alpha", "", [new IddFieldDefinition("A1", 0, IddFieldKind.Alpha, "one")]);
            var beta = new IddObjectDefinition("Beta", "", [new IddFieldDefinition("A1", 0, IddFieldKind.Alpha, "two")]);
            var input = new List<IddObjectDefinition> { alpha, beta };
            var indexed = new IddSchema(schema.Version, "", schema.SourceSha256, input);
            input.Clear();
            var keys = indexed.Objects.Select(o => o.Name).ToArray();
            var values = indexed.Objects.Select(o => o.Fields[0].Name).ToArray();
            var items = indexed.Objects.Select(o => new[] { o.Name, o.Fields[0].Name }).ToArray();
            JsonElement index = root.GetProperty("indexed");
            Same(index.GetProperty("keys"), keys);
            Same(index.GetProperty("allowed_keys"), keys);
            Same(index.GetProperty("values_before"), values);
            Same(index.GetProperty("items_before"), items);
            Assert.Same(alpha, indexed["aLpHa"]);
            Assert.Same(beta, indexed[1]);
            Assert.Throws<ArgumentOutOfRangeException>(() => indexed[-1]);
            string[] reads = index.GetProperty("read_values").EnumerateArray().Select(v => v.GetString()!).ToArray();
            Assert.Equal(new[] { indexed[0].Fields[0].Name, indexed[1].Fields[0].Name, indexed.Objects[^1].Fields[0].Name, indexed["aLpHa"].Fields[0].Name }, reads);
            string readOnly = Assert.Throws<NotSupportedException>(() => ((IList<IddObjectDefinition>)indexed.Objects)[0] = beta).GetType().Name;
            Assert.Equal("updated", index.GetProperty("items_after")[0][1].GetString());
            observations.Add("StaticIndexedDict", new { keys, values, readOnly });
            observations.Add("StaticIndexedDict.__init__", new { keys, values, readOnly });
            observations.Add("StaticIndexedDict.__getitem__", new { reads, native_negative_index = "ArgumentOutOfRangeException" });
            observations.Add("StaticIndexedDict.__setitem__", new { readOnly, original = indexed[0].Name });
            observations.Add("StaticIndexedDict.allowed_keys", keys);
            observations.Add("StaticIndexedDict.keys", keys);
            observations.Add("StaticIndexedDict.values", values);
            observations.Add("StaticIndexedDict.items", items);

            var choice = new IddFieldDefinition("A1", 0, IddFieldKind.Alpha, "Mode", dataType: IddDataType.Choice, choices: ["On", "Off"]);
            var sample = new IddObjectDefinition("Sample", "", [choice]);
            var choiceSchema = new IddSchema(schema.Version, "", schema.SourceSha256, [sample]);
            var invalid = new IdfDocument(choiceSchema, [new IdfObject("Sample", ["Maybe"])]);
            string diagnostic = Assert.Single(IdfValidator.Validate(invalid).Diagnostics,
                d => d.Code.EndsWith("_CHOICE", StringComparison.Ordinal)).Code;
            JsonElement errors = root.GetProperty("errors");
            foreach (var pair in new[] { "InvalidFieldValue", "InvalidParentManagement", "VersionIdentificationError" })
            {
                Assert.Equal(pair, errors.GetProperty(pair).GetProperty("type").GetString());
            }
            observations.Add("InvalidFieldValue", new { python = "InvalidFieldValue", native = diagnostic });
            bool removed = invalid.Remove(new IdfObject("Sample", ["On"]));
            Assert.False(removed);
            observations.Add("InvalidParentManagement", new { python = "InvalidParentManagement", native_removed_detached = removed });
            var noVersion = IddParser.Parse("Sample,\n A1; \\field Name\n");
            Assert.Equal("", noVersion.Version);
            observations.Add("VersionIdentificationError", new { python = "VersionIdentificationError", native_version = noVersion.Version });
        }
        finally
        {
            Directory.Delete(temporary, recursive: true);
        }

        Assert.Equal(21, observations.Count);
        foreach (var (name, observation) in observations)
        {
            string hash = root.GetProperty("symbols").GetProperty(name).GetString()!;
            TrustedEvidenceRecorder.Record("imugi-schema-" + name.Replace('.', '-').Replace("_", "").ToLowerInvariant() + "-" + hash[7..15],
                typeof(MainImugiSchemaTests).FullName + "." + nameof(ComparesSchemaLookupsReferencesAndCacheWithPython), "not_applicable",
                new { symbol = name, symbol_hash = hash, fixture_sha256 = fixtureHash, observation });
        }
    }

    private static void Same(JsonElement expected, object actual)
    {
        Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(expected), JsonSerializer.SerializeToNode(actual)),
            $"Python {expected} / native {JsonSerializer.Serialize(actual)}");
    }
}
