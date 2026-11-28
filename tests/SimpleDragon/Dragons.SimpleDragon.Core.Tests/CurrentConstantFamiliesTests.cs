using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Dragons.UpstreamTracker;

namespace Dragons.SimpleDragon.Tests;

public sealed class CurrentConstantFamiliesTests
{
    private static readonly int[] Python = [3, 12];
    private static readonly string[] Targets = ["net48", "net7.0-windows", "net8.0-windows"];

    [Fact]
    public void ComparesCurrentConstantFamiliesPackageAndResources()
    {
        using Stream stream = typeof(CurrentConstantFamiliesTests).Assembly.GetManifestResourceStream("CurrentConstantFamilies.json")!;
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = 0;
        using JsonDocument fixture = JsonDocument.Parse(stream);
        JsonElement root = fixture.RootElement;
        foreach (JsonProperty entry in root.GetProperty("cases").EnumerateObject())
        {
            string name = entry.Name;
            JsonElement facts = entry.Value;
            var observations = new List<object>();
            if (name == "AUTOID_PREFIX")
                Tokens(facts, AutoIdPrefix.Values, p => p.Name, p => p.Value, AutoIdPrefix.FromValue, observations);
            else if (name == "SpecialTag")
                Tokens(facts, SpecialTag.Values, p => p.Name, p => p.Value, SpecialTag.FromValue, observations);
            else if (facts.TryGetProperty("members", out JsonElement members))
            {
                Assert.Equal("float", facts.GetProperty("base").GetString());
                Dictionary<string, double> values = NumericValues(name);
                Assert.Equal(values.Keys.Order(StringComparer.Ordinal), members.EnumerateArray().Select(m => m.GetProperty("name").GetString()!).Order(StringComparer.Ordinal));
                foreach (JsonElement member in members.EnumerateArray())
                {
                    string key = member.GetProperty("name").GetString()!;
                    double value = values[key];
                    long bits = BitConverter.DoubleToInt64Bits(value);
                    Assert.Equal(BitConverter.DoubleToInt64Bits(member.GetProperty("value").GetDouble()), bits);
                    Assert.Equal(bits, BitConverter.DoubleToInt64Bits(values[member.GetProperty("canonical").GetString()!]));
                    Assert.True(member.GetProperty("round_trip").GetBoolean());
                    observations.Add(new { key, bits });
                }
                Assert.Equal("ValueError", facts.GetProperty("unknown").GetString());
                if (name.StartsWith("Site2", StringComparison.Ordinal))
                {
                    Assert.Throws<ArgumentOutOfRangeException>(() => Factor(name, (EnergyCarrier)(-1)));
                    Assert.Equal(Enum.GetValues<EnergyCarrier>().Length, values.Count);
                }
                else
                {
                    Type type = name == "Unit" ? typeof(UnitConversions) : typeof(ConvectionHeatTransfer);
                    Assert.True(type.IsAbstract && type.IsSealed);
                    Assert.All(type.GetFields(BindingFlags.Public | BindingFlags.Static), f => Assert.True(f.IsLiteral));
                }
            }
            else if (name == "Directory")
            {
                Assert.True(facts.GetProperty("mutable_instance").GetBoolean());
                Assert.True(typeof(SimpleDragonEmbeddedData).IsAbstract && typeof(SimpleDragonEmbeddedData).IsSealed);
                foreach (JsonProperty slot in facts.GetProperty("roles").EnumerateObject())
                    observations.Add(DirectoryRole(slot.Name, slot.Value));
            }
            else if (name.StartsWith("Directory.", StringComparison.Ordinal))
                observations.Add(DirectoryRole(name["Directory.".Length..], facts));
            else if (name == "PackageInfo" || name == "PackageInfo.NAME")
            {
                Assert.Equal("epsimple", facts.GetProperty("name").GetString());
                Assert.Equal("SimpleDragon", PackageInfo.Name);
                if (name == "PackageInfo")
                {
                    Assert.True(facts.GetProperty("mutable_instance").GetBoolean());
                    Assert.True(typeof(PackageInfo).IsAbstract && typeof(PackageInfo).IsSealed);
                    string upstream = string.Join(".", facts.GetProperty("version").EnumerateArray().Select(v => v.GetInt32().ToString(CultureInfo.InvariantCulture)));
                    Assert.Equal(upstream, PackageInfo.Compatibility.UpstreamVersion);
                }
                observations.Add(new { package = PackageInfo.Name, version = PackageInfo.Version, compatible = PackageInfo.Compatibility.UpstreamVersion });
            }
            else
            {
                Assert.Equal("PackageInfo.REQUIRED_PYTHON", name);
                Assert.Equal(Python, facts.GetProperty("version").EnumerateArray().Select(v => v.GetInt32()));
                Assert.True(facts.GetProperty("runtime_meets_requirement").GetBoolean());
                string project = Path.Combine(TrustedEvidenceRecorder.SourceRoot,
                    "src/SimpleDragon/Dragons.SimpleDragon.Core/Dragons.SimpleDragon.Core.csproj");
                string[] targets = XDocument.Load(project).Root!.Elements("PropertyGroup")
                    .Elements("TargetFrameworks").Single().Value.Split(';');
                Assert.Equal(Targets, targets);
                observations.Add(targets);
            }
            string hash = root.GetProperty("symbols").GetProperty(name).GetString()!;
            string slug = name.Replace('.', '-').Replace('_', '-').ToLowerInvariant();
            TrustedEvidenceRecorder.Record($"epsimple-constant-family-{slug}-{hash.AsSpan(7, 8)}",
                typeof(CurrentConstantFamiliesTests).FullName + "." + nameof(ComparesCurrentConstantFamiliesPackageAndResources), "not_applicable",
                new { upstream_symbol = name, upstream_symbol_sha256 = hash, fixture_sha256 = fixtureHash, observations });
        }
    }

    private static object DirectoryRole(string slot, JsonElement facts)
    {
        if (slot == "WEATHER_DATA_DIR")
        {
            Assert.Equal("runtime/Weather/TMY", facts.GetProperty("role").GetString());
            WeatherMetadata record = SimpleDragonDatabase.Default.Weather.Items[0];
            var selection = new WeatherSelection(record, "qualification", new DateTime(2020, 1, 1));
            string first = selection.ResolveEpwPath("weather-a");
            string second = selection.ResolveEpwPath("weather-b");
            Assert.Equal(Path.Combine("weather-a", record.EpwFileName), first);
            Assert.Equal(Path.Combine("weather-b", record.EpwFileName), second);
            return new { slot, file = record.EpwFileName };
        }
        string role = slot switch
        {
            "PROFILE_DIR" => "profile", "CONSTRUCTION_DIR" => "construction", "WEATHER_META_DIR" => "weather",
            _ => throw new InvalidDataException(slot),
        };
        Assert.Equal("src/epsimple/_data/" + role, facts.GetProperty("role").GetString());
        var bytes = SimpleDragonEmbeddedData.Files.Where(s => s.StartsWith(role + "/", StringComparison.Ordinal))
            .ToDictionary(s => s, s => "sha256:" + Convert.ToHexString(SHA256.HashData(SimpleDragonEmbeddedData.ReadAllBytes(s))).ToLowerInvariant(), StringComparer.Ordinal);
        Assert.NotEmpty(bytes);
        Assert.Equal(facts.GetProperty("files").EnumerateObject().Select(k => k.Name).Order(StringComparer.Ordinal), bytes.Keys.Order(StringComparer.Ordinal));
        foreach ((string file, string digest) in bytes)
            Assert.Equal(facts.GetProperty("files").GetProperty(file).GetString(), digest);
        return new { slot, bytes };
    }

    private static void Tokens<T>(JsonElement facts, IReadOnlyList<T> values, Func<T, string> name,
        Func<T, string> token, Func<string, T> resolve, List<object> observations) where T : class
    {
        Assert.Equal("str", facts.GetProperty("base").GetString());
        JsonElement[] members = facts.GetProperty("members").EnumerateArray().ToArray();
        Assert.Equal(facts.GetProperty("iteration").EnumerateArray().Select(v => v.GetString()), values.Select(name));
        Assert.Equal(members.Length, values.Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => resolve("missing-token"));
        for (int index = 0; index < members.Length; index++)
        {
            T value = values[index];
            Assert.Equal(members[index].GetProperty("name").GetString(), name(value));
            Assert.Equal(members[index].GetProperty("value").GetString(), token(value));
            Assert.Same(value, resolve(token(value)));
            observations.Add(new { name = name(value), token = token(value) });
        }
    }

    private static Dictionary<string, double> NumericValues(string kind) => kind switch
    {
        "Unit" => new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["MM_TO_M"] = UnitConversions.MillimetresToMetres, ["M_TO_MM"] = UnitConversions.MetresToMillimetres,
            ["FRACTION_TO_PERCENT"] = UnitConversions.FractionToPercent, ["PERCENT_TO_FRACTION"] = UnitConversions.PercentToFraction,
            ["W_TO_KW"] = UnitConversions.WattsToKilowatts, ["ACH50_TO_ACH"] = UnitConversions.AirChangesAt50PaToNaturalAirChanges,
            ["M3_PER_S_TO_CMH"] = UnitConversions.CubicMetresPerSecondToPerHour, ["CMH_TO_M3_PER_S"] = UnitConversions.CubicMetresPerHourToPerSecond,
        },
        "ConvectionHeatTransfer" => new Dictionary<string, double>(StringComparer.Ordinal)
        { ["IN"] = ConvectionHeatTransfer.Interior, ["OUT"] = ConvectionHeatTransfer.Exterior },
        _ => Enum.GetValues<EnergyCarrier>().ToDictionary(GrrVocabulary.CarrierDataName, carrier => Factor(kind, carrier), StringComparer.Ordinal),
    };

    private static double Factor(string family, EnergyCarrier carrier) => family switch
    {
        "Site2CO2" => EnergyConversionFactors.SiteToCarbon(carrier), "Site2Source" => EnergyConversionFactors.SiteToSource(carrier),
        "Site2Cost" => EnergyConversionFactors.SiteToCost(carrier), _ => throw new InvalidDataException(family),
    };
}
