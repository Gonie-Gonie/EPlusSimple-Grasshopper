using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Dragons.BuildingEnergy.Contracts;
using Dragons.InvisibleDragon.Model;
using Dragons.SimpleDragon.Internal;
using Dragons.UpstreamTracker;
using Dragon = Dragons.InvisibleDragon.Hvac;

namespace Dragons.SimpleDragon.Tests;

public sealed class MainHvacEnumTests
{
    [Fact]
    public void MatchesPinnedHvacTokensAndEquipmentSelections()
    {
        using Stream stream = typeof(MainHvacEnumTests).Assembly.GetManifestResourceStream("main-hvac-enums.json")!;
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = 0;
        using JsonDocument fixture = JsonDocument.Parse(stream);
        Assert.Equal("dragons.python-reference.main-hvac-enums.v1", fixture.RootElement.GetProperty("schema").GetString());
        foreach (JsonElement group in fixture.RootElement.GetProperty("groups").EnumerateArray())
        {
            string family = group.GetProperty("name").GetString()!;
            string source = group.GetProperty("source").GetString()!;
            bool simple = source == "src/epsimple/core/hvac.py";
            string product = simple ? "epsimple" : "idragon";
            var tokens = new List<string>();
            foreach (JsonElement member in group.GetProperty("members").EnumerateArray())
            {
                string symbol = member.GetProperty("symbol").GetString()!;
                string expected = member.GetProperty("token").GetString()!;
                string native;
                object selection;
                if (simple)
                {
                    native = family switch
                    {
                        "Fuel" => GrmVocabulary.ToGrm(GrmVocabulary.ParseFuel(expected)),
                        "CompressorType" => GrmVocabulary.ToGrm(GrmVocabulary.ParseCompressor(expected)),
                        "CoolingTowerType" => GrmVocabulary.ToGrm(GrmVocabulary.ParseCoolingTower(expected)),
                        "CoolingTowerControl" => GrmVocabulary.ToGrm(GrmVocabulary.ParseCoolingTowerControl(expected)),
                        _ => throw new InvalidDataException(family),
                    };
                    selection = native;
                }
                else if (family == "Fuel")
                {
                    var fuel = Enum.Parse<Dragon.Fuel>(expected);
                    var boiler = new Dragon.Boiler(new EntityId("S"), "Trial", fuel, 0.85);
                    var primary = Assert.Single(boiler.ToIdfObjects(new IdfGenerationContext()),
                        obj => obj.ObjectType == boiler.IdfObjectType);
                    native = boiler.Fuel.ToString();
                    Assert.Equal(member.GetProperty("idf_fuel").GetString(), primary[1]);
                    selection = primary[1];
                }
                else
                {
                    Assert.Equal("CompressorType", family);
                    var compressor = Enum.Parse<Dragon.CompressorType>(expected, ignoreCase: true);
                    var tower = new Dragon.OpenSingleSpeedCoolingTower(new EntityId("T"), "Tower", 24000);
                    var chiller = new Dragon.Chiller(new EntityId("S"), "Trial", 3.0, compressor, tower, 18000);
                    var curve = Assert.Single(chiller.ToIdfObjects(new IdfGenerationContext()),
                        obj => obj.ObjectType == "Curve:Biquadratic" &&
                               obj[0] == member.GetProperty("curve_name").GetString());
                    double coefficient = double.Parse(curve[1], CultureInfo.InvariantCulture);
                    Assert.Equal(member.GetProperty("curve_constant").GetDouble(), coefficient);
                    native = chiller.Compressor.ToString().ToLowerInvariant();
                    selection = new { curve_name = curve[0], curve_constant = coefficient };
                }
                Assert.Equal(expected, native);
                tokens.Add(native);
                Record(product, symbol, member.GetProperty("hash").GetString()!, new { token = native, selection }, fixtureHash);
            }

            string[] nativeOrder = (simple, family) switch
            {
                (true, "Fuel") => Enum.GetValues<FuelType>().Select(GrmVocabulary.ToGrm).ToArray(),
                (true, "CompressorType") => Enum.GetValues<CompressorType>().Select(GrmVocabulary.ToGrm).ToArray(),
                (true, "CoolingTowerType") => Enum.GetValues<CoolingTowerType>().Select(GrmVocabulary.ToGrm).ToArray(),
                (true, "CoolingTowerControl") => Enum.GetValues<CoolingTowerControl>().Select(GrmVocabulary.ToGrm).ToArray(),
                (false, "Fuel") => Enum.GetNames<Dragon.Fuel>(),
                (false, "CompressorType") => Enum.GetNames<Dragon.CompressorType>().Select(name => name.ToLowerInvariant()).ToArray(),
                _ => throw new InvalidDataException(family),
            };
            Assert.Equal(tokens.Order(StringComparer.Ordinal), nativeOrder.Order(StringComparer.Ordinal));
            if (!simple || family != "Fuel")
            {
                Assert.Equal(tokens, nativeOrder);
                Record(product, family, group.GetProperty("hash").GetString()!, nativeOrder, fixtureHash);
            }
        }
    }

    private static void Record(string product, string symbol, string hash, object observations, string fixtureHash)
    {
        string token = symbol.Replace('.', '-').ToLowerInvariant();
        TrustedEvidenceRecorder.Record($"{product}-hvac-{token}-{hash[7..15]}",
            typeof(MainHvacEnumTests).FullName + "." + nameof(MatchesPinnedHvacTokensAndEquipmentSelections),
            "not_applicable", new { upstream_symbol = symbol, upstream_symbol_sha256 = hash,
                fixture_sha256 = fixtureHash, observations });
    }
}
