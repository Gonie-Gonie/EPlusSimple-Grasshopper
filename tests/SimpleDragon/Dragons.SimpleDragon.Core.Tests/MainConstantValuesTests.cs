using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Dragons.UpstreamTracker;

namespace Dragons.SimpleDragon.Tests;

public sealed class MainConstantValuesTests
{
    [Fact]
    public void MatchesPinnedConstantsAndIdentifierFormatting()
    {
        using Stream stream = typeof(MainConstantValuesTests).Assembly.GetManifestResourceStream("epsimple-constant-values.json")
            ?? throw new FileNotFoundException("The current EPlusSimple constants fixture is missing.");
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = 0;
        using JsonDocument document = JsonDocument.Parse(stream);
        JsonElement fixture = document.RootElement;
        Assert.Equal("dragons.python-reference.epsimple-constant-values.v1", fixture.GetProperty("schema").GetString());
        var nativeValues = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["Unit.MM_TO_M"] = UnitConversions.MillimetresToMetres,
            ["Unit.M_TO_MM"] = UnitConversions.MetresToMillimetres,
            ["Unit.FRACTION_TO_PERCENT"] = UnitConversions.FractionToPercent,
            ["Unit.PERCENT_TO_FRACTION"] = UnitConversions.PercentToFraction,
            ["Unit.W_TO_KW"] = UnitConversions.WattsToKilowatts,
            ["Unit.ACH50_TO_ACH"] = UnitConversions.AirChangesAt50PaToNaturalAirChanges,
            ["Unit.M3_PER_S_TO_CMH"] = UnitConversions.CubicMetresPerSecondToPerHour,
            ["Unit.CMH_TO_M3_PER_S"] = UnitConversions.CubicMetresPerHourToPerSecond,
            ["ConvectionHeatTransfer.IN"] = ConvectionHeatTransfer.Interior,
            ["ConvectionHeatTransfer.OUT"] = ConvectionHeatTransfer.Exterior,
        };
        foreach (EnergyCarrier carrier in Enum.GetValues<EnergyCarrier>())
        {
            string name = GrrVocabulary.CarrierDataName(carrier);
            nativeValues.Add("Site2Source." + name, EnergyConversionFactors.SiteToSource(carrier));
            nativeValues.Add("Site2CO2." + name, EnergyConversionFactors.SiteToCarbon(carrier));
            nativeValues.Add("Site2Cost." + name, EnergyConversionFactors.SiteToCost(carrier));
        }

        JsonElement numeric = fixture.GetProperty("numeric");
        Assert.Equal(nativeValues.Count, numeric.EnumerateObject().Count());
        foreach (var (symbol, native) in nativeValues)
        {
            JsonElement observed = numeric.GetProperty(symbol);
            Assert.Equal("float", observed.GetProperty("value_type").GetString());
            long pythonBits = BitConverter.DoubleToInt64Bits(observed.GetProperty("value").GetDouble());
            long nativeBits = BitConverter.DoubleToInt64Bits(native);
            Assert.Equal(pythonBits, nativeBits);
            string canonical = symbol[..(symbol.IndexOf('.', StringComparison.Ordinal) + 1)]
                + observed.GetProperty("canonical_name").GetString();
            Assert.Equal(pythonBits, BitConverter.DoubleToInt64Bits(nativeValues[canonical]));
            Record(symbol, new { canonical, python_bits = pythonBits, native_bits = nativeBits });
        }

        CheckTokens("AUTOID_PREFIX", AutoIdPrefix.Values, x => x.Name, x => x.Value, AutoIdPrefix.FromValue);
        CheckTokens("SpecialTag", SpecialTag.Values, x => x.Name, x => x.Value, SpecialTag.FromValue);

        void CheckTokens<T>(string family, IReadOnlyList<T> members, Func<T, string> getName,
            Func<T, string> getValue, Func<string, T> resolve) where T : class, IFormattable
        {
            var strings = new Dictionary<string, string?>(StringComparer.Ordinal);
            var formats = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            JsonElement tokens = fixture.GetProperty("tokens");
            Assert.Equal(members.Count, tokens.EnumerateObject().Count(item => item.Name.StartsWith(family + ".", StringComparison.Ordinal)));
            foreach (T member in members)
            {
                string name = getName(member);
                string symbol = family + "." + name;
                JsonElement expected = tokens.GetProperty(symbol);
                string value = getValue(member);
                Assert.Equal("str", expected.GetProperty("value_type").GetString());
                Assert.Equal(expected.GetProperty("name").GetString(), name);
                Assert.Equal(expected.GetProperty("value").GetString(), value);
                Assert.Same(member, resolve(value));
                string? text = member.ToString();
                Assert.Equal(expected.GetProperty("text").GetString(), text);
                strings.Add(symbol, text);
                var formatted = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (JsonProperty format in expected.GetProperty("formats").EnumerateObject())
                {
                    string actual = member.ToString(format.Name, CultureInfo.InvariantCulture);
                    Assert.Equal(format.Value.GetString(), actual);
                    formatted.Add(format.Name, actual);
                }
                formats.Add(symbol, formatted);
                Record(symbol, new { name, python_value = expected.GetProperty("value").GetString(), native_value = value, text, formatted });
            }
            Record(family + ".__str__", strings);
            Record(family + ".__format__", formats);
        }

        void Record(string symbol, object observations)
        {
            string symbolHash = fixture.GetProperty("symbols").GetProperty(symbol).GetString()!;
            string token = symbol.Replace("__", "", StringComparison.Ordinal).Replace('.', '-').Replace('_', '-').ToLowerInvariant();
            string assertionId = $"epsimple-constant-{token}-{symbolHash.AsSpan("sha256:".Length, 8)}";
            TrustedEvidenceRecorder.Record(assertionId, typeof(MainConstantValuesTests).FullName + "." + nameof(MatchesPinnedConstantsAndIdentifierFormatting),
                "not_applicable", new { upstream_symbol = symbol, upstream_symbol_sha256 = symbolHash, fixture_sha256 = fixtureHash, observations });
        }
    }
}
