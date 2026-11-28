using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dragons.SimpleDragon.Internal;
using Dragons.UpstreamTracker;

namespace Dragons.SimpleDragon.Tests;

public sealed class MainHvacResourceTests
{
    [Fact]
    public void ReadsCurrentSupplyVentilationAndRenewableResourceBoundaries()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "upstream", "main.lock.json")))
        {
            root = root.Parent;
        }
        string fixtures = Path.Combine(root!.FullName, "fixtures");
        byte[] bytes = File.ReadAllBytes(Path.Combine(fixtures, "reference", "python-0.8.2", "hvac-resources-oracle.json"));
        string hash = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        using JsonDocument corpus = JsonDocument.Parse(bytes);
        JsonNode template = JsonNode.Parse(File.ReadAllText(Path.Combine(fixtures, "simple-dragon", "0.8.2", "grm", "ASHRAE 140 modified.grm")))!;
        foreach (JsonProperty src in corpus.RootElement.GetProperty("source_resources").EnumerateObject())
        {
            Add(template, "source_systems", src.Name, src.Value);
        }

        var observations = new Dictionary<string, List<object>>(StringComparer.Ordinal);
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        void Observe(string symbol, object result)
        {
            if (!observations.TryGetValue(symbol, out var rows)) observations[symbol] = rows = new();
            rows.Add(result);
        }
        foreach (JsonProperty sym in corpus.RootElement.GetProperty("base_symbols").EnumerateObject())
            hashes.Add(sym.Name, sym.Value.GetString()!);
        foreach (JsonElement group in corpus.RootElement.GetProperty("groups").EnumerateArray())
        {
            string family = group.GetProperty("class").GetString()!;
            string section = group.GetProperty("group").GetString()!;
            string tag = group.GetProperty("tag").GetString()!;
            foreach (JsonProperty sym in group.GetProperty("symbols").EnumerateObject())
                hashes.Add(sym.Name, sym.Value.GetString()!);
            foreach (JsonElement probe in group.GetProperty("cases").EnumerateArray())
            {
                JsonNode document = template.DeepClone();
                JsonElement input = probe.GetProperty("input");
                string id = input.GetProperty("id").GetString()!;
                string label = probe.GetProperty("case").GetString()!;
                Add(document, section, tag, input);
                GrmReadResult read = GrmReader.Read(document.ToJsonString());
                bool accepted = read.Success;
                Assert.True(accepted == probe.GetProperty("accepted").GetBoolean(), family + "/" + label +
                    " acceptance: " + string.Join("; ", read.Diagnostics.Select(d => d.Code + " " + d.Message)));
                if (!accepted)
                {
                    Assert.NotEmpty(read.Diagnostics);
                    Observe(family + ".from_json", new { label, accepted });
                    continue;
                }
                var state = ReadResource(read.RequireModel(), section, tag, id);
                JsonObject expected = JsonNode.Parse(probe.GetProperty("state").GetRawText())!.AsObject();
                Assert.True(JsonNode.DeepEquals(expected, JsonSerializer.SerializeToNode(state)),
                    family + "/" + label + " expected " + expected.ToJsonString() + ", native " + JsonSerializer.Serialize(state));
                Observe(family + ".from_json", new { label, accepted, state });
                foreach (var (field, value) in state)
                {
                    string symbol = family + "." + field;
                    if (hashes.ContainsKey(symbol)) Observe(symbol, new { label, value });
                    if (section == "supply_systems" && family != "RadiantFloor" && field is "heatable" or "coolable")
                        Observe("SupplySystem." + field, new { tag, label, value });
                }
            }
        }

        Assert.Equal(hashes.Count, observations.Count);
        foreach (var (symbol, sourceHash) in hashes)
        {
            string token = symbol.Replace('.', '-').Replace('_', '-').ToLowerInvariant();
            TrustedEvidenceRecorder.Record($"epsimple-hvac-resource-{token}-{sourceHash[7..15]}",
                typeof(MainHvacResourceTests).FullName + "." + nameof(ReadsCurrentSupplyVentilationAndRenewableResourceBoundaries),
                "not_applicable", new { upstream_symbol = symbol, upstream_symbol_sha256 = sourceHash,
                    fixture_sha256 = hash, observations = observations[symbol] });
        }
    }

    private static void Add(JsonNode document, string group, string tag, JsonElement input)
    {
        JsonObject resources = document["resources"]![group]!.AsObject();
        if (resources[tag] is null) resources[tag] = new JsonArray();
        resources[tag]!.AsArray().Add(JsonNode.Parse(input.GetRawText()));
    }

    private static Dictionary<string, object?> ReadResource(GreenRetrofitModel model, string group, string tag, string id)
    {
        if (group == "supply_systems")
        {
            SupplySystem supply = Assert.Single(model.SupplySystems, item => item.Id.Value == id);
            Assert.Equal(GrmVocabulary.ParseSupplySystemType(tag), supply.Type);
            if (supply.SourceSystemId is null) Assert.Null(supply.SourceSystem);
            else Assert.Same(Assert.Single(model.SourceSystems, item => item.Id.Value == supply.SourceSystemId), supply.SourceSystem);
            var state = new Dictionary<string, object?> { ["name"] = supply.Name, ["ID"] = supply.Id.Value,
                ["source"] = supply.SourceSystem?.Id.Value, ["heatable"] = supply.Heatable, ["coolable"] = supply.Coolable };
            if (tag is "radiator" or "electric_radiator") state.Add("capacity", supply.HeatingCapacity);
            return state;
        }
        if (group == "ventilation_systems")
        {
            VentilationSystem vent = Assert.Single(model.VentilationSystems, item => item.Id.Value == id);
            return new() { ["name"] = vent.Name, ["ID"] = vent.Id.Value, ["airflow_rate"] = vent.DeclaredAirflowRate,
                ["heating_efficiency"] = vent.HeatingEfficiency, ["cooling_efficiency"] = vent.CoolingEfficiency };
        }
        if (tag == "photovoltaic_panel")
        {
            PhotovoltaicSystem pv = Assert.Single(model.PhotovoltaicSystems, item => item.Id.Value == id);
            return new() { ["name"] = pv.Name, ["ID"] = pv.Id.Value, ["area"] = pv.Area, ["efficiency"] = pv.Efficiency,
                ["azimuth"] = pv.Azimuth, ["tilt"] = pv.Tilt };
        }
        Assert.Equal("wind_turbine", tag);
        WindTurbineSystem wind = Assert.Single(model.WindTurbines, item => item.Id.Value == id);
        return new() { ["name"] = wind.Name, ["ID"] = wind.Id.Value, ["capacity"] = wind.Capacity, ["type"] = wind.Type };
    }
}
