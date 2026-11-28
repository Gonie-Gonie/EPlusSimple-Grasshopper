using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Dragons.InvisibleDragon.Idf;
using Dragons.InvisibleDragon.Model;
using Dragons.SimpleDragon;
using Dragons.UpstreamTracker;

namespace Dragons.EnergyPlus.Runtime.Tests;

public sealed class MainIdragonModelTests
{
    [Fact]
    public void ComparesAuthoredModelAndDemandSupplyIdfObjects()
    {
        using var fixture = ReadFixture(out string hash);
        var root = fixture.RootElement;
        EnergyModel model = ReadModel(root);
        var observations = new Dictionary<string, object>();
        var blank = new EnergyModel("No zones", []);
        var defaults = root.GetProperty("class");
        Assert.Equal(defaults.GetProperty("default_axis").GetDouble(), blank.NorthAxisDegrees);
        Assert.Equal(defaults.GetProperty("terrain").GetString(), blank.Terrain.ToString());
        Assert.Equal(defaults.GetProperty("zone_count").GetInt32(), blank.Zones.Count);
        Assert.Equal(defaults.GetProperty("pv_count").GetInt32(), blank.PhotovoltaicPanels.Count);
        Assert.Equal(defaults.GetProperty("wind_count").GetInt32(), blank.WindTurbines.Count);
        Assert.Equal(defaults.GetProperty("name").GetString(), model.Name);
        Assert.Equal(defaults.GetProperty("axis").GetDouble(), model.NorthAxisDegrees);
        Assert.Equal(defaults.GetProperty("model_terrain").GetString(), model.Terrain.ToString());
        Assert.True(typeof(EnergyModel).IsSealed);
        Assert.Throws<ArgumentException>(() => new EnergyModel(defaults.GetProperty("blank_name").GetString()!, []));
        var supplied = model.Zones.ToList();
        var copy = new EnergyModel("External list", supplied);
        supplied.RemoveAt(supplied.Count - 1);
        Assert.Equal(supplied.Count, defaults.GetProperty("supplied_count_after_mutation").GetInt32());
        Assert.Equal(model.Zones.Count, copy.Zones.Count);
        var metadata = new { model.Name, model.NorthAxisDegrees, terrain = model.Terrain.ToString(), zones = model.Zones.Count };
        observations.Add("EnergyModel", metadata);
        observations.Add("EnergyModel.__init__", metadata);
        void Labels(string name, IEnumerable<string> actual)
        {
            var expected = root.GetProperty("projections").GetProperty(name).Deserialize<string[]>()!;
            string[] values = actual.ToArray();
            Assert.Equal(expected, values);
            observations.Add("EnergyModel." + name, values);
        }
        Labels("surfaces", model.Surfaces.Select(s => s.Name));
        Labels("used_constructions", model.UsedConstructions.Select(c => c.Name).OrderBy(x => x, StringComparer.Ordinal));
        Labels("used_layers", model.UsedLayers.Select(c => c.Name).OrderBy(x => x, StringComparer.Ordinal));
        Labels("used_profiles", model.UsedProfiles.Select(c => c.Id.Value));
        Labels("conditioned_zones", model.ConditionedZones.Select(z => z.Name));
        Labels("unconditioned_zones", model.UnconditionedZones.Select(z => z.Name));
        var modes = new Dictionary<string, object>();
        foreach (string mode in new[] { "use", "demand" })
        {
            var options = CompilerOptions(mode);
            IdfDocument idf = model.ToIdfDocument(options: options);
            var checkedObjects = new Dictionary<string, object>();
            foreach (JsonProperty type in root.GetProperty("modes").GetProperty(mode).EnumerateObject())
            {
                if (type.Name != "monthly_kwh")
                {
                    checkedObjects.Add(type.Name, CompareRows(type.Value, idf[type.Name]));
                }
            }
            modes.Add(mode, checkedObjects);
        }
        observations.Add("EnergyModel.to_idf", modes);
        observations.Add("EnergyModel.add_supply_system", modes["use"]);
        JsonElement direct = root.GetProperty("direct");
        var document = EnergyModel.CreateDefaultIdfDocument();
        int before = document["Output:Table:Monthly"].Count;
        EnergyModelDemand.AddDemandOutputs(document, []);
        Assert.Equal(direct.GetProperty("empty_delta").GetInt32(), document["Output:Table:Monthly"].Count - before);
        string[] names = model.Zones.Select(z => model.AddDemandSystem(document, z, CompilerOptions("demand"))).ToArray();
        Assert.Equal(direct.GetProperty("names").Deserialize<string[]>(), names);
        EnergyModelDemand.AddDemandOutputs(document, names);
        var meters = CompareRows(direct.GetProperty("meters"), document["Meter:Custom"]);
        int count = document.Count;
        Assert.Contains("already exists", direct.GetProperty("duplicate").GetString(), StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => model.AddDemandSystem(document, model.Zones[0]));
        Assert.Equal(count, document.Count);
        var partial = new EnergyModel(model.Name, model.Zones, model.HvacAssignments.Where(a => a.ZoneId != model.Zones[0].Id));
        var split = direct.GetProperty("partial");
        Assert.Equal(split.GetProperty("conditioned").Deserialize<string[]>(), partial.ConditionedZones.Select(z => z.Name));
        Assert.Equal(split.GetProperty("unconditioned").Deserialize<string[]>(), partial.UnconditionedZones.Select(z => z.Name));
        Assert.Contains("not conditioned", split.GetProperty("rejection").GetString(), StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => partial.AddDemandSystem(document, partial.Zones[0]));
        Assert.Equal(count, document.Count);
        Assert.Contains("1201", direct.GetProperty("too_many").GetString(), StringComparison.Ordinal);
        var large = EnergyModel.CreateDefaultIdfDocument();
        EnergyModelDemand.AddDemandOutputs(large, Enumerable.Range(0, 1201).Select(i => "Equipment " + i.ToString(CultureInfo.InvariantCulture)).ToArray());
        IdfObject last = large["Meter:Custom"][1];
        Assert.Equal(2404, last.Count);
        Assert.Equal("Equipment 1200", last[^2]);
        observations.Add("EnergyModel.add_demand_outputs", new { meters, large = last.Count, lastEquipment = last[^2] });
        observations.Add("EnergyModel.add_demand_system", new { names, meters, confirmedDuplicateAndUnconditionedGuards = count == document.Count });
        Assert.Equal(12, observations.Count);
        foreach (var (name, value) in observations)
        {
            RecordValue(root, hash, name, nameof(ComparesAuthoredModelAndDemandSupplyIdfObjects), value);
        }
    }

    [ModelRuntimeFact]
    public async Task RunsAuthoredUseAndDemandOnPinnedEngine()
    {
        using var fixture = ReadFixture(out string hash);
        var root = fixture.RootElement;
        var model = ReadModel(root);
        string runtimeRoot = FindConfiguredRuntime();
        var resolved = await new RuntimeResolver().ResolveAsync(new EnergyPlusRuntimeResolveOptions
        {
            RuntimeRoot = runtimeRoot, SearchDefaultInstallLocation = false, SearchEnvironmentVariables = false,
        });
        Assert.True(resolved.IsSuccess, resolved.Failure?.Message);
        string weather = Path.Combine(runtimeRoot, "WeatherData", root.GetProperty("weather").GetString()!);
        using var weatherInput = File.OpenRead(weather);
        Assert.Equal(root.GetProperty("weather_sha256").GetString(), Convert.ToHexString(SHA256.HashData(weatherInput)).ToLowerInvariant());
        using var temp = new TestDirectory();
        var observations = new Dictionary<string, object>();
        foreach (string mode in new[] { "use", "demand" })
        {
            var result = await model.RunAsync(resolved.Runtime!, weather, temp.Path, CompilerOptions(mode));
            Assert.True(result.Metadata.RuntimeSucceeded);
            Assert.Equal(0, result.ErrorLog.Summary.SevereCount);
            Assert.Equal(0, result.ErrorLog.Summary.FatalCount);
            Assert.Empty(Directory.EnumerateFiles(temp.Path, "*.idf", SearchOption.AllDirectories));
            var expected = root.GetProperty("modes").GetProperty(mode).GetProperty("monthly_kwh");
            IReadOnlyDictionary<string, IReadOnlyList<double>> values;
            if (mode == "demand")
            {
                var d = result.GetDemandMonthly(model.ConditionedZones.Count);
                values = new Dictionary<string, IReadOnlyList<double>> { ["heating"] = d.Heating, ["cooling"] = d.Cooling };
            }
            else
            {
                values = result.GetMonthlyTable("ElectricityBalanceMonthly",
                    new Dictionary<string, string> { ["purchased"] = "ElectricityPurchased:Facility [kWh]" });
            }
            foreach (var (name, series) in values)
            {
                Assert.Contains(series, value => value > 0);
                double[] python = expected.GetProperty(name).Deserialize<double[]>()!;
                Assert.Equal(12, series.Count);
                for (int month = 0; month < series.Count; month++)
                {
                    Assert.True(Math.Abs(python[month] - series[month]) <= 0.01,
                        $"{mode} {name} month {month + 1}: expected {python[month]}, actual {series[month]}.");
                }
            }
            observations[mode] = values;
        }
        RecordValue(root, hash, "EnergyModel.run", nameof(RunsAuthoredUseAndDemandOnPinnedEngine), observations, "nonzero");
    }

    private static EnergyModelIdfOptions CompilerOptions(string mode) => new()
    {
        CalculateDemand = mode == "demand", UseLegacyRectangularFenestration = true,
        UseLegacySimpleDragonScheduleMetadata = true, UseLegacySimpleDragonDefaultObjectFields = true,
        UseLegacySimpleDragonUsedProfileScheduleSelection = true, UseLegacySimpleDragonHvacTopology = true,
        UseLegacySimpleDragonVentilation = true,
    };

    private static string FindConfiguredRuntime()
    {
        // The tracked-only snapshot shares only the installed runtime path with the verified checkout.
        string? verifiedRuntime = Environment.GetEnvironmentVariable("DRAGONS_EVIDENCE_ENERGYPLUS_ROOT");
        if (!string.IsNullOrWhiteSpace(verifiedRuntime))
        {
            return verifiedRuntime;
        }
        string repository = TestDirectory.FindRepositoryRoot();
        string settings = Path.Combine(repository, ".tools", "state", "local.settings.json");
        if (File.Exists(settings))
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(settings));
            if (document.RootElement.TryGetProperty("energyPlus", out var runtime)
                && runtime.TryGetProperty("status", out var status) && status.GetString() == "ready"
                && runtime.TryGetProperty("root", out var root) && root.GetString() is string ready)
            {
                return ready;
            }
        }
        string? configured = Environment.GetEnvironmentVariable("DRAGONS_ENERGYPLUS_ROOT");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(repository, "resources", "runtime", "manifest.template.json")));
        string version = manifest.RootElement.GetProperty("energyplus_version").GetString()!;
        string build = manifest.RootElement.GetProperty("energyplus_build").GetString()!;
        return Path.Combine(repository, ".tools", "energyplus", version + "-" + build);
    }

    public sealed class ModelRuntimeFactAttribute : FactAttribute
    {
        public ModelRuntimeFactAttribute()
        {
            // The release collector deliberately does not inherit developer integration flags.
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DRAGONS_EVIDENCE_SESSION_NONCE"))
                && Environment.GetEnvironmentVariable("DRAGONS_RUN_ENERGYPLUS_INTEGRATION") != "1")
            {
                Skip = "Enable EnergyPlus integration to run the authored model outside a release collection.";
            }
        }
    }

    private static string[][] CompareRows(JsonElement expected, IEnumerable<IdfObject> source)
    {
        var rows = source.ToArray();
        Assert.Equal(expected.GetArrayLength(), rows.Length);
        for (int i = 0; i < rows.Length; i++)
        {
            var values = rows[i].Fields.Select(f => f.Value).ToArray();
            int populated = Array.FindLastIndex(values, value => value.Length != 0) + 1;
            Assert.Equal(expected[i].GetArrayLength(), populated);
            for (int j = 0; j < populated; j++)
            {
                if (expected[i][j].ValueKind == JsonValueKind.Number)
                {
                    Assert.Equal(expected[i][j].GetDouble(), double.Parse(values[j], CultureInfo.InvariantCulture));
                }
                else
                {
                    Assert.Equal(expected[i][j].GetString() ?? "", values[j], ignoreCase: true);
                }
            }
        }
        return rows.Select(row => row.Fields.Select(f => f.Value).ToArray()).ToArray();
    }

    private static EnergyModel ReadModel(JsonElement root)
    {
        string file = Path.Combine(TestDirectory.FindRepositoryRoot(), root.GetProperty("grm").GetString()!);
        Assert.Equal(root.GetProperty("grm_sha256").GetString(), Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant());
        return GreenRetrofitConverter.Convert(GrmReader.ReadFile(file).RequireModel()).RequireEnergyModel();
    }

    private static JsonDocument ReadFixture(out string hash)
    {
        using Stream input = typeof(MainIdragonModelTests).Assembly.GetManifestResourceStream("idragon-model-oracle.json")!;
        hash = "sha256:" + Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
        input.Position = 0;
        return JsonDocument.Parse(input);
    }

    private static void RecordValue(JsonElement root, string fixtureHash, string name, string method, object actual, string load = "not_applicable")
    {
        const string path = "src/idragon/dragon/model.py";
        string hash = root.GetProperty("symbols").GetProperty(path).GetProperty(name).GetString()!;
        TrustedEvidenceRecorder.Record("idragon-model-" + name.Replace('.', '-').Replace("_", "").ToLowerInvariant() + "-" + hash[7..15],
            typeof(MainIdragonModelTests).FullName + "." + method, load,
            new { path, symbol = name, symbol_hash = hash, fixture_sha256 = fixtureHash, actual });
    }
}
