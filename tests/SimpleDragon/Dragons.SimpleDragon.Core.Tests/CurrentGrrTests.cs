using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dragons.InvisibleDragon.Results;
using Dragons.UpstreamTracker;

namespace Dragons.SimpleDragon.Tests;

public sealed class CurrentGrrTests
{
    [Fact]
    public void ComparesMonthlyEnergyAndDemandAgainstCurrentModels()
    {
        using Stream reference = Resource("CurrentGrrCases.gz");
        string fixtureHash = Hash(reference);
        using var gzip = new GZipStream(reference, CompressionMode.Decompress);
        using JsonDocument fixture = JsonDocument.Parse(gzip);
        JsonElement root = fixture.RootElement;
        Assert.Equal("dragons.python-reference.current-grr.v1", root.GetProperty("schema").GetString());
        EnergyPlusSimulationResult use = Simulation(root.GetProperty("use_tables"));
        EnergyPlusSimulationResult demand = Simulation(root.GetProperty("demand_tables"));
        using JsonDocument empty = JsonDocument.Parse("{}");
        EnergyPlusSimulationResult missing = Simulation(empty.RootElement);
        var observations = root.GetProperty("symbols").EnumerateObject()
            .ToDictionary(s => s.Name, _ => new List<object>(), StringComparer.Ordinal);
        var hotWater = typeof(GreenRetrofitResultBuilder).GetMethod("DomesticHotWaterDemand",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, [typeof(GreenRetrofitModel)], null)!
            .CreateDelegate<Func<GreenRetrofitModel, double[]>>();
        foreach (JsonElement item in root.GetProperty("cases").EnumerateArray())
        {
            string name = item.GetProperty("model").GetString()!;
            bool hasDemand = item.GetProperty("has_demand").GetBoolean();
            using Stream grm = Resource(name == "ASHRAE 140 modified.grm" ? "CurrentGrrAshrae.grm" : "CurrentUsageKitchen.grm");
            Assert.Equal(item.GetProperty("model_sha256").GetString(), Hash(grm));
            using var reader = new StreamReader(grm);
            string modelJson = reader.ReadToEnd();
            GreenRetrofitModel model = GrmReader.Read(modelJson).RequireModel();
            JsonNode invalidDhw = JsonNode.Parse(modelJson)!;
            invalidDhw["building"]!["hotwater_source_system_ids"] = new JsonArray(item.GetProperty("unsupported_dhw_id").GetString());
            string dhwDiagnostic = Assert.Single(GrmReader.Read(invalidDhw.ToJsonString()).Diagnostics).Code;
            Assert.Equal("SD.GRM.HOTWATER_SOURCE_INVALID", dhwDiagnostic);
            Assert.Equal("RuntimeError", item.GetProperty("unsupported_dhw_error").GetString());
            GreenRetrofitResult result = GreenRetrofitResultBuilder.Build(model, use, hasDemand ? demand : null, null).RequireResult();
            GreenRetrofitResultBuildResult absent = GreenRetrofitResultBuilder.Build(model, missing);
            Assert.False(absent.Success);
            string code = Assert.Single(absent.Diagnostics).Code;
            Assert.Equal("SD.GRR.MONTHLY_TABLES_MISSING", code);
            Assert.Equal("AttributeError", item.GetProperty("missing_tables_error").GetString());
            string serialized = GrrWriter.Serialize(result);
            using JsonDocument output = JsonDocument.Parse(serialized);
            JsonElement tree = output.RootElement;
            Compare(item.GetProperty("tree"), tree, name);
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".grr");
            try
            {
                GrrWriter.WriteFile(path, result);
                Assert.Equal(serialized, File.ReadAllText(path));
            }
            finally
            {
                File.Delete(path);
            }
            Assert.EndsWith("\n", serialized, StringComparison.Ordinal);
            Assert.False(item.GetProperty("file_ends_in_newline").GetBoolean());
            double[] dhw = hotWater(model);
            Compare(item.GetProperty("dhw_gross_monthly"), JsonSerializer.SerializeToElement(dhw), name + ".dhw");
            JsonElement dhwSite = tree.GetProperty("site_uses").GetProperty("hotwater");
            Compare(item.GetProperty("dhw_site"), dhwSite, name + ".dhw_site");
            Dictionary<string, double[]>? raw = result.Demand?.Monthly.ToDictionary(
                pair => pair.Key.ToString().ToLowerInvariant(), pair => pair.Value.ToArray(), StringComparer.Ordinal);
            Compare(item.GetProperty("demand_raw"), JsonSerializer.SerializeToElement(raw), name + ".demand_raw");
            Assert.Equal(item.GetProperty("area").GetDouble(), result.TotalArea);
            Assert.Equal(GreenRetrofitResult.ValidDigits, item.GetProperty("digits").GetInt32());
            string encoded = "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(serialized))).ToLowerInvariant();
            foreach ((string symbol, List<object> records) in observations)
            {
                object? value = symbol switch
                {
                    "GreenRetrofitResult" or "GreenRetrofitResult.__init__" => new { area = result.TotalArea, encoded, missing = code },
                    "GreenRetrofitResult.get_domestic_hotwater_energy" => dhw,
                    "GreenRetrofitResult.calc_domestic_hotwater_site_energy" => new { values = dhwSite, invalid_server = dhwDiagnostic },
                    "GreenRetrofitResult.area" => result.TotalArea,
                    "GreenRetrofitResult.VALID_DIGITS" => GreenRetrofitResult.ValidDigits,
                    "GreenRetrofitResult.write" => new { encoded, terminal_newline = serialized.EndsWith('\n') },
                    "GreenRetrofitResult.to_dict" => encoded,
                    "GreenRetrofitResult.to_demands" => raw,
                    "GreenRetrofitResult.summarize_demands" => new { gross = tree.GetProperty("summary_gross").GetProperty("demands"), per_area = tree.GetProperty("summary_per_area").GetProperty("demands") },
                    "GreenRetrofitResult.summarize" => new { gross = tree.GetProperty("summary_gross"), per_area = tree.GetProperty("summary_per_area") },
                    "GreenRetrofitResult.to_site_uses" => tree.GetProperty("site_uses"),
                    "GreenRetrofitResult.to_source_uses" => tree.GetProperty("source_uses"),
                    "GreenRetrofitResult.to_co2" => tree.GetProperty("co2"),
                    "GreenRetrofitResult.to_cost" => tree.GetProperty("cost"),
                    _ => throw new InvalidDataException(symbol),
                };
                records.Add(new { model = name, has_demand = hasDemand, value = JsonSerializer.SerializeToElement(value) });
            }
        }
        Assert.Equal(15, observations.Count);
        foreach ((string symbol, List<object> records) in observations)
        {
            Assert.Equal(3, records.Count);
            string source = root.GetProperty("symbols").GetProperty(symbol).GetString()!;
            string slug = symbol.Replace("__", "", StringComparison.Ordinal).Replace(".", "-", StringComparison.Ordinal).Replace('_', '-').ToLowerInvariant();
            TrustedEvidenceRecorder.Record($"epsimple-grr-{slug}-{source.AsSpan(7, 8)}",
                typeof(CurrentGrrTests).FullName + "." + nameof(ComparesMonthlyEnergyAndDemandAgainstCurrentModels),
                "not_applicable", new { upstream_symbol = symbol, upstream_symbol_sha256 = source, fixture_sha256 = fixtureHash, observations = records });
        }
    }

    private static EnergyPlusSimulationResult Simulation(JsonElement tables)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var rows = typeof(GreenRetrofitResultBuilderTests).GetMethod("MonthlyRows", flags, null,
            [typeof(string), typeof(IReadOnlyList<string>), typeof(Func<int, IReadOnlyList<double>>)], null)!
            .CreateDelegate<Func<string, IReadOnlyList<string>, Func<int, IReadOnlyList<double>>, EnergyPlusTabularTable>>();
        var assemble = typeof(GreenRetrofitResultBuilderTests).GetMethod("Simulation", flags, null,
            [typeof(EnergyPlusTabularTable[])], null)!.CreateDelegate<Func<EnergyPlusTabularTable[], EnergyPlusSimulationResult>>();
        return assemble(tables.EnumerateObject().Select(table =>
        {
            JsonProperty[] columns = table.Value.EnumerateObject().ToArray();
            return rows(table.Name, columns.Select(col => col.Name).ToArray(),
                month => columns.Select(col => col.Value[month - 1].GetDouble()).ToArray());
        }).ToArray());
    }

    private static void Compare(JsonElement expected, JsonElement actual, string path)
    {
        Assert.True(expected.ValueKind == actual.ValueKind, path + " expected " + expected.ValueKind + " but got " + actual.ValueKind);
        switch (expected.ValueKind)
        {
            case JsonValueKind.Object:
                Assert.Equal(expected.EnumerateObject().Select(v => v.Name).Order(StringComparer.Ordinal),
                    actual.EnumerateObject().Select(v => v.Name).Order(StringComparer.Ordinal));
                foreach (JsonProperty property in expected.EnumerateObject())
                    Compare(property.Value, actual.GetProperty(property.Name), path + "." + property.Name);
                break;
            case JsonValueKind.Array:
                Assert.Equal(expected.GetArrayLength(), actual.GetArrayLength());
                for (int index = 0; index < expected.GetArrayLength(); index++)
                    Compare(expected[index], actual[index], path + "[" + index + "]");
                break;
            case JsonValueKind.Number:
                Assert.True(Math.Abs(expected.GetDouble() - actual.GetDouble()) < 1e-8d,
                    path + " expected " + expected.GetRawText() + " but got " + actual.GetRawText());
                break;
            default:
                Assert.Equal(expected.GetRawText(), actual.GetRawText());
                break;
        }
    }

    private static Stream Resource(string name) => typeof(CurrentGrrTests).Assembly.GetManifestResourceStream(name)
        ?? throw new FileNotFoundException(name);

    private static string Hash(Stream stream)
    {
        string digest = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = 0;
        return digest;
    }
}
