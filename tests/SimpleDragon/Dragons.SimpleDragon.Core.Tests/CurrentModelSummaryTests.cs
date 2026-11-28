using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dragons.UpstreamTracker;

namespace Dragons.SimpleDragon.Tests;

public sealed class CurrentModelSummaryTests
{
    [Fact]
    public void ReadsCurrentModelAndZoneProjections()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "upstream", "main.lock.json")))
            root = root.Parent;
        Assert.NotNull(root);
        string repository = root.FullName;
        using JsonDocument oracle = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(repository,
            "fixtures", "reference", "python-" + PackageInfo.Compatibility.UpstreamVersion, "model-summaries.json")));
        string commit = oracle.RootElement.GetProperty("upstream_commit").GetString()!;
        Assert.Equal(PackageInfo.Compatibility.UpstreamCommit, commit);
        var observations = new Dictionary<string, List<object>>(StringComparer.Ordinal);
        string grm = "";
        foreach (JsonElement item in oracle.RootElement.GetProperty("models").EnumerateArray())
        {
            grm = item.GetProperty("grm").GetString()!;
            string file = Path.Combine(repository, grm);
            Assert.Equal(item.GetProperty("sha256").GetString(), Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant());
            GreenRetrofitModel model = GrmReader.ReadFile(file).RequireModel();
            WeatherSelection weather = Assert.IsType<WeatherSelection>(model.Weather);
            JsonElement summary = item.GetProperty("summary");
            foreach ((string prop, double value) in new Dictionary<string, double>
            {
                ["area"] = model.Area, ["averaged_exteriorwall_Uvalue"] = model.AverageExteriorWallUValue,
                ["averaged_exteriorroof_Uvalue"] = model.AverageExteriorRoofUValue, ["averaged_window_Uvalue"] = model.AverageWindowUValue,
                ["averaged_lightdensity"] = model.AverageLightDensity, ["averaged_infiltration"] = model.AverageInfiltration,
                ["north_axis"] = model.NorthAxis,
            })
            {
                double python = summary.GetProperty(prop).GetDouble();
                Assert.Equal(python, value, 10);
                Observe("GreenRetrofitModel." + prop, new { grm, python, native = value });
            }
            foreach ((string prop, string value) in new Dictionary<string, string>
            {
                ["current_climate"] = weather.CurrentClimateRegion, ["vintage_climate"] = weather.ClimateRegion,
                ["terrain"] = weather.Terrain, ["weather"] = weather.WeatherLocation, ["weather_filepath"] = weather.EpwFileName,
                ["address"] = model.Address, ["vintage"] = model.Vintage.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            })
            {
                Assert.Equal(summary.GetProperty(prop).GetString(), value);
                Observe("GreenRetrofitModel." + prop, new { grm, value });
            }
            foreach ((string prop, IEnumerable<string> ids) in new Dictionary<string, IEnumerable<string>>
            {
                ["exteriorfloors"] = model.ExteriorFloors.Select(x => x.Id.Value),
                ["exteriorwalls"] = model.ExteriorWalls.Select(x => x.Id.Value),
                ["exteriorroofs"] = model.ExteriorRoofs.Select(x => x.Id.Value),
                ["exteriorwindows"] = model.ExteriorWindows.Select(x => x.Id.Value),
                ["conditioned_zones"] = model.ConditionedZones.Select(x => x.Id.Value),
                ["unconditioned_zones"] = model.UnconditionedZones.Select(x => x.Id.Value),
            })
            {
                string[] values = ids.ToArray();
                Assert.Equal(item.GetProperty("projections").GetProperty(prop).EnumerateArray().Select(x => x.GetString()), values);
                Observe("GreenRetrofitModel." + prop, new { grm, values });
            }
            JsonElement zones = item.GetProperty("zones");
            Assert.Equal(zones.EnumerateObject().Count(), model.Zones.Count);
            foreach (Zone zone in model.Zones)
            {
                string id = zone.Id.Value;
                JsonElement expected = zones.GetProperty(id);
                Assert.Equal(expected.GetProperty("is_conditioned").GetBoolean(), zone.IsConditioned);
                Assert.Equal(expected.GetProperty("get_area").GetDouble(), zone.GetArea(model), 10);
                Observe("Zone.is_conditioned", new { grm, id, value = zone.IsConditioned });
                Observe("Zone.get_area", new { grm, id, value = zone.GetArea(model) });
            }
        }
        foreach (JsonElement item in oracle.RootElement.GetProperty("addresses").EnumerateArray())
        {
            string address = item.GetProperty("address").GetString()!;
            JsonObject source = JsonNode.Parse(File.ReadAllText(Path.Combine(repository, grm)))!.AsObject();
            source["building"]!["address"] = address;
            source["building"]!["vintage"] = new JsonArray(2018, 1, 1);
            GrmReadResult read = GrmReader.Read(source.ToJsonString());
            JsonElement expected = item.GetProperty("expected");
            if (expected.ValueKind == JsonValueKind.Null)
            {
                Assert.False(read.Success);
                Assert.Contains(read.Diagnostics, d => d.Code == "SD.WEATHER.ADDRESS_NOT_FOUND");
                Observe("address_to_weather", new { address, accepted = false });
            }
            else
            {
                WeatherSelection weather = Assert.IsType<WeatherSelection>(read.RequireModel().Weather);
                string[] values = { weather.Terrain, weather.ClimateRegion, weather.CurrentClimateRegion, weather.WeatherLocation, weather.EpwFileName };
                Assert.Equal(expected.EnumerateArray().Select(x => x.GetString()), values);
                Observe("address_to_weather", new { address, accepted = true, values });
                foreach (string property in new[] { "address", "terrain", "weather", "weather_filepath", "vintage_climate", "current_climate" })
                    Observe("GreenRetrofitModel." + property, new { address, values });
            }
        }
        string legacyPath = Path.Combine(repository, "fixtures", "simple-dragon", "grm", "ASHRAE 140 modified.grm");
        JsonObject legacy = JsonNode.Parse(File.ReadAllText(legacyPath))!.AsObject();
        string legacyStation = GrmReader.Read(legacy.ToJsonString()).RequireModel().Weather!.WeatherLocation;
        legacy["building"]!["address"] = legacy["building"]!["address"]!.GetValue<string>() + " ";
        Assert.Equal(legacyStation, GrmReader.Read(legacy.ToJsonString()).RequireModel().Weather!.WeatherLocation);

        JsonElement conditioning = oracle.RootElement.GetProperty("conditioning");
        string mixedPath = conditioning.GetProperty("grm").GetString()!;
        JsonObject mixedInput = JsonNode.Parse(File.ReadAllText(Path.Combine(repository, mixedPath)))!.AsObject();
        string unassigned = conditioning.GetProperty("unassigned").GetString()!;
        JsonNode mixedZone = mixedInput["building"]!["floors"]!.AsArray()
            .SelectMany(f => f!["zones"]!.AsArray()).Single(z => z!["id"]!.GetValue<string>() == unassigned)!;
        mixedZone["supply_system_ids"] = new JsonArray();
        GreenRetrofitModel mixed = GrmReader.Read(mixedInput.ToJsonString()).RequireModel();
        string[] heated = mixed.ConditionedZones.Select(z => z.Id.Value).ToArray();
        string[] unheated = mixed.UnconditionedZones.Select(z => z.Id.Value).ToArray();
        Assert.Equal(conditioning.GetProperty("heated").EnumerateArray().Select(x => x.GetString()), heated);
        Assert.Equal(conditioning.GetProperty("unheated").EnumerateArray().Select(x => x.GetString()), unheated);
        Assert.False(mixed.Zones.Single(z => z.Id.Value == unassigned).IsConditioned);
        Observe("GreenRetrofitModel.conditioned_zones", new { grm = mixedPath, heated });
        Observe("GreenRetrofitModel.unconditioned_zones", new { grm = mixedPath, unheated });
        Observe("Zone.is_conditioned", new { unassigned, value = false });
        foreach (JsonElement item in oracle.RootElement.GetProperty("setters").EnumerateArray())
        {
            string prop = item.GetProperty("property").GetString()!;
            JsonElement input = item.GetProperty("input");
            JsonObject sample = (JsonObject)mixedInput.DeepClone();
            sample["building"]![prop] = JsonNode.Parse(input.GetRawText());
            GrmReadResult actual = GrmReader.Read(sample.ToJsonString());
            Assert.Equal(item.GetProperty("accepted").GetBoolean(), actual.Success);
            Observe("GreenRetrofitModel." + prop, new { input, accepted = actual.Success });
        }
        foreach ((string symbol, List<object> cases) in observations)
        {
            string id = "model-summary-" + symbol.Replace('.', '-').Replace('_', '-').ToLowerInvariant();
            TrustedEvidenceRecorder.Record(id, typeof(CurrentModelSummaryTests).FullName + "." + nameof(ReadsCurrentModelAndZoneProjections),
                "not_applicable", new { commit, symbol, cases });
        }

        void Observe(string symbol, object value)
        {
            if (!observations.TryGetValue(symbol, out List<object>? list))
                observations[symbol] = list = new List<object>();
            list.Add(value);
        }
    }
}
