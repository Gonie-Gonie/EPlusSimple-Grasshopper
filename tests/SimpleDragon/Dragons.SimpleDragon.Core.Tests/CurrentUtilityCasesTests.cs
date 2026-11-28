using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dragons.BuildingEnergy.Contracts;
using Dragons.UpstreamTracker;

namespace Dragons.SimpleDragon.Tests;

public sealed class CurrentUtilityCasesTests
{
    [Fact]
    public void ComparesCurrentDecoratorsAndGrmTemplate()
    {
        using Stream stream = typeof(CurrentUtilityCasesTests).Assembly.GetManifestResourceStream("CurrentUtilsCases.json")!;
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = 0;
        using JsonDocument fixture = JsonDocument.Parse(stream);
        JsonElement root = fixture.RootElement;
        var execute = typeof(UtilsCoreOracleParityTests).GetMethod("ExecuteCase",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, [typeof(string)], null)!
            .CreateDelegate<Func<string, string[]>>();
        var grouped = new Dictionary<string, List<object>>(StringComparer.Ordinal);
        foreach (JsonElement item in root.GetProperty("cases").EnumerateArray())
        {
            string id = item.GetProperty("id").GetString()!;
            string symbol = item.GetProperty("symbol").GetString()!;
            JsonElement facts = item.GetProperty("python").GetProperty("facts");
            object result;
            if (symbol == "GRJSON_FORMAT")
            {
                OrderedMap<object> first = GrmFormat.CreateInputTemplate();
                var building = Assert.IsType<OrderedMap<object>>(first["building"]);
                if (id == "grjson-format.exact-defaults")
                {
                    Assert.Equal(facts.GetProperty("root_key_order").EnumerateArray().Select(k => k.GetString()), first.Keys);
                    Assert.Equal(facts.GetProperty("building_key_order").EnumerateArray().Select(k => k.GetString()), building.Keys);
                    string serialized = JsonSerializer.Serialize(first);
                    Assert.True(JsonNode.DeepEquals(JsonNode.Parse(facts.GetProperty("snapshot").GetRawText()), JsonNode.Parse(serialized)));
                    result = serialized;
                }
                else if (id == "grjson-format.copy-isolation")
                {
                    var second = Assert.IsType<OrderedMap<object>>(GrmFormat.CreateInputTemplate()["building"]);
                    Assert.NotSame(building, second);
                    Assert.NotSame(building["floors"], second["floors"]);
                    Assert.NotSame(building["vintage"], second["vintage"]);
                    Assert.True(facts.GetProperty("copy_mutation_isolated").GetBoolean());
                    result = new { fresh_building = !ReferenceEquals(building, second) };
                }
                else
                {
                    Assert.Equal("grjson-format.shared-global-mutation", id);
                    Assert.True(facts.GetProperty("mutation_visible").GetBoolean());
                    Assert.True(facts.GetProperty("restored_exactly").GetBoolean());
                    var floors = Assert.IsAssignableFrom<IList<object>>(building["floors"]);
                    Assert.Throws<NotSupportedException>(() => floors.Add(new object()));
                    var vintage = Assert.IsAssignableFrom<IList<int>>(building["vintage"]);
                    Assert.Throws<NotSupportedException>(() => vintage[0] = 2099);
                    Assert.Equal(string.Empty, building["name"]);
                    Assert.Equal("changed", building.SetItem("name", "changed")["name"]);
                    result = new { floors_read_only = floors.IsReadOnly, vintage_read_only = vintage.IsReadOnly };
                }
            }
            else
            {
                string[] native = execute(id);
                Assert.NotEmpty(native);
                if (id == "validate-enum.rejection-surface")
                    Assert.All(facts.GetProperty("observations").EnumerateArray(), e => Assert.Equal("ValueError", e.GetProperty("exception_type").GetString()));
                result = native;
            }
            if (!grouped.TryGetValue(symbol, out List<object>? observations))
            {
                observations = new();
                grouped.Add(symbol, observations);
            }
            observations.Add(new { id, native = result });
        }
        Assert.Equal(4, grouped.Count);
        foreach ((string symbol, List<object> observations) in grouped)
        {
            Assert.Equal(3, observations.Count);
            string hash = root.GetProperty("symbols").GetProperty(symbol).GetString()!;
            TrustedEvidenceRecorder.Record($"current-utils-{symbol.Replace('_', '-').ToLowerInvariant()}-{hash.AsSpan(7, 8)}",
                typeof(CurrentUtilityCasesTests).FullName + "." + nameof(ComparesCurrentDecoratorsAndGrmTemplate), "not_applicable",
                new { upstream_symbol = symbol, upstream_symbol_sha256 = hash, fixture_sha256 = fixtureHash, observations });
        }
    }
}
