using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Dragons.BuildingEnergy.Contracts;
using Dragons.InvisibleDragon.Idf;
using Dragons.InvisibleDragon.Model;
using Dragons.UpstreamTracker;
using NativePackage = Dragons.InvisibleDragon.PackageInfo;

namespace Dragons.InvisibleDragon.Tests.Common;

public sealed class MainIdragonFundamentalTests
{
    [Fact]
    public async Task ComparesSettingsVersionsMetadataTerrainAndDefaultIdf()
    {
        using Stream stream = typeof(MainIdragonFundamentalTests).Assembly.GetManifestResourceStream("idragon-fundamentals-oracle.json")!;
        using JsonDocument fixture = JsonDocument.Parse(stream);
        stream.Position = 0;
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        JsonElement root = fixture.RootElement;
        var observations = new Dictionary<string, object>(StringComparer.Ordinal);
        void Add(object item, params string[] names)
        {
            foreach (string name in names)
            {
                observations.Add(name, item);
            }
        }
        JsonElement defaults = root.GetProperty("defaults");
        var ep = EnergyPlusDefaults.DefaultVersion;
        Assert.Equal(defaults.GetProperty("version").EnumerateArray().Select(x => x.GetInt32()), ep);
        Assert.Equal(EnergyPlusDefaults.DefaultYear, defaults.GetProperty("year").GetInt32());
        Add(new { version = ep.ToArray(), year = EnergyPlusDefaults.DefaultYear }, "Setting", "Setting.DEFAULT_YEAR", "Setting.DEFAULT_EP_VERSION");
        var versions = new List<object>();
        foreach (JsonElement c in root.GetProperty("versions").EnumerateArray())
        {
            string source = c.GetProperty("input").GetString()!;
            if (c.TryGetProperty("error", out var error))
            {
                Assert.Equal("ValueError", error.GetString());
                var ex = Assert.Throws<ArgumentException>(() => new EnergyPlusVersion(source));
                versions.Add(new { source, error = ex.GetType().Name });
                continue;
            }
            var version = new EnergyPlusVersion(source);
            int[] components = version.ToArray();
            Assert.Equal(c.GetProperty("components").EnumerateArray().Select(x => x.GetInt32()), components);
            Assert.Equal(c.GetProperty("properties").EnumerateArray().Select(x => x.GetInt32()), new[] { version.Major, version.Minor, version.Patch });
            foreach (JsonProperty f in c.GetProperty("formats").EnumerateObject())
            {
                Assert.Equal(f.Value.GetString(), version.Format(f.Name));
            }
            Assert.Equal(c.GetProperty("iddname").GetString(), version.LegacyIddFileName);
            Assert.Equal(c.GetProperty("ep_dirname").GetString(), version.EnergyPlusDirectoryName);
            Assert.Equal(components, EnergyPlusVersion.From(source).ToArray());
            Assert.Equal(components, EnergyPlusVersion.From(components).ToArray());
            Assert.True(c.GetProperty("same_version").GetBoolean());
            Assert.Same(version, EnergyPlusVersion.From(version));
            versions.Add(new { source, components, directory = version.EnergyPlusDirectoryName, idd = version.LegacyIddFileName });
        }
        Assert.Equal(-1, root.GetProperty("negative_components")[0].GetInt32());
        Assert.Equal(2147483648L, root.GetProperty("wide_components")[0].GetInt64());
        Assert.Throws<ArgumentOutOfRangeException>(() => new EnergyPlusVersion(-1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => EnergyPlusVersion.From("2147483648.2"));
        Add(versions, "Version", "Version.__init__", "Version.__format__", "Version.__iter__", "Version.major", "Version.minor",
            "Version.patch", "Version.ep_dirname", "Version.iddname", "Version.to_version_anyway");

        var units = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["Unit.L2M3"] = UnitConversions.LitresToCubicMetres, ["Unit.MM2M"] = UnitConversions.MillimetresToMetres,
            ["Unit.NONE2PRC"] = UnitConversions.FractionToPercent, ["Unit.PRC2NONE"] = UnitConversions.PercentToFraction,
            ["Unit.W2KW"] = UnitConversions.WattsToKilowatts, ["THERMAL.PEOPLE_ACTIVITY_LEVEL"] = ThermalDefaults.PeopleActivityLevelWattsPerPerson,
        };
        foreach (var (k, value) in units)
        {
            JsonElement item = root.GetProperty("coefficients").GetProperty(k);
            Assert.Equal("float", item.GetProperty("type").GetString());
            Assert.Equal(value, item.GetProperty("value").GetDouble());
            Assert.Equal(value * 12.5, item.GetProperty("scaled").GetDouble());
            Add(new { value, scaled = value * 12.5 }, k);
        }
        Assert.Equal(new[] { "MM2M", "NONE2PRC", "PRC2NONE" }, root.GetProperty("unit_iteration").EnumerateArray().Select(x => x.GetString()));
        Assert.Empty(typeof(UnitConversions).GetConstructors());
        Assert.Empty(typeof(ThermalDefaults).GetConstructors());
        Add(units.Where(x => x.Key.StartsWith("Unit.", StringComparison.Ordinal)).ToDictionary(), "Unit");
        Add(ThermalDefaults.PeopleActivityLevelWattsPerPerson, "THERMAL");

        var assembly = typeof(NativePackage).Assembly;
        JsonElement pkg = root.GetProperty("package");
        Assert.Equal("invisible-dragon", pkg.GetProperty("name").GetString());
        Assert.Equal("InvisibleDragon", NativePackage.Name);
        Assert.Equal(string.Join(".", pkg.GetProperty("version").EnumerateArray().Select(v => v.GetInt32())), NativePackage.Compatibility.UpstreamVersion);
        Assert.Equal(new[] { 3, 12 }, pkg.GetProperty("required_python").EnumerateArray().Select(v => v.GetInt32()));
        string framework = Assert.Single(assembly.GetCustomAttributes(typeof(TargetFrameworkAttribute), false).Cast<TargetFrameworkAttribute>()).FrameworkName;
        Assert.StartsWith(".NETCoreApp", framework, StringComparison.Ordinal);
        Add(new { NativePackage.Name, NativePackage.Compatibility.UpstreamVersion, framework }, "PackageInfo", "PackageInfo.NAME", "PackageInfo.REQUIRED_PYTHON");
        JsonElement dirs = root.GetProperty("directories");
        string temporary = Path.Combine(Path.GetTempPath(), "dragons-fundamentals-" + Guid.NewGuid().ToString("N"));
        try
        {
            var layout = await ConstantsMetadataOracleParityTests.CreateRuntimeAsync(Path.Combine(temporary, "runtime"));
            Assert.Equal(dirs.GetProperty("ENERGYPLUS_DIR").GetString(), Path.GetFileName(layout.RootPath));
            Assert.Equal("src/idragon/_data/idd", dirs.GetProperty("IDD_DIR").GetString());
            Assert.Equal("Energy+.idd", Path.GetFileName(layout.IddPath));
            Assert.True(File.Exists(layout.IddPath));
            Assert.Equal("src/idragon/_data/profile", dirs.GetProperty("PROFILE_DIR").GetString());
            var profile = new Dragons.InvisibleDragon.Profile.Profile(new EntityId("EXAMPLE"), "Example profile");
            Assert.Equal("Example profile", profile.Name);
            Add(new { root = Path.GetFileName(layout.RootPath), idd = Path.GetFileName(layout.IddPath), profile.Name },
                "Directory", "Directory.ENERGYPLUS_DIR", "Directory.IDD_DIR", "Directory.PROFILE_DIR");
        }
        finally
        {
            if (Directory.Exists(temporary))
            {
                Directory.Delete(temporary, recursive: true);
            }
        }

        var terrainCases = new List<object>();
        foreach (JsonElement c in root.GetProperty("terrain").EnumerateArray())
        {
            string raw = c.GetProperty("value").GetString()!;
            var terrain = Enum.Parse<Terrain>(raw);
            var model = new EnergyModel("Terrain token", [], terrain: terrain);
            string token = Assert.Single(model.ToIdfDocument()["Building"])[2];
            string member = c.GetProperty("name").GetString()!;
            Assert.Equal(raw, token);
            Assert.Equal(raw, c.GetProperty("stored").GetString());
            string pythonText = c.GetProperty("rendered").GetString()!;
            Assert.Equal("Terrain." + member, pythonText);
            Assert.Equal(terrain, model.Terrain);
            var observation = new { member, raw, native = token, python_rendered = pythonText };
            terrainCases.Add(observation);
            Add(observation, "Terrain." + member);
        }
        Assert.Equal(Enum.GetValues<Terrain>().Length, terrainCases.Count);
        Add(terrainCases, "Terrain");

        IdfDocument defaultsDoc = EnergyModel.CreateDefaultIdfDocument();
        JsonElement rows = root.GetProperty("default_rows");
        Assert.Equal(rows.GetArrayLength(), defaultsDoc.Count);
        var verifiedRows = new List<object>();
        for (int i = 0; i < defaultsDoc.Count; i++)
        {
            IdfObject o = defaultsDoc[i];
            JsonElement row = rows[i];
            Assert.Equal(row.GetProperty("type").GetString(), o.ObjectType);
            JsonElement values = row.GetProperty("fields");
            Assert.Equal(values.GetArrayLength(), o.Count);
            for (int j = 0; j < o.Count; j++)
            {
                if (values[j].ValueKind == JsonValueKind.Number)
                {
                    Assert.Equal(values[j].GetDouble(), double.Parse(o[j], CultureInfo.InvariantCulture));
                }
                else
                {
                    Assert.Equal(values[j].GetString() ?? "", o[j]);
                }
            }
            verifiedRows.Add(new { type = o.ObjectType, fields = o.Fields.Select(f => f.Value).ToArray() });
        }
        Add(verifiedRows, "EnergyModel.create_default_idf");

        Assert.Equal(35, observations.Count);
        foreach (JsonProperty group in root.GetProperty("symbols").EnumerateObject())
        {
            foreach (JsonProperty symbol in group.Value.EnumerateObject())
            {
                if (symbol.Name == "SpecialTag")
                {
                    Assert.Empty(root.GetProperty("special_tags").EnumerateArray());
                    continue;
                }
                string hash = symbol.Value.GetString()!;
                TrustedEvidenceRecorder.Record("idragon-fundamental-" + symbol.Name.Replace('.', '-').Replace("_", "").ToLowerInvariant() + "-" + hash[7..15],
                    typeof(MainIdragonFundamentalTests).FullName + "." + nameof(ComparesSettingsVersionsMetadataTerrainAndDefaultIdf),
                    "not_applicable", new { path = group.Name, symbol = symbol.Name, symbol_hash = hash, fixture_sha256 = fixtureHash, actual = observations[symbol.Name] });
            }
        }
    }
}
