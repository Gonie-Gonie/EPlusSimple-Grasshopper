using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dragons.InvisibleDragon.Construction;
using Dragons.UpstreamTracker;

namespace Dragons.SimpleDragon.Tests;

public sealed class CurrentConstructionMarkerTests
{
    [Fact]
    public void ComparesSpecialMarkersBeforeAndAfterModelConversion()
    {
        using Stream fixture = Resource("CurrentConstructionMarkers.json");
        string fhash = Hash(fixture);
        using JsonDocument document = JsonDocument.Parse(fixture);
        JsonElement root = document.RootElement;
        var outputs = root.GetProperty("symbols").EnumerateObject().ToDictionary(s => s.Name, _ => new List<object>(), StringComparer.Ordinal);
        foreach (JsonElement item in root.GetProperty("cases").EnumerateArray())
        {
            string family = item.GetProperty("type").GetString()!;
            string marker = item.GetProperty("marker").GetString()!;
            string id = item.GetProperty("surface").GetString()!;
            using Stream grm = Resource(family == "OpenConstruction" ? "CurrentUsageKitchen.grm" : "CurrentGrrAshrae.grm");
            Assert.Equal(item.GetProperty("model_sha256").GetString(), Hash(grm));
            JsonNode original = JsonNode.Parse(grm)!;
            JsonNode target = Find(original, id);
            target["construction_id"] = marker;
            GreenRetrofitModel model = GrmReader.Read(original.ToJsonString()).RequireModel();
            Surface surface = model.Zones.SelectMany(z => z.Surfaces).Single(s => s.Id.Value == id);
            SurfaceConstructionReferenceKind kind = family switch
            {
                "OpenConstruction" => SurfaceConstructionReferenceKind.Open,
                "VintageConstruction" => SurfaceConstructionReferenceKind.Unknown,
                "CurrentConstruction" => SurfaceConstructionReferenceKind.CurrentRegulation,
                _ => throw new InvalidDataException(family),
            };
            Assert.True(item.GetProperty("same").GetBoolean());
            Assert.True(item.GetProperty("special").GetBoolean());
            Assert.True(item.GetProperty("empty_materials").GetBoolean());
            Assert.True(item.GetProperty("reversed_is_same").GetBoolean());
            Assert.Equal(kind, surface.ConstructionReferenceKind);
            Assert.Null(surface.Construction);
            Surface flip = surface.Flip();
            Assert.Equal(kind, flip.ConstructionReferenceKind);
            Assert.Equal(surface.ConstructionId, flip.ConstructionId);
            Assert.Null(flip.Construction);
            JsonNode written = JsonNode.Parse(GrmWriter.Serialize(model))!;
            Assert.Equal(marker, (string?)Find(written, id)["construction_id"]);
            GreenRetrofitModel again = GrmReader.Read(written.ToJsonString()).RequireModel();
            Assert.Equal(kind, again.Zones.SelectMany(z => z.Surfaces).Single(s => s.Id.Value == id).ConstructionReferenceKind);
            string pythonId = item.GetProperty("id").GetString()!;
            Assert.Equal(SpecialTag.Special.ToString() + AutoIdPrefix.SurfaceConstruction + marker[1..].ToUpperInvariant(), pythonId);
            var converted = GreenRetrofitConverter.Convert(model).RequireEnergyModel();
            var material = converted.Surfaces.Single(s => s.Id.Value == id).Construction;
            JsonElement resolved = item.GetProperty("resolved");
            Assert.Equal(resolved.GetProperty("name").GetString(), material.Name);
            JsonElement direct = item.GetProperty("direct");
            object physical;
            if (kind == SurfaceConstructionReferenceKind.Open)
            {
                AirBoundary air = Assert.IsType<AirBoundary>(material);
                Assert.Equal("AirBoundary", direct.GetProperty("type").GetString());
                Assert.Equal(direct.GetProperty("name").GetString(), air.Name);
                Assert.Equal(direct.GetProperty("ach").GetDouble(), air.AirChangesPerHour);
                physical = new { air.Name, air.AirChangesPerHour };
            }
            else
            {
                Assert.Equal(JsonValueKind.Null, direct.ValueKind);
                var assembly = Assert.IsType<Dragons.InvisibleDragon.Construction.Construction>(material);
                JsonElement layers = resolved.GetProperty("layers");
                Assert.Equal(layers.GetArrayLength(), assembly.Layers.Count);
                for (int i = 0; i < assembly.Layers.Count; i++)
                {
                    Layer layer = assembly.Layers[i];
                    JsonElement expected = layers[i];
                    Assert.Equal(expected.GetProperty("id").GetString(), layer.Material.Name);
                    Assert.Equal(expected.GetProperty("thickness").GetDouble(), layer.ThicknessMetres, 12);
                    Assert.Equal(expected.GetProperty("conductivity").GetDouble(), layer.Material.ConductivityWattsPerMetreKelvin);
                }
                physical = new { assembly.Name, layers = assembly.Layers.Select(l => new { l.Material.Name, l.ThicknessMetres }).ToArray() };
            }
            object observed = new { marker, kind = kind.ToString(), surface.ConstructionId };
            outputs[family].Add(observed);
            outputs[family + ".ID"].Add(new { marker, kind = kind.ToString(), native = surface.ConstructionId, normalized = pythonId });
            outputs[family + ".to_dragon"].Add(physical);
            outputs["SpecialConstruction"].Add(observed);
            outputs["SpecialConstruction.__new__"].Add(new { marker, kind = kind.ToString(), stable_after_roundtrip = true });
            outputs["SpecialConstruction.get_unique_materials"].Add(new { marker, empty_unresolved = surface.Construction is null, resolved = physical });
            outputs["SpecialConstruction.reversed"].Add(new { marker, kind = flip.ConstructionReferenceKind.ToString(), flip.ConstructionId });
        }
        Assert.Equal(13, outputs.Count);
        foreach ((string name, List<object> observations) in outputs)
        {
            Assert.NotEmpty(observations);
            string hash = root.GetProperty("symbols").GetProperty(name).GetString()!;
            string slug = name.Replace("__", "", StringComparison.Ordinal).Replace('.', '-').Replace('_', '-').ToLowerInvariant();
            TrustedEvidenceRecorder.Record($"epsimple-marker-{slug}-{hash.AsSpan(7, 8)}", typeof(CurrentConstructionMarkerTests).FullName + "." + nameof(ComparesSpecialMarkersBeforeAndAfterModelConversion),
                "not_applicable", new { upstream_symbol = name, upstream_symbol_sha256 = hash, fixture_sha256 = fhash, observations });
        }
    }

    private static JsonNode Find(JsonNode model, string id) => model["building"]!["floors"]!.AsArray()
        .SelectMany(f => f!["zones"]!.AsArray()).SelectMany(z => z!["surfaces"]!.AsArray()).Single(s => (string?)s!["id"] == id)!;

    private static Stream Resource(string name) => typeof(CurrentConstructionMarkerTests).Assembly.GetManifestResourceStream(name)!;

    private static string Hash(Stream stream)
    {
        string hash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = 0;
        return hash;
    }
}
