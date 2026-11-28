using System.Text.Json;
using System.Text.Json.Nodes;
using Dragons.EnergyPlus.Runtime;
using Dragons.InvisibleDragon.Results;
using Dragons.UpstreamTracker;

namespace Dragons.SimpleDragon.Tests;

public sealed partial class SimpleDragonSimulationExecutorTests
{
    [Fact]
    public async Task CurrentModelCompilesBothModesAndRunsTheRequestedPasses()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "upstream", "main.lock.json")))
            root = root.Parent;
        Assert.NotNull(root);
        using var fixture = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root.FullName, "fixtures", "reference",
            "python-" + PackageInfo.Compatibility.UpstreamVersion, "model-execution-routes.json")));
        JsonElement data = fixture.RootElement;
        string commit = data.GetProperty("upstream_commit").GetString()!;
        Assert.Equal(PackageInfo.Compatibility.UpstreamCommit, commit);
        string grm = Path.Combine(root.FullName, data.GetProperty("file").GetString()!);
        GreenRetrofitModel model = GrmReader.ReadFile(grm).RequireModel();
        var conversion = GreenRetrofitConverter.Convert(model);
        var exports = new List<object>();
        foreach (JsonProperty mode in data.GetProperty("modes").EnumerateObject())
        {
            var idf = conversion.ToIdfDocument(Schema(), mode.Name == "demand");
            foreach (JsonProperty group in mode.Value.EnumerateObject())
            {
                string?[] names = idf.Where(o => o.ObjectType.Equals(group.Name, StringComparison.OrdinalIgnoreCase))
                    .Select(o => o.Name).ToArray();
                Assert.Equal(group.Value.EnumerateArray().Select(e => e.GetString()), names);
                exports.Add(new { mode = mode.Name, type = group.Name, names });
            }
        }
        Record("GreenRetrofitModel.to_idf", exports);

        using var directory = new TestDirectory();
        EnergyPlusRuntimeLayout runtime = Runtime(directory.Path);
        string station = model.Weather!.EpwFileName;
        string weatherFile = directory.Write(station, "LOCATION,test");
        var modes = new List<string>();
        var weather = new List<string>();
        var transport = new FakeEnergyPlusRunner((request, _, _) =>
        {
            string idf = File.ReadAllText(request.InputIdfPath);
            modes.Add(idf.Contains("EPS_DEMAND_MONTHLY", StringComparison.Ordinal) ? "demand" : "use");
            weather.Add(Path.GetFileName(request.WeatherFilePath!));
            return Task.FromResult(RuntimeResult(runtime, EnergyPlusRunState.Succeeded));
        });
        var executor = new SimpleDragonSimulationExecutor(transport, _ => Schema(), _ => SuccessfulSimulation());
        var runs = new List<object>();
        foreach (JsonElement item in data.GetProperty("runs").EnumerateArray())
        {
            modes.Clear();
            weather.Clear();
            bool requested = item.GetProperty("requested").GetBoolean();
            var completed = await executor.ExecuteAsync(new SimpleDragonSimulationRequest(model, runtime, weatherFile, directory.Path)
                { CalculateDemand = requested });
            Assert.True(completed.IsSuccess, Describe(completed));
            Assert.Equal(item.GetProperty("has_demand").GetBoolean(), completed.Result?.Demand is not null);
            Assert.Equal(item.GetProperty("has_use").GetBoolean(), completed.Result is not null);
            Assert.Equal(item.GetProperty("calls").EnumerateArray().Select(c => c.GetProperty("mode").GetString()), modes);
            Assert.Equal(item.GetProperty("calls").EnumerateArray().Select(c => c.GetProperty("weather").GetString()), weather);
            runs.Add(new { requested, modes = modes.ToArray(), weather = weather.ToArray() });
        }
        Record("GreenRetrofitModel.run", runs);

        var diagnostics = new List<object>();
        foreach (JsonElement trial in data.GetProperty("diagnostics").EnumerateArray())
        {
            JsonElement rows = trial.GetProperty("rows");
            string upstream = trial.GetProperty("message").GetString()!;
            var lines = rows.ValueKind == JsonValueKind.Null ? Array.Empty<string>()
                : rows.EnumerateArray().Select(r => "   ** " + r[0].GetString() + " ** " + r[1].GetString()).ToArray();
            var errors = EnergyPlusResultParser.ParseErrorLog(string.Join("\n", lines));
            string[] titles = errors.Diagnostics.Where(d => d.Severity is EnergyPlusDiagnosticSeverity.Severe or EnergyPlusDiagnosticSeverity.Fatal)
                .Select(d => d.Message).ToArray();
            if (rows.ValueKind == JsonValueKind.Null)
            {
                Assert.Empty(errors.Diagnostics);
                Assert.NotEmpty(upstream);
            }
            else
                Assert.Equal("===EnergyPlusError===\n" + string.Join("\n", titles), upstream);
            diagnostics.Add(new { upstream, titles, nativeCount = errors.Diagnostics.Count });
        }
        new GreenRetrofitResultBuilderTests().MissingTablesAndFailedSimulationReturnStableErrors();
        Record("EnergyPlusError", diagnostics);
        Record("EnergyPlusError.__init__", diagnostics);
        JsonNode invalid = JsonNode.Parse(File.ReadAllText(grm))!;
        invalid["building"]!["address"] = "unknown model route";
        GrmReadResult rejected = GrmReader.Read(invalid.ToJsonString());
        Assert.False(rejected.Success);
        Assert.Equal("InvalidAddressError", data.GetProperty("invalid_address").GetString());
        Assert.Contains(rejected.Diagnostics, d => d.Code == "SD.WEATHER.ADDRESS_NOT_FOUND");
        Record("InvalidAddressError", rejected.Diagnostics.Select(d => d.Code).ToArray());

        void Record(string symbol, object cases)
        {
            string id = symbol.ToLowerInvariant().Replace(".", "-").Replace("_", string.Empty);
            TrustedEvidenceRecorder.Record("model-execution-" + id,
                typeof(SimpleDragonSimulationExecutorTests).FullName + "." + nameof(CurrentModelCompilesBothModesAndRunsTheRequestedPasses),
                "not_applicable", new { commit, symbol, cases });
        }
    }
}
