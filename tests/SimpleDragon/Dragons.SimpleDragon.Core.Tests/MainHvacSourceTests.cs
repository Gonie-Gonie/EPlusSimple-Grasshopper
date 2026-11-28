using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dragons.SimpleDragon.Internal;
using Dragons.UpstreamTracker;

namespace Dragons.SimpleDragon.Tests;

public sealed class MainHvacSourceTests
{
    [Fact]
    public void ReadsPinnedSourceFieldsAndValidatesTheirBoundaries()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "upstream", "main.lock.json")))
        {
            root = root.Parent;
        }

        string fixtures = Path.Combine(root!.FullName, "fixtures");
        byte[] bytes = File.ReadAllBytes(Path.Combine(fixtures, "reference", "python-0.8.2", "hvac-sources-oracle.json"));
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        using JsonDocument corpus = JsonDocument.Parse(bytes);
        string original = File.ReadAllText(Path.Combine(fixtures, "simple-dragon", "0.8.2", "grm", "ASHRAE 140 modified.grm"));
        foreach (JsonElement group in corpus.RootElement.GetProperty("groups").EnumerateArray())
        {
            string family = group.GetProperty("class").GetString()!;
            string tag = group.GetProperty("type").GetString()!;
            string[] attrs = group.GetProperty("attributes").EnumerateArray().Select(x => x.GetString()!).Append("ID").ToArray();
            var states = attrs.ToDictionary(name => name, _ => new List<object>(), StringComparer.Ordinal);
            var complete = new List<object>();
            foreach (JsonElement probe in group.GetProperty("cases").EnumerateArray())
            {
                string id = probe.GetProperty("case").GetString()!;
                JsonNode input = JsonNode.Parse(probe.GetProperty("input").GetRawText())!;
                JsonNode model = JsonNode.Parse(original)!;
                JsonObject resources = model["resources"]!["source_systems"]!.AsObject();
                if (resources[tag] is null) resources[tag] = new JsonArray();
                resources[tag]!.AsArray().Add(input);
                GrmReadResult read = GrmReader.Read(model.ToJsonString());
                bool expected = probe.GetProperty("accepted").GetBoolean();
                Assert.True(expected == read.Success, $"{family}/{id}: Python accepted={expected}, native={read.Success}: " +
                    string.Join(", ", read.Diagnostics.Select(d => d.Code + " " + d.Message)));
                if (!expected)
                {
                    complete.Add(new { id, accepted = false });
                    continue;
                }
                SourceSystem source = Assert.Single(read.RequireModel().SourceSystems,
                    s => s.Id.Value == input["id"]!.GetValue<string>());
                Assert.Equal(tag, GrmVocabulary.ToGrm(source.Type));
                var native = new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = source.Name };
                foreach (string attr in attrs)
                {
                    object? value = attr switch
                    {
                        "ID" => source.Id.Value,
                        "fuel" or "boiler_fuel" => GrmVocabulary.ToGrm(source.FuelType!.Value),
                        "heating_cop" => source.HeatingCop,
                        "cooling_cop" or "cop" => source.CoolingCop,
                        "heating_capacity" => source.HeatingCapacity,
                        "cooling_capacity" => source.CoolingCapacity,
                        "capacity" when tag == "boiler" || tag == "steam_boiler" => source.HeatingCapacity,
                        "capacity" => source.CoolingCapacity,
                        "efficiency" => source.Efficiency,
                        "boiler_efficiency" => source.BoilerEfficiency,
                        "compressor_type" => GrmVocabulary.ToGrm(source.CompressorType!.Value),
                        "coolingtower_type" => GrmVocabulary.ToGrm(source.CoolingTowerType!.Value),
                        "coolingtower_control" => GrmVocabulary.ToGrm(source.CoolingTowerControl!.Value),
                        "coolingtower_capacity" => source.CoolingTowerCapacity,
                        _ => throw new InvalidDataException(attr),
                    };
                    native[attr] = value;
                    states[attr].Add(new { id, value });
                }
                JsonElement expectedState = probe.GetProperty("state");
                Assert.Equal(expectedState.EnumerateObject().Count(), native.Count);
                foreach (JsonProperty item in expectedState.EnumerateObject())
                {
                    if (item.Value.ValueKind == JsonValueKind.Number)
                        Assert.Equal(item.Value.GetDouble(), Assert.IsType<double>(native[item.Name]));
                    else if (item.Value.ValueKind == JsonValueKind.Null)
                        Assert.Null(native[item.Name]);
                    else
                        Assert.Equal(item.Value.GetString(), Assert.IsType<string>(native[item.Name]));
                }
                complete.Add(new { id, accepted = true, state = native });
            }

            JsonElement symbols = group.GetProperty("symbols");
            foreach (var (attr, rows) in states)
            {
                Record(family + "." + attr, symbols, rows, fixtureHash);
            }
            Record(family + ".from_json", symbols, complete, fixtureHash);
            JsonElement support = group.GetProperty("supported");
            if (support.ValueKind == JsonValueKind.Object)
            {
                var type = GrmVocabulary.ParseSourceSystemType(tag);
                string[] allowed = Enum.GetValues<FuelType>().Where(fuel => SourceSystem.SupportsFuel(type, fuel))
                    .Select(GrmVocabulary.ToGrm).ToArray();
                Assert.Equal(support.GetProperty("values").EnumerateArray().Select(item => item.GetString()), allowed);
                Record(support.GetProperty("symbol").GetString()!, symbols, allowed, fixtureHash);
            }
        }
    }

    private static void Record(string symbol, JsonElement symbols, object observations, string fixtureHash)
    {
        string hash = symbols.GetProperty(symbol).GetString()!;
        string token = symbol.Replace('.', '-').Replace('_', '-').ToLowerInvariant();
        TrustedEvidenceRecorder.Record($"epsimple-hvac-source-{token}-{hash[7..15]}",
            typeof(MainHvacSourceTests).FullName + "." + nameof(ReadsPinnedSourceFieldsAndValidatesTheirBoundaries),
            "not_applicable", new { upstream_symbol = symbol, upstream_symbol_sha256 = hash,
                fixture_sha256 = fixtureHash, observations });
    }
}
