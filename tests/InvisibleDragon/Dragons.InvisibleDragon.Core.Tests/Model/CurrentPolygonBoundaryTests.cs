using System.Security.Cryptography;
using System.Text.Json;
using Dragons.BuildingEnergy.Contracts;
using Dragons.InvisibleDragon.Construction;
using Dragons.InvisibleDragon.Shape;
using Dragons.UpstreamTracker;

namespace Dragons.InvisibleDragon.Tests.Model;

public sealed class CurrentPolygonBoundaryTests
{
    [Fact]
    public void ComparesCurrentGeometryWindingAndReciprocalBoundaries()
    {
        using Stream stream = typeof(CurrentPolygonBoundaryTests).Assembly.GetManifestResourceStream("CurrentPolygonBoundaries.json")!;
        string fixtureHash = "sha256:" + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = 0;
        using JsonDocument fixture = JsonDocument.Parse(stream);
        JsonElement root = fixture.RootElement;
        var observed = root.GetProperty("symbols").EnumerateObject().ToDictionary(s => s.Name, _ => new List<object>(), StringComparer.Ordinal);
        JsonElement vertex = root.GetProperty("vertex");
        Vertex before = Point(vertex.GetProperty("before"));
        Vertex after = Point(vertex.GetProperty("after"));
        Assert.NotEqual(before.X, after.X);
        Assert.Null(typeof(Vertex).GetProperty(nameof(Vertex.X))!.SetMethod);
        Assert.Throws<ArgumentOutOfRangeException>(() => new Vertex(double.NaN, 0, 0));
        observed["Vertex"].Add(new { before = Coordinates(before), after = Coordinates(after), invalid_rejected = true });

        foreach (JsonElement item in root.GetProperty("coplanarity").EnumerateArray())
        {
            string name = item.GetProperty("name").GetString()!;
            bool result = Vertex.AreCoplanar(item.GetProperty("input").EnumerateArray().Select(Point));
            bool python = item.GetProperty("result").GetProperty("value").GetBoolean();
            if (name == "threshold")
            {
                Assert.False(python);
                Assert.True(result);
            }
            else if (name == "collinear-first")
            {
                Assert.True(python);
                Assert.False(result);
            }
            else
                Assert.Equal(python, result);
            observed["Vertex.are_coplanar"].Add(new { name, result });
        }

        foreach (JsonElement item in root.GetProperty("polygons").EnumerateArray())
        {
            string name = item.GetProperty("name").GetString()!;
            Vertex[] points = item.GetProperty("input").EnumerateArray().Select(Point).ToArray();
            JsonElement expected = item.GetProperty("result");
            if (name is "warped" or "two" or "crossed" or "collinear")
            {
                if (name is "crossed" or "collinear")
                    Assert.Equal(0d, expected.GetProperty("value").GetProperty("area").GetDouble());
                else
                    Assert.Equal("ValueError", expected.GetProperty("error").GetString());
                Assert.Throws<ArgumentException>(() => Make(name, points));
                observed["Surface"].Add(new { name, rejected = true });
                continue;
            }
            JsonElement facts = expected.GetProperty("value");
            Surface surface = Make(name, points);
            Assert.True(facts.GetProperty("same_coordinates").GetBoolean());
            points[0] = new Vertex(100, 200, 300);
            Assert.NotEqual(points[0], surface.Polygon.Vertices[0]);
            JsonElement expectedPoints = facts.GetProperty("points");
            Assert.Equal(expectedPoints.GetArrayLength(), surface.Polygon.Vertices.Count);
            for (int index = 0; index < expectedPoints.GetArrayLength(); index++)
                Assert.Equal(Point(expectedPoints[index]), surface.Polygon.Vertices[index]);
            double area = facts.GetProperty("area").GetDouble();
            Vertex pythonNormal = Point(facts.GetProperty("normal"));
            int sign = name == "reflex" ? -1 : 1;
            Assert.Equal(area * sign, surface.GrossArea, 12);
            Assert.Equal(pythonNormal.X * sign, surface.Normal.X, 12);
            Assert.Equal(pythonNormal.Y * sign, surface.Normal.Y, 12);
            Assert.Equal(pythonNormal.Z * sign, surface.Normal.Z, 12);
            object areaFact = new { name, area = surface.GrossArea };
            object normal = new { name, normal = new[] { surface.Normal.X, surface.Normal.Y, surface.Normal.Z } };
            object loop = new { name, vertices = surface.Polygon.Vertices.Select(Coordinates).ToArray() };
            observed["Surface"].Add(new { areaFact, normal, loop });
            observed["Surface.area"].Add(areaFact);
            observed["Surface.normal"].Add(normal);
            observed["Surface.vertex"].Add(loop);
        }
        Vertex[] rectangle = root.GetProperty("polygons")[0].GetProperty("input").EnumerateArray().Select(Point).ToArray();
        Surface first = Make("first", rectangle);
        foreach (JsonElement item in root.GetProperty("subsurfaces").EnumerateArray())
        {
            double area = item.GetProperty("area").GetDouble();
            JsonElement result = item.GetProperty("result");
            if (area <= 0 || area >= first.GrossArea)
            {
                if (area == 0 || area == first.GrossArea)
                    Assert.Equal(rectangle.Length, result.GetProperty("value").GetArrayLength());
                else
                    Assert.Equal("ValueError", result.GetProperty("error").GetString());
                Assert.Throws<ArgumentOutOfRangeException>(() => first.CreateCenteredSubsurface(area));
                observed["Surface.get_subsurface"].Add(new { area, rejected = true });
            }
            else
            {
                PlanarPolygon opening = first.CreateCenteredSubsurface(area);
                Assert.Equal(area, opening.Area, 12);
                JsonElement coordinates = result.GetProperty("value");
                for (int i = 0; i < opening.Vertices.Count; i++)
                    Assert.True(opening.Vertices[i].AlmostEquals(Point(coordinates[i]), 1e-10d));
                observed["Surface.get_subsurface"].Add(new { area, coordinates = opening.Vertices.Select(Coordinates).ToArray() });
            }
        }
        JsonElement adj = root.GetProperty("adjacency");
        Assert.True(adj.GetProperty("reciprocal").GetBoolean());
        Assert.True(adj.GetProperty("unlinked").GetBoolean());
        Assert.True(adj.GetProperty("stale_reverse").GetBoolean());
        Assert.True(adj.GetProperty("self_link").GetBoolean());
        Surface second = Make("second", rectangle.Reverse());
        SurfaceAdjacencyPair pair = SurfaceAdjacency.Match(first, second);
        Assert.Equal(pair.First.Id, pair.Second.Boundary.AdjacentSurfaceId);
        Assert.Equal(pair.Second.Id, pair.First.Boundary.AdjacentSurfaceId);
        Assert.Null(first.Boundary.AdjacentSurfaceId);
        RecordBoundary("match", pair.First);
        RecordBoundary("ground-unlinked", pair.First.WithBoundary(SurfaceBoundary.Ground));
        Assert.Throws<ArgumentException>(() => SurfaceAdjacency.Match(first, first));
        observed["Surface.adjacent"].Add(new { self_rejected = true });
        observed["Surface.boundary"].Add(new { self_rejected = true });
        foreach ((string name, List<object> observations) in observed)
        {
            Assert.NotEmpty(observations);
            string hash = root.GetProperty("symbols").GetProperty(name).GetString()!;
            string slug = name.Replace('.', '-').Replace('_', '-').ToLowerInvariant();
            TrustedEvidenceRecorder.Record($"idragon-polygon-{slug}-{hash.AsSpan(7, 8)}", typeof(CurrentPolygonBoundaryTests).FullName + "." + nameof(ComparesCurrentGeometryWindingAndReciprocalBoundaries),
                "not_applicable", new { upstream_symbol = name, upstream_symbol_sha256 = hash, fixture_sha256 = fixtureHash, observations });
        }

        void RecordBoundary(string label, Surface surface)
        {
            object result = new { label, condition = surface.Boundary.Condition.ToString(), adjacent = surface.Boundary.AdjacentSurfaceId?.Value };
            observed["Surface.boundary"].Add(result);
            observed["Surface.adjacent"].Add(result);
        }
    }

    private static Vertex Point(JsonElement value) => new(value[0].GetDouble(), value[1].GetDouble(), value[2].GetDouble());

    private static double[] Coordinates(Vertex p) => [p.X, p.Y, p.Z];

    private static Surface Make(string name, IEnumerable<Vertex> vertices) => new(new EntityId(name), name, SurfaceType.Wall,
        new NoMassConstruction("wall", 1.2d), SurfaceBoundary.Outdoors, new PlanarPolygon(vertices));
}
