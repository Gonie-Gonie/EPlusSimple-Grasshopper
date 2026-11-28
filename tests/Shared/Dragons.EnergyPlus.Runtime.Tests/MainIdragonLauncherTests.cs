using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Dragons.InvisibleDragon.Results;
using Dragons.UpstreamTracker;

namespace Dragons.EnergyPlus.Runtime.Tests;

public sealed class MainIdragonLauncherTests
{
    private static readonly string[] NativeOutputs = ["eplusout.audit", "eplusout.bnd", "eplusout.err", "eplustbl.csv"];

    [Fact]
    public async Task ComparesOutputFilesMonthlyProjectionsAndRuntimeDispatch()
    {
        using Stream stream = typeof(MainIdragonLauncherTests).Assembly.GetManifestResourceStream("idragon-launcher-oracle.json")!;
        using JsonDocument fixture = JsonDocument.Parse(stream);
        stream.Position = 0;
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        JsonElement root = fixture.RootElement;
        var observations = new Dictionary<string, object>();
        using var directory = new TestDirectory();
        string csvPath = Path.Combine(directory.Path, "eplustbl.csv");
        var monthly = new List<object>();
        var demand = new List<object>();
        foreach (JsonElement c in root.GetProperty("monthly").EnumerateArray())
        {
            string id = c.GetProperty("id").GetString()!;
            string? body = c.GetProperty("csv").GetString();
            if (body == null)
            {
                File.Delete(csvPath);
            }
            else
            {
                File.WriteAllText(csvPath, body);
            }
            EnergyPlusSimulationResult result = EnergyPlusResultParser.ParseDirectory(directory.Path);
            foreach (JsonElement item in c.GetProperty("queries").EnumerateArray())
            {
                var columns = item.GetProperty("columns").Deserialize<Dictionary<string, string>>()!;
                object actual = CompareOutcome(item.GetProperty("outcome"), () => result.GetMonthlyTable("  eps_demand_monthly  ", columns));
                monthly.Add(new { id, query = item.GetProperty("id").GetString(), actual });
            }
            foreach (JsonProperty item in c.GetProperty("demand").EnumerateObject())
            {
                int count = int.Parse(item.Name, CultureInfo.InvariantCulture);
                object actual = CompareOutcome(item.Value, () =>
                {
                    var d = result.GetDemandMonthly(count);
                    return new Dictionary<string, IReadOnlyList<double>> { ["heating"] = d.Heating, ["cooling"] = d.Cooling };
                });
                if (item.Value.TryGetProperty("attrs", out var attrs))
                {
                    Assert.Equal("kWh", attrs.GetProperty("unit").GetString());
                    Assert.Equal("building_total", attrs.GetProperty("basis").GetString());
                }
                demand.Add(new { id, count, actual });
            }
        }
        observations.Add("EnergyPlusResult.get_monthly_table", monthly);
        observations.Add("EnergyPlusResult.get_demand_monthly", demand);

        JsonElement parser = root.GetProperty("parser");
        var empty = EnergyPlusResultParser.ParseDirectory(directory.Path);
        Assert.All(parser.GetProperty("default").EnumerateObject(), item => Assert.Equal(JsonValueKind.Null, item.Value.ValueKind));
        Assert.Empty(empty.Sources);
        Assert.Empty(empty.Tables);
        Assert.Empty(empty.Audit.Entries);
        Assert.Empty(empty.ErrorLog.Diagnostics);
        Assert.Empty(empty.Boundary.Records);
        foreach (JsonProperty item in root.GetProperty("files").EnumerateObject())
        {
            File.WriteAllText(Path.Combine(directory.Path, item.Name), item.Value.GetString());
        }
        File.WriteAllText(csvPath, root.GetProperty("monthly")[0].GetProperty("csv").GetString());
        foreach (JsonProperty format in parser.GetProperty("formats").EnumerateObject())
        {
            Assert.Equal("UnboundLocalError", format.Value.GetString());
            File.WriteAllText(Path.Combine(directory.Path, $"eplustbl.{format.Name}"), "<report/>");
        }
        var parsed = EnergyPlusResultParser.ParseDirectory(directory.Path);
        string[] files = parsed.Sources.Select(s => s.FileName).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(NativeOutputs, files);
        string[] extensions = root.GetProperty("extensions").Deserialize<string[]>()!;
        Assert.All(files, filename => Assert.Contains(extensions, suffix => filename.EndsWith(suffix, StringComparison.Ordinal)));
        Assert.Equal(extensions, EnergyPlusSimulationResult.SupportedExtensions);
        observations.Add("EnergyPlusResult.SUPPORTED_EXTENSIONS", new { suffixes = EnergyPlusSimulationResult.SupportedExtensions, files });
        observations.Add("EnergyPlusResult", new { empty = empty.Sources.Count, files, parsed.Schema });
        observations.Add("EnergyPlusResult.__init__", new { files, empty = empty.Sources.Count });
        Assert.Equal(parser.GetProperty("audit").GetProperty("Count").GetInt32(), parsed.Audit.Find("Count").Last().NumericValue);
        Assert.Equal(new double?[] { 1, 3 }, parsed.Audit.Find("Count").Select(i => i.NumericValue));
        Assert.Equal(1, parser.GetProperty("audit").GetProperty("Scale").GetInt32());
        Assert.Equal(1.25, Assert.Single(parsed.Audit.Find("Scale")).NumericValue);
        observations.Add("EnergyPlusResult.parse_audit", parsed.Audit.Entries.Select(e => new { e.Key, e.NumericValue }).ToArray());
        Assert.Equal(parser.GetProperty("elapsed").GetDouble(), parsed.ErrorLog.Summary.ReportedElapsedSeconds);
        var messages = parsed.ErrorLog.Diagnostics.Select(e => e.Message).ToArray();
        Assert.Equal(parser.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("title").GetString()), messages.Take(2));
        Assert.Equal(EnergyPlusDiagnosticSeverity.Fatal, parsed.ErrorLog.Diagnostics[^1].Severity);
        observations.Add("EnergyPlusResult.parse_err", new { messages, parsed.ErrorLog.Summary.ReportedElapsedSeconds });
        Assert.True(parsed.Boundary.TryGetColumns("Node", out var col));
        Assert.Equal(parser.GetProperty("columns").Deserialize<string[]>(), col);
        var rows = parsed.Boundary.OfType("Node").ToArray();
        Assert.Equal(2, rows.Length);
        for (int i = 0; i < rows.Length; i++)
        {
            string?[] values = parser.GetProperty("rows")[i].Deserialize<string?[]>()!;
            for (int j = 0; j < col!.Count; j++)
            {
                Assert.True(parsed.Boundary.TryGetField(rows[i], col[j], out string? actual));
                Assert.Equal(values[j], actual);
            }
        }
        observations.Add("EnergyPlusResult.parse_bnd", rows.Select(r => r.Fields).ToArray());
        Assert.Equal(parser.GetProperty("table_names").Deserialize<string[]>(), parsed.Tables.Select(t => t.ReportName));
        observations.Add("EnergyPlusResult.parse_table", new { report = Assert.Single(parsed.Tables).ReportName, monthly });
        foreach (var runtime in root.GetProperty("runtime").EnumerateArray().GroupBy(c => c.GetProperty("symbol").GetString()!))
        {
            var facts = new List<object>();
            foreach (JsonElement item in runtime)
            {
                string id = item.GetProperty("id").GetString()!;
                var native = await LauncherRuntimeOracleParityTests.CompareRuntimeCaseAsync(id, item.GetProperty("facts"));
                facts.Add(new { id, native });
            }
            observations.Add(runtime.Key, facts);
        }

        const string path = "src/idragon/launcher.py";
        Assert.Equal(13, observations.Count);
        foreach (JsonProperty symbol in root.GetProperty("symbols").GetProperty(path).EnumerateObject())
        {
            string hash = symbol.Value.GetString()!;
            TrustedEvidenceRecorder.Record("idragon-launcher-" + symbol.Name.Replace('.', '-').Replace("_", "").ToLowerInvariant() + "-" + hash[7..15],
                typeof(MainIdragonLauncherTests).FullName + "." + nameof(ComparesOutputFilesMonthlyProjectionsAndRuntimeDispatch),
                "not_applicable", new { path, symbol = symbol.Name, symbol_hash = hash, fixture_sha256 = fixtureHash, actual = observations[symbol.Name] });
        }
    }

    private static object CompareOutcome(JsonElement expected, Func<IReadOnlyDictionary<string, IReadOnlyList<double>>> read)
    {
        if (expected.TryGetProperty("error", out _))
        {
            var exception = Record.Exception(() => read());
            Assert.True(exception is InvalidDataException or ArgumentOutOfRangeException, exception?.ToString() ?? "Expected invalid monthly data.");
            return exception!.GetType().Name;
        }
        var values = read();
        Assert.Equal(Enumerable.Range(1, 12), expected.GetProperty("index").Deserialize<int[]>());
        var columns = expected.GetProperty("values").EnumerateObject().ToArray();
        Assert.Equal(columns.Select(c => c.Name), values.Keys);
        foreach (JsonProperty c in columns)
        {
            Assert.Equal(c.Value.Deserialize<double[]>(), values[c.Name]);
        }
        return values;
    }
}
