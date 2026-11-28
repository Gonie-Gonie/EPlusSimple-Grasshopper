using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dragons.BuildingEnergy.Contracts;
using Dragons.InvisibleDragon.Hvac;
using Dragons.InvisibleDragon.Idd;
using Dragons.InvisibleDragon.Idf;
using Dragons.InvisibleDragon.Model;
using Dragons.InvisibleDragon.Profile;
using Dragons.InvisibleDragon.Shape;
using Dragons.UpstreamTracker;

namespace Dragons.InvisibleDragon.Tests.Idd;

public sealed class MainIdragonCapacityTests
{
    [Fact]
    public void ComparesTenSchemaCapacitiesPersistenceAndEquipmentAssembly()
    {
        var assembly = typeof(MainIdragonCapacityTests).Assembly;
        using Stream stream = assembly.GetManifestResourceStream("idragon-capacity-oracle.json")!;
        using JsonDocument fixture = JsonDocument.Parse(stream);
        stream.Position = 0;
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        JsonElement root = fixture.RootElement;
        using Stream packed = assembly.GetManifestResourceStream("idragon-capacity-profile.idd.gz")!;
        using var gzip = new GZipStream(packed, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        string source = reader.ReadToEnd();
        IddSchema schema = IddParser.Parse(source);
        Assert.Equal(root.GetProperty("excerpt_sha256").GetString(), schema.SourceSha256);
        Assert.Equal(IddCapacityProfile.HotfixRevision, root.GetProperty("revision").GetString());
        JsonElement state = root.GetProperty("installation");
        Assert.True(state.GetProperty("fresh").GetBoolean());
        Assert.True(state.GetProperty("repeat_same").GetBoolean());
        Assert.True(state.GetProperty("same_profile").GetBoolean());
        Assert.True(state.GetProperty("unchanged_after_rejection").GetBoolean());
        Assert.True(state.GetProperty("active_after_load").GetBoolean());
        foreach (string key in new[] { "fixed", "negative", "unknown", "stale", "reject_unmarked" })
        {
            Assert.Equal("CapacityError", state.GetProperty(key).GetString());
        }
        Assert.Equal("FileExistsError", state.GetProperty("refuse_overwrite").GetString());
        string working = Path.Combine(Path.GetTempPath(), "idragon-capacity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(working);
        try
        {
            string idd = Path.Combine(working, "excerpt.idd");
            string cache = Path.Combine(working, "schema.iddcache");
            File.WriteAllText(idd, source, new UTF8Encoding(false));
            Assert.Equal(schema.SourceSha256, IddCapacityProfile.Install(idd, cache).SourceSha256);
            byte[] first = File.ReadAllBytes(cache);
            Assert.Throws<IOException>(() => IddCapacityProfile.Install(idd, cache));
            Assert.Equal(first, File.ReadAllBytes(cache));
            Assert.Equal(schema.SourceSha256, IddSchemaCache.Read(cache, schema.SourceSha256).SourceSha256);
            Assert.Empty(Directory.GetFiles(working, "*.tmp"));
        }
        finally
        {
            Directory.Delete(working, recursive: true);
        }
        using var archive = new MemoryStream();
        IddSchemaCache.Write(archive, schema, leaveOpen: true);
        archive.Position = 0;
        IddSchema restored = IddSchemaCache.Read(archive, schema.SourceSha256, leaveOpen: true);
        archive.Position = 0;
        Assert.Throws<InvalidDataException>(() => IddSchemaCache.Read(archive, new string('1', 64), leaveOpen: true));
        Assert.Equal(schema.SourceSha256, restored.SourceSha256);
        var observations = new List<object>();
        foreach (JsonElement entry in root.GetProperty("capacities").EnumerateArray())
        {
            string name = entry.GetProperty("object").GetString()!;
            int cap = entry.GetProperty("maximum").GetInt32();
            Assert.Equal(IddCapacityProfile.DefaultCapacities[name], cap);
            Assert.Equal(cap, state.GetProperty("restored").GetProperty(name).GetInt32());
            int start = entry.GetProperty("start").GetInt32();
            int width = entry.GetProperty("width").GetInt32();
            Assert.Equal(cap, entry.GetProperty("capacity_groups").GetInt32());
            Assert.Equal(start + cap * width, entry.GetProperty("fields").GetInt32());
            var definition = restored[name];
            Assert.Equal(start, definition.ExtensibleStartIndex);
            Assert.Equal(width, definition.ExtensibleGroupSize);
            for (int j = 0; j < width; j++)
            {
                Assert.Equal(entry.GetProperty("first")[j].GetString(), definition.ResolveField(start + j)!.Name);
                Assert.NotNull(definition.ResolveField(start + cap * width + j));
                Assert.Equal(schema[name].ResolveField(start + j)!.Kind, restored[name].ResolveField(start + cap * width + j)!.Kind);
            }
            // Include the first group above the upstream default, plus every existing slot.
            int length = start + (cap + 1) * width;
            string[] data = Enumerable.Range(0, length).Select(i => (i + 1).ToString(CultureInfo.InvariantCulture)).ToArray();
            var document = new IdfDocument(restored, [new IdfObject(name, data, definition)]);
            string serialized = IdfWriter.Write(document);
            var parsed = Assert.Single(IdfParser.Parse(serialized, restored)[name]);
            Assert.Equal(data, parsed.Fields.Select(f => f.Value));
            observations.Add(new { name, start, width, cap, fields = parsed.Count, last = parsed[^1] });
        }
        Assert.Equal(10, observations.Count);
        Assert.Equal(10, IddCapacityProfile.DefaultCapacities.Count);
        Assert.False(schema.TryGetObject("NotInTheSchema", out _));
        Assert.Null(schema["Version"].ResolveField(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => schema["BranchList"].ResolveField(-1));
        Assert.Equal(schema.SourceSha256, IddParser.Parse(source).SourceSha256);

        JsonElement appenders = root.GetProperty("appenders");
        int count = appenders.GetProperty("full").GetInt32();
        var systems = Enumerable.Range(1, count + 1).Select(i => new ElectricRadiator(new EntityId("UNIT-" + i),
            "Unit " + i.ToString(CultureInfo.InvariantCulture))).ToArray();
        var profile = new Dragons.InvisibleDragon.Profile.Profile(new EntityId("PROFILE"), "Standard",
            heatingSetpoint: Schedule.Constant("Heat", 20, ScheduleType.Temperature),
            hvacAvailability: Schedule.Constant("Available", 1, ScheduleType.OnOff));
        var zone = new Zone(new EntityId("ZONE"), "Test zone", [TestDomainFactory.Surface("FLOOR", "Floor")], profile);
        var model = new EnergyModel("Equipment growth", [zone], [new ZoneHvacAssignment(zone.Id, new SupplyGroup(systems))]);
        IdfObject equipment = Assert.Single(model.ToIdfDocument()["ZoneHVAC:EquipmentList"]);
        for (int i = 0; i < systems.Length; i++)
        {
            Assert.Equal(systems[i].ObjectNameFor(zone), equipment[2 + i * 6 + 1]);
            Assert.Equal((i + 1).ToString(CultureInfo.InvariantCulture), equipment[2 + i * 6 + 2]);
        }
        foreach (JsonProperty item in appenders.GetProperty("positions").EnumerateObject())
        {
            Assert.Equal(item.Name, systems[item.Value.GetInt32() - 1].Name);
        }
        Assert.Equal("ValueError", appenders.GetProperty("missing").GetString());
        Assert.Equal("CapacityError", appenders.GetProperty("full_branch").GetString());
        Assert.True(appenders.GetProperty("unchanged").GetBoolean());
        Assert.Equal(IddCapacityProfile.DefaultCapacities["BranchList"], appenders.GetProperty("branch_count").GetInt32());
        var facts = new Dictionary<string, object>
        {
            ["HOTFIX_REVISION"] = IddCapacityProfile.HotfixRevision, ["DEFAULT_CAPACITIES"] = IddCapacityProfile.DefaultCapacities,
            ["install"] = observations, ["ensure_installed"] = new { schema.SourceSha256, observations },
            ["load_saved"] = new { restored = restored.SourceSha256, rejected_wrong_source = true, observations },
            ["CapacityError"] = new { fixed_version = schema["Version"].ResolveField(1) is null, observations },
            ["patch_appenders"] = new { systems = systems.Length, first = equipment[3], last = equipment[3 + count * 6], observations },
        };
        const string path = "src/idragon/idd_capacity_hotfix.py";
        foreach (JsonProperty symbol in root.GetProperty("symbols").GetProperty(path).EnumerateObject())
        {
            string hash = symbol.Value.GetString()!;
            TrustedEvidenceRecorder.Record("idragon-capacity-" + symbol.Name.Replace("_", "").ToLowerInvariant() + "-" + hash[7..15],
                typeof(MainIdragonCapacityTests).FullName + "." + nameof(ComparesTenSchemaCapacitiesPersistenceAndEquipmentAssembly),
                "not_applicable", new { path, symbol = symbol.Name, symbol_hash = hash, fixture_sha256 = fixtureHash, actual = facts[symbol.Name] });
        }
    }
}
