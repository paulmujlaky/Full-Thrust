using System.Globalization;
using System.Text.Json;
using Brutal.Numerics;
using FullThrust.Core.Space;
using FullThrust.Core.Terrain;

namespace FullThrust.ModelGen.Grounds;

// One thing off the map: its outlines as metres east and south of the region's middle, and its tags.
public sealed class MapFeature {

    public required long Id { get; init; }

    public required IReadOnlyDictionary<string, string> Tags { get; init; }

    // A node has one ring of one point; a relation as many as it has members, holes among them.
    public required float2[][] Rings { get; init; }

    public float2[] Outline => Rings[0];

    public bool Closed => Outline.Length > 3 && (Outline[0] - Outline[^1]).Length() < 0.05f;

    public string this[string tag] => Tags.GetValueOrDefault(tag, "");

    public float? Number(string tag) => float.TryParse(this[tag].Split(' ', 'm')[0], CultureInfo.InvariantCulture, out var value) ? value : null;

}

// The plane that touches the globe at a region's middle, on which maps are read and models drawn.
public sealed class MapPlane {

    private readonly double3 _up;
    private readonly double _radius;

    public MapPlane(double latitudeDeg, double longitudeDeg, double radius) {

        _radius = radius;
        _up = TerrainSites.Direction(latitudeDeg * Math.PI / 180, longitudeDeg * Math.PI / 180);
        Frame = TerrainSites.Frame(_up, 0);

    }

    public doubleQuat Frame { get; }

    public float2 Place(double latitudeDeg, double longitudeDeg) => Place(TerrainSites.Direction(latitudeDeg * Math.PI / 180, longitudeDeg * Math.PI / 180));

    public float2 Place(double3 direction) {

        var local = doubleQuat.Conjugate(Frame) * (direction * _radius);

        return new float2((float)local.X, (float)local.Z);

    }

    public double3 Direction(float2 place) {

        var (x, z) = (place.X / _radius, place.Y / _radius);

        return Frame * new double3(x, Math.Sqrt(1 - x * x - z * z), z);

    }

    // A point so many metres over the sea, on the globe rather than the plane.
    public float3 Point(float2 place, double height) {

        var local = doubleQuat.Conjugate(Frame) * (Direction(place) * (_radius + height)) - new double3(0, _radius, 0);

        return SpaceMath.ToFloat(local);

    }

}

public static class MapReader {

    // Everything in an answer of the Overpass API that has a place.
    public static List<MapFeature> Read(string path, MapPlane plane) {

        using var document = JsonDocument.Parse(File.ReadAllBytes(path));

        var features = new List<MapFeature>();

        foreach (var element in document.RootElement.GetProperty("elements"u8).EnumerateArray()) {

            var tags = new Dictionary<string, string>();

            if (element.TryGetProperty("tags"u8, out var written)) {

                foreach (var tag in written.EnumerateObject()) {

                    tags[tag.Name] = tag.Value.GetString() ?? "";

                }

            }

            var rings = element.GetProperty("type"u8).GetString() switch {

                "node" => [[Point(element)]],
                "way" => [Line(element)],
                _ => Assemble([.. element.GetProperty("members"u8).EnumerateArray().Where(m => m.TryGetProperty("geometry"u8, out _)).Select(m => (m.GetProperty("role"u8).GetString() == "inner", Line(m)))]),

            };

            if (rings.Length > 0 && rings[0].Length > 0) {

                features.Add(new MapFeature { Id = element.GetProperty("id"u8).GetInt64(), Tags = tags, Rings = rings });

            }

        }

        return features;

        float2 Point(JsonElement at) => plane.Place(at.GetProperty("lat"u8).GetDouble(), at.GetProperty("lon"u8).GetDouble());

        float2[] Line(JsonElement of) => [.. of.GetProperty("geometry"u8).EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Object).Select(Point)];

    }

    // Joins a relation's lines end to end into rings, those round it first.
    private static float2[][] Assemble(List<(bool Inner, float2[] Points)> lines) {

        var rings = new List<(bool Inner, float2[] Points)>();

        while (lines.Count > 0) {

            var (inner, points) = lines[0];

            lines.RemoveAt(0);

            for (var joined = true; joined && (points[0] - points[^1]).Length() > 0.05f;) {

                joined = false;

                for (var i = 0; i < lines.Count && !joined; i++) {

                    var next = lines[i].Points;

                    if (lines[i].Inner != inner) {

                        continue;

                    }

                    if ((next[^1] - points[^1]).Length() < 0.05f) {

                        next = [.. next.Reverse()];

                    }

                    if ((next[0] - points[^1]).Length() < 0.05f) {

                        points = [.. points, .. next.Skip(1)];
                        lines.RemoveAt(i);
                        joined = true;

                    }

                }

            }

            rings.Add((inner, points));

        }

        return [.. rings.OrderBy(r => r.Inner).Select(r => r.Points)];

    }

}
