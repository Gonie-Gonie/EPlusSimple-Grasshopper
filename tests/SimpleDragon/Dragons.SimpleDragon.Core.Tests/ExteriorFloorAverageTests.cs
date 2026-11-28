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
        const string symbolHash = "sha256:03f9a2cfec27328c82f950d2969bc3d990e88407f02a36190257427891ab359b";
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
            double upstream = item.GetProperty("public_property").GetProperty("value").GetDouble();
            Assert.Equal(expected, upstream, 12);
            Assert.Equal(upstream, average, 12);
            observations.Add(new
            {
                construction = kind,
                native_nanowatts_per_m2_k = (long)Math.Round(average * 1e9, MidpointRounding.AwayFromZero),
                upstream_nanowatts_per_m2_k = (long)Math.Round(upstream * 1e9, MidpointRounding.AwayFromZero),
            });
        }
        Assert.Equal(3, observations.Count);
        oracle.Position = 0;
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(oracle)).ToLowerInvariant();
        TrustedEvidenceRecorder.Record(
            "epsimple-exterior-floor-average-03f9a2cf",
            typeof(ExteriorFloorAverageTests).FullName + "." + nameof(CalculatesCurrentRegulationAlongsideAnExplicitFloor),
            "not_applicable",
            new { upstream_symbol = symbol, upstream_symbol_sha256 = symbolHash, fixture_sha256 = fixtureHash, observations });
    }
}
