using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dragons.UpstreamTracker;

namespace Dragons.SimpleDragon.Tests;

public sealed class ExteriorFloorAverageTests
{
    [Fact]
    public void CalculatesCurrentRegulationAlongsideAnExplicitFloor()
    {
        const string symbol = "GreenRetrofitModel.averaged_exteriorfloor_Uvalue";
        const string symbolHash = "sha256:0aca9657f9cef91998b9db0542eff940af872f3c5f641fce9c746b70c368c711";
        var assembly = typeof(ExteriorFloorAverageTests).Assembly;
        using Stream oracle = assembly.GetManifestResourceStream("exterior-floor-average-oracle.json")!;
        using JsonDocument fixture = JsonDocument.Parse(oracle);
        JsonElement root = fixture.RootElement;
        Assert.Equal(symbol, root.GetProperty("symbol").GetString());
        Assert.Equal(symbolHash, root.GetProperty("symbol_sha256").GetString());
        using Stream grm = assembly.GetManifestResourceStream("exterior-floor-average.grm")!;
        string modelHash = Convert.ToHexString(SHA256.HashData(grm)).ToLowerInvariant();
        Assert.Equal(root.GetProperty("grm_sha256").GetString(), modelHash);
        grm.Position = 0;
        JsonNode baseline = JsonNode.Parse(grm)!;

        var observations = new List<object>();
        foreach (JsonElement item in root.GetProperty("cases").EnumerateArray())
        {
            string kind = item.GetProperty("west_construction").GetString()!;
            JsonNode input = baseline.DeepClone();
            var surfaces = input["building"]!["floors"]!.AsArray()
                .SelectMany(floor => floor!["zones"]!.AsArray())
                .SelectMany(zone => zone!["surfaces"]!.AsArray())
                .ToDictionary(surface => (string)surface!["id"]!, StringComparer.Ordinal);
            JsonNode west = surfaces[root.GetProperty("west_floor_id").GetString()!]!;
            west["area"] = item.GetProperty("west_area").GetDouble();
            if (kind != "explicit")
            {
                west["construction_id"] = "@" + kind;
            }
            GreenRetrofitModel model = GrmReader.Read(input.ToJsonString()).RequireModel();
            Assert.Equal(2, model.ExteriorFloors.Count);
            double average = model.AverageExteriorFloorUValue;
            double expected = item.GetProperty("weighted_u").GetDouble();
            Assert.Equal(expected, average, 12);
            JsonElement property = item.GetProperty("public_property");
            if (kind == "current_regulation")
            {
                Assert.Equal("AttributeError", property.GetProperty("error").GetString());
                Assert.Equal("'CurrentConstruction' object has no attribute 'get_U'", property.GetProperty("message").GetString());
            }
            else
            {
                Assert.Equal(property.GetProperty("value").GetDouble(), average, 12);
            }
            observations.Add(new
            {
                construction = kind,
                native_nanowatts_per_m2_k = (long)Math.Round(average * 1e9, MidpointRounding.AwayFromZero),
                upstream = kind == "current_regulation" ? "AttributeError" : "value",
            });
        }
        Assert.Equal(3, observations.Count);
        oracle.Position = 0;
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(oracle)).ToLowerInvariant();
        TrustedEvidenceRecorder.Record(
            "epsimple-exterior-floor-average-0aca9657",
            typeof(ExteriorFloorAverageTests).FullName + "." + nameof(CalculatesCurrentRegulationAlongsideAnExplicitFloor),
            "not_applicable",
            new { upstream_symbol = symbol, upstream_symbol_sha256 = symbolHash, fixture_sha256 = fixtureHash, observations });
    }
}
