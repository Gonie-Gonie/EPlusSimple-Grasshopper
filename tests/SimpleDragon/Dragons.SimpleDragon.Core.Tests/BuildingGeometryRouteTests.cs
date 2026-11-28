using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dragons.UpstreamTracker;
using Dragon = Dragons.InvisibleDragon.Shape;

namespace Dragons.SimpleDragon.Tests;

public sealed class BuildingGeometryRouteTests
{
    private static readonly char[] SymbolSeparators = { '.', '_' };

    [Fact]
    public void ReadsAndConvertsTheCurrentBuildingGeometry()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "upstream", "main.lock.json")))
            root = root.Parent;
        Assert.NotNull(root);
        string repository = root.FullName;
        using var file = File.OpenRead(Path.Combine(repository, "fixtures", "reference",
            "python-" + PackageInfo.Compatibility.UpstreamVersion, "building-geometry-routes.json.gz"));
        using var stream = new GZipStream(file, CompressionMode.Decompress);
        using var fixture = JsonDocument.Parse(stream);
        JsonElement oracle = fixture.RootElement;
        string commit = Text(oracle, "upstream_commit");
        Assert.Equal(PackageInfo.Compatibility.UpstreamCommit, commit);
        var observations = new Dictionary<string, List<object>>(StringComparer.Ordinal);
        foreach (JsonElement item in oracle.GetProperty("models").EnumerateArray())
        {
            string input = Text(item, "file");
            string path = Path.Combine(repository, input);
            Assert.Equal(Text(item, "sha256"), Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant());
            GreenRetrofitModel model = GrmReader.ReadFile(path).RequireModel();
            Assert.Equal(Text(item, "name"), model.Name);
            JsonElement[] zones = item.GetProperty("zones").EnumerateArray().ToArray();
            Assert.Equal(zones.Length, model.Zones.Count);
            for (int i = 0; i < zones.Length; i++)
            {
                JsonElement expected = zones[i];
                Zone zone = model.Zones[i];
                Assert.Equal(Text(expected, "id"), zone.Id.Value);
                Assert.Equal(Text(expected, "name"), zone.Name);
                Assert.Equal(expected.GetProperty("height").GetDouble(), zone.Height);
                Assert.Equal(Strings(expected, "supplies"), zone.SupplySystems.Select(x => x.Id.Value));
                Observe("Zone.ID", zone.Id.Value);
                Observe("Zone.height", zone.Height);
                Observe("Zone.supply_systems", zone.SupplySystems.Select(x => x.Id.Value).ToArray());
                JsonElement[] surfaces = expected.GetProperty("surfaces").EnumerateArray().ToArray();
                Assert.Equal(surfaces.Length, zone.Surfaces.Count);
                for (int j = 0; j < surfaces.Length; j++)
                    CheckSurface(surfaces[j], zone.Surfaces[j]);
                foreach (string symbol in new[] { "Zone", "Zone.__init__", "Zone.from_json" })
                    Observe(symbol, new { input, zone = expected });
            }
            var parsed = new { input, name = model.Name, zones = zones.Select(z => Text(z, "id")).ToArray() };
            foreach (string symbol in new[] { "GreenRetrofitModel", "GreenRetrofitModel.__init__", "GreenRetrofitModel.from_grjson" })
                Observe(symbol, parsed);

            JsonElement resources = item.GetProperty("unique");
            CompareResources("get_unique_fenestration_constructions", "fenestration_constructions", model.GetUniqueFenestrationConstructions().Keys);
            CompareResources("get_unique_surface_constructions", "surface_constructions", model.GetUniqueSurfaceConstructions().Keys);
            CompareResources("get_unique_materials", "materials", model.GetUniqueMaterials().Keys);
            CompareResources("get_unique_profiles", "profiles", model.GetUniqueProfiles().Keys);
            CompareResources("source_system", "sources", model.AssignedSourceSystems.Select(s => s.Id.Value));
            foreach (var entry in model.GetUniqueSurfaceConstructions())
            {
                if (entry.Key.StartsWith("$SPECIAL$:", StringComparison.Ordinal))
                    Assert.Null(entry.Value);
                else
                    Assert.Same(model.SurfaceConstructions.Single(c => c.Id.Value == entry.Key), entry.Value);
            }
            foreach (var entry in model.GetUniqueMaterials())
                Assert.Same(model.Materials.Single(m => m.Id.Value == entry.Key), entry.Value);
            foreach (var entry in model.GetUniqueFenestrationConstructions())
                Assert.Same(model.FenestrationConstructions.Single(c => c.Id.Value == entry.Key), entry.Value);
            void CompareResources(string symbol, string property, IEnumerable<string> used)
            {
                string[] distinct = used.ToArray();
                Assert.Equal(distinct.Length, distinct.Distinct(StringComparer.Ordinal).Count());
                Assert.Equal(Strings(resources, property), distinct);
                Observe("GreenRetrofitModel." + symbol, new { input, distinct });
            }

            var converted = GreenRetrofitConverter.Convert(model).RequireEnergyModel();
            var allSurfaces = converted.Zones.SelectMany(zone => zone.Surfaces.Select(surface => (zone, surface)))
                .ToDictionary(x => (x.zone.Name, x.surface.Name), x => x.surface);
            JsonElement[] expectedSurfaces = item.GetProperty("converted").EnumerateArray().ToArray();
            Assert.Equal(expectedSurfaces.Length, allSurfaces.Count);
            var openingIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonElement expected in expectedSurfaces)
            {
                Dragon.Surface surface = allSurfaces[(Text(expected, "zone"), Text(expected, "id"))];
                Assert.Equal(Text(expected, "type"), surface.Type.ToString().ToLowerInvariant());
                Assert.Equal(expected.GetProperty("area").GetDouble(), surface.GrossArea, 8);
                Assert.Equal(expected.GetProperty("adjacent").GetString(), surface.Boundary.AdjacentSurfaceId?.Value);
                string boundary = surface.Boundary.AdjacentSurfaceId is null ? surface.Boundary.Condition.ToString().ToLowerInvariant() : "surface";
                Assert.Equal(Text(expected, "boundary"), boundary);
                JsonElement vertices = expected.GetProperty("vertices");
                Assert.Equal(vertices.GetArrayLength(), surface.Polygon.Vertices.Count);
                for (int j = 0; j < vertices.GetArrayLength(); j++)
                {
                    var native = surface.Polygon.Vertices[j];
                    Assert.Equal(vertices[j][0].GetDouble(), native.X, 8);
                    Assert.Equal(vertices[j][1].GetDouble(), native.Y, 8);
                    Assert.Equal(vertices[j][2].GetDouble(), native.Z, 8);
                }
                JsonElement normal = expected.GetProperty("normal");
                Assert.Equal(normal[0].GetDouble(), surface.Normal.X, 8);
                Assert.Equal(normal[1].GetDouble(), surface.Normal.Y, 8);
                Assert.Equal(normal[2].GetDouble(), surface.Normal.Z, 8);
                JsonElement[] openings = expected.GetProperty("openings").EnumerateArray().Where(o => openingIds.Add(Text(o, "id"))).ToArray();
                Assert.Equal(openings.Length, surface.Openings.Count);
                foreach (JsonElement pair in openings)
                {
                    Dragon.IOpening opening = Assert.Single(surface.Openings, o => o.Id.Value == Text(pair, "id"));
                    Assert.Equal(Text(pair, "kind"), opening.Type.ToString());
                    Assert.Equal(pair.GetProperty("area").GetDouble(), opening.Area, 10);
                    if (opening is Dragon.Door)
                        Observe("Door.to_dragon", new { input, opening = pair });
                }
                Observe("Surface.to_dragon", new { input, surface.Name, surface.GrossArea, boundary, openings });
            }
            Observe("GreenRetrofitModel.to_dragon", new { input, zoneCount = converted.Zones.Count, surfaceCount = allSurfaces.Count });
        }

        GreenRetrofitModel constructorModel = GrmReader.ReadFile(Path.Combine(repository, Text(oracle, "constructor_file"))).RequireModel();
        JsonElement constructors = oracle.GetProperty("constructors");
        Zone templateZone = constructorModel.Zones[0];
        Surface templateWall = templateZone.Surfaces.First(s => s.Type == SurfaceType.Wall && s.BoundaryCondition == SurfaceBoundaryCondition.Outdoors);
        Zone MakeZone() => new(templateZone.Name, templateZone.FloorNumber, templateZone.Height, Array.Empty<Surface>(),
            templateZone.ProfileName, templateZone.Profile, templateZone.LightDensity);
        Surface MakeSurface() => new(templateWall.Name, templateWall.Type, templateWall.BoundaryCondition,
            templateWall.Area, templateWall.Azimuth, templateWall.ConstructionId, templateWall.Construction);
        foreach (var identity in new[] { (name: "Zone", first: MakeZone().Id, second: MakeZone().Id),
                                        (name: "Surface", first: MakeSurface().Id, second: MakeSurface().Id) })
        {
            JsonElement python = constructors.GetProperty("automatic_ids").GetProperty(identity.name);
            Assert.True(python.GetProperty("different_instances").GetBoolean());
            Assert.Equal(identity.first.Value, identity.second.Value);
            Observe(identity.name + ".__init__", new { python, nativeRepeatIsStable = true });
        }
        foreach (JsonElement trial in constructors.GetProperty("openings").EnumerateArray())
        {
            string kind = Text(trial, "kind");
            var construction = constructorModel.FenestrationConstructions.Single(c => c.Id.Value == Text(trial, "construction"));
            Fenestration Create() => new("opening", Enum.Parse<FenestrationType>(kind), 0.75, construction.Id.Value, construction);
            if (trial.GetProperty("accepted").GetBoolean())
                Assert.Same(construction, Create().Construction);
            else
                Assert.Throws<ArgumentException>(Create);
            Observe(kind == "GlassDoor" ? "GlassDoor" : kind + ".construction", trial);
        }
        foreach (JsonElement trial in oracle.GetProperty("boundaries").EnumerateArray())
        {
            JsonObject control = JsonNode.Parse(File.ReadAllText(Path.Combine(repository, Text(oracle, "control"))))!.AsObject();
            string field = Text(trial, "field");
            JsonNode zone = control["building"]!["floors"]![0]!["zones"]![0]!;
            JsonNode subject = field == "height" ? zone : zone["surfaces"]![trial.GetProperty("index").GetInt32()]!;
            subject[field] = JsonNode.Parse(trial.GetProperty("value").GetRawText());
            GrmReadResult actual = GrmReader.Read(control.ToJsonString());
            JsonElement expected = trial.GetProperty("observed");
            Assert.True((expected.ValueKind != JsonValueKind.Null) == actual.Success, trial.GetRawText());
            if (actual.Success)
            {
                Zone checkedZone = actual.RequireModel().Zones[0];
                Surface checkedSurface = checkedZone.Surfaces[trial.GetProperty("index").GetInt32()];
                double? value = field switch { "height" => checkedZone.Height, "area" => checkedSurface.Area, "coolroof_reflectance" => checkedSurface.CoolRoofReflectance, _ => checkedSurface.Azimuth };
                Assert.Equal(expected.GetDouble(), value);
                if (field == "coolroof_reflectance")
                {
                    var physical = GreenRetrofitConverter.Convert(actual.RequireModel()).RequireEnergyModel().Surfaces.Single(s => s.Name == checkedSurface.Id.Value);
                    var material = Assert.IsType<Dragons.InvisibleDragon.Construction.Construction>(physical.Construction).Layers[0].Material;
                    Assert.Equal(trial.GetProperty("outer_layer")[0].GetDouble(), material.SolarAbsorptance);
                    Assert.Equal(trial.GetProperty("outer_layer")[1].GetDouble(), material.ThermalAbsorptance);
                }
            }
            if (field == "coolroof_reflectance") field = "reflectance";
            Observe((field == "height" ? "Zone." : "Surface.") + field, trial);
        }
        foreach ((string symbol, List<object> cases) in observations)
            TrustedEvidenceRecorder.Record("building-route-" + string.Join("-", symbol.ToLowerInvariant().Split(SymbolSeparators, StringSplitOptions.RemoveEmptyEntries)),
                typeof(BuildingGeometryRouteTests).FullName + "." + nameof(ReadsAndConvertsTheCurrentBuildingGeometry),
                "not_applicable", new { commit, symbol, cases });

        void CheckSurface(JsonElement expected, Surface surface)
        {
            Assert.Equal(Text(expected, "id"), surface.Id.Value);
            Assert.Equal(Text(expected, "name"), surface.Name);
            Assert.Equal(Text(expected, "type"), surface.Type.ToString().ToLowerInvariant());
            Assert.Equal(Text(expected, "boundary"), surface.BoundaryCondition.ToString().ToLowerInvariant());
            Assert.Equal(Text(expected, "construction"), ConstructionKey(surface));
            Assert.Equal(expected.GetProperty("area").GetDouble(), surface.Area);
            Assert.Equal(OptionalNumber(expected, "azimuth"), surface.Azimuth);
            Assert.Equal(OptionalNumber(expected, "reflectance"), surface.CoolRoofReflectance);
            Assert.Equal(expected.GetProperty("adjacent").GetString(), surface.AdjacentZoneId);
            foreach ((string symbol, string field) in new[] { ("ID","id"), ("type","type"), ("boundary","boundary"),
                     ("adjacent_zone","adjacent"), ("construction","construction"), ("area","area"), ("azimuth","azimuth"), ("reflectance","reflectance") })
                Observe("Surface." + symbol, new { id = surface.Id.Value, value = expected.GetProperty(field) });
            JsonElement[] openings = expected.GetProperty("openings").EnumerateArray().ToArray();
            Assert.Equal(openings.Length, surface.Fenestrations.Count);
            for (int i = 0; i < openings.Length; i++)
            {
                JsonElement o = openings[i];
                Fenestration actual = surface.Fenestrations[i];
                bool isDoor = actual.Type == FenestrationType.Door;
                string kind = isDoor ? "Door" : "Window";
                Assert.Equal(Text(o, "kind"), kind);
                Assert.Equal(Text(o, "name"), actual.Name);
                Assert.Equal(Text(o, "id"), actual.Id.Value);
                Assert.Equal(o.GetProperty("area").GetDouble(), actual.Area);
                Assert.Equal(Text(o, "construction"), actual.Construction!.Id.Value);
                Assert.Equal(!isDoor, actual.Construction.IsTransparent);
                Assert.Equal(o.GetProperty("blind").GetString(), actual.Blind?.ToString().ToLowerInvariant());
                Observe(kind, o);
                Observe(kind + ".construction", new { actual.Type, id = actual.Construction.Id.Value, actual.Construction.IsTransparent });
                if (isDoor) Observe("Door.from_json", o);
                else
                {
                    Observe("Window.__init__", o);
                    Observe("Window.blind", o);
                    if (actual.Type == FenestrationType.GlassDoor) Observe("GlassDoor", o);
                }
            }
            foreach (string symbol in new[] { "Surface", "Surface.__init__", "Surface.from_json" })
                Observe(symbol, expected);
        }
        void Observe(string symbol, object value)
        {
            if (!observations.TryGetValue(symbol, out var entries))
                observations[symbol] = entries = new List<object>();
            entries.Add(value);
        }
    }

    private static string ConstructionKey(Surface surface) => surface.ConstructionReferenceKind switch
    {
        SurfaceConstructionReferenceKind.CurrentRegulation => "$SPECIAL$:CTSF-CURRENT_REGULATION",
        SurfaceConstructionReferenceKind.Unknown => "$SPECIAL$:CTSF-VINTAGE_REGULATION",
        SurfaceConstructionReferenceKind.Open => "$SPECIAL$:CTSF-OPEN",
        _ => surface.Construction!.Id.Value,
    };

    private static string Text(JsonElement item, string key) => item.GetProperty(key).GetString()!;
    private static string[] Strings(JsonElement item, string key) =>
        item.GetProperty(key).EnumerateArray().Select(x => x.GetString()!).ToArray();
    private static double? OptionalNumber(JsonElement item, string key) =>
        item.GetProperty(key).ValueKind == JsonValueKind.Null ? null : item.GetProperty(key).GetDouble();
}
