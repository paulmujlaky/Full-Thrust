using System.Runtime.InteropServices;
using System.Text;
using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

public enum PavingKind : byte {

    Asphalt = 0,
    Concrete = 1,
    Gravel = 2,
    Lawn = 3,

    // Drawn by a model of its own, so only plants need to know.
    Building = 4,

}

// How far inside each kind of laid ground a point is, in metres over TerrainPaving.Reach: that is its edge, and zero is a reach or more outside.
public struct Paving {

    public float Asphalt;
    public float Concrete;
    public float Gravel;
    public float Lawn;
    public float Building;

    // Metres inside, negative outside.
    public static float Inside(float stored) => stored - TerrainPaving.Reach;

    // Metres to the nearest ground on which nothing grows, zero on it.
    public readonly float Growth => Math.Max(-Inside(Math.Max(Math.Max(Asphalt, Concrete), Math.Max(Gravel, Building))), 0);

    // Metres to the nearest mown ground, zero on it.
    public readonly float Mown => Math.Max(-Inside(Lawn), 0);

    // 0..1 of ground that is laid and drawn as such, over a few metres of its edge.
    public readonly float Share(float stored, float edge) => stored > 0 ? Math.Clamp(Inside(stored) / edge + 0.5f, 0, 1) : 0;

    // -1..1 of a reach inside. Where none is known it is as far as can be: from orbit the metres it is known in are nothing.
    public static float Near(float stored, float reach) => stored > 0 ? Math.Clamp(Inside(stored) / reach, -1, 1) : -1;

}

// Roads, aprons, lawns and the plans of buildings round the launch sites, as outlines that are sharp at any scale. Written by ModelGen grounds.
public sealed class TerrainPaving {

    // Metres round an outline that it is known in.
    public const float Reach = 32;

    // Metres between samples past which none of it shows.
    private const double Coarsest = 40;

    private const uint Magic = 0x56505446;
    private const int Version = 1;

    private const int Cell = 32;

    // A road has a half-width and one open ring; an area has as many closed ones as it has edges, holes among them.
    public sealed record Shape(PavingKind Kind, float HalfWidth, float2[][] Rings);

    // One place's shapes, x to the east and y to the south in metres on the plane that touches the globe at its middle.
    public sealed record Region(double LatitudeDeg, double LongitudeDeg, IReadOnlyList<Shape> Shapes);

    private readonly record struct Entry(int Shape, int First, int Count, bool Inside);

    private sealed class Sheet {

        public required double3 Up;
        public required double3 East;
        public required double3 South;

        public required int Left;
        public required int Top;
        public required int Across;
        public required int Down;

        public required IReadOnlyList<Shape> Shapes;

        // Where each cell's entries start, and the edges they name.
        public required int[] Starts;
        public required Entry[] Entries;
        public required float4[] Edges;

    }

    private readonly Sheet[] _sheets;
    private readonly double _radius;

    public TerrainPaving(IReadOnlyList<Region> regions, double radius) {

        _radius = radius;
        _sheets = [.. regions.Select(Lay)];

    }

    public static TerrainPaving Load(string path, double radius) {

        using var reader = new BinaryReader(File.OpenRead(path), Encoding.UTF8);

        if (reader.ReadUInt32() != Magic || reader.ReadInt32() != Version) {

            throw new InvalidDataException($"{path} is not a map of paving this version reads. Make it again with tools/fetch-mods.sh.");

        }

        var regions = new Region[reader.ReadInt32()];

        for (var r = 0; r < regions.Length; r++) {

            var (latitude, longitude) = (reader.ReadDouble(), reader.ReadDouble());
            var shapes = new Shape[reader.ReadInt32()];

            for (var s = 0; s < shapes.Length; s++) {

                var (kind, width) = ((PavingKind)reader.ReadByte(), reader.ReadSingle());
                var rings = new float2[reader.ReadInt32()][];

                for (var i = 0; i < rings.Length; i++) {

                    rings[i] = new float2[reader.ReadInt32()];
                    reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(rings[i].AsSpan()));

                }

                shapes[s] = new Shape(kind, width, rings);

            }

            regions[r] = new Region(latitude, longitude, shapes);

        }

        return new TerrainPaving(regions, radius);

    }

    public static void Save(string path, IReadOnlyList<Region> regions) {

        using var writer = new BinaryWriter(File.Create(path), Encoding.UTF8);

        writer.Write(Magic);
        writer.Write(Version);
        writer.Write(regions.Count);

        foreach (var region in regions) {

            writer.Write(region.LatitudeDeg);
            writer.Write(region.LongitudeDeg);
            writer.Write(region.Shapes.Count);

            foreach (var shape in region.Shapes) {

                writer.Write((byte)shape.Kind);
                writer.Write(shape.HalfWidth);
                writer.Write(shape.Rings.Length);

                foreach (var ring in shape.Rings) {

                    writer.Write(ring.Length);
                    writer.Write(MemoryMarshal.AsBytes(ring.AsSpan()));

                }

            }

        }

    }

    // Lays it over a sample of the natural ground, whose neighbours lie a resolution away.
    public void Apply(double3 direction, double resolution, ref TerrainSample sample) {

        if (resolution > Coarsest || sample.Water >= 0.5f) {

            return;

        }

        foreach (var sheet in _sheets) {

            if (double3.Dot(direction, sheet.Up) < 0.999) {

                continue;

            }

            var x = (float)(double3.Dot(direction, sheet.East) * _radius);
            var y = (float)(double3.Dot(direction, sheet.South) * _radius);
            var column = (int)MathF.Floor(x / Cell) - sheet.Left;
            var row = (int)MathF.Floor(y / Cell) - sheet.Top;

            if ((uint)column >= (uint)sheet.Across || (uint)row >= (uint)sheet.Down) {

                continue;

            }

            Measure(sheet, column, row, x, y, (float)resolution * 0.5f, ref sample.Paving);

        }

        ref readonly var paving = ref sample.Paving;

        if (paving.Lawn > 0) {

            var mown = paving.Share(paving.Lawn, Math.Max((float)resolution, 14));

            for (var k = 0; k < GroundShares.Count; k++) {

                sample.Shares[k] *= 1 - mown;

            }

            sample.Shares[(int)GroundKind.Grass] += mown * 0.86f;
            sample.Shares[(int)GroundKind.Bare] += mown * 0.14f;
            sample.Tone = float3.Lerp(sample.Tone, Mown, mown * 0.7f);

        }

        if (paving.Gravel > 0) {

            sample.Tone = float3.Lerp(sample.Tone, Crushed, paving.Share(paving.Gravel, Math.Max((float)resolution, 2)));

        }

        if (paving.Growth < Shade) {

            sample.Canopy *= paving.Growth / Shade;

        }

        if (paving.Mown < Shade) {

            sample.Canopy *= paving.Mown / Shade;

        }

    }

    // What the ground's own colours are multiplied by for grass bleached by the sun, and for crushed rock and shells.
    private static readonly float3 Mown = new(1.6f, 1.28f, 1.12f);
    private static readonly float3 Crushed = new(0.84f, 0.98f, 1.55f);

    // Metres over which a wood's crowns close beside open ground.
    private const float Shade = 7;

    private static void Measure(Sheet sheet, int column, int row, float x, float y, float half, ref Paving paving) {

        var cell = row * sheet.Across + column;
        var (middleX, middleY) = ((sheet.Left + column + 0.5f) * Cell, (sheet.Top + row + 0.5f) * Cell);

        for (var e = sheet.Starts[cell]; e < sheet.Starts[cell + 1]; e++) {

            var entry = sheet.Entries[e];
            var shape = sheet.Shapes[entry.Shape];
            var least = Reach * Reach * 16f;
            var inside = entry.Inside;

            for (var i = entry.First; i < entry.First + entry.Count; i++) {

                var edge = sheet.Edges[i];
                var (alongX, alongY) = (edge.Z - edge.X, edge.W - edge.Y);
                var (offX, offY) = (x - edge.X, y - edge.Y);
                var t = Math.Clamp((offX * alongX + offY * alongY) / MathF.Max(alongX * alongX + alongY * alongY, 1e-9f), 0, 1);
                var (gapX, gapY) = (offX - alongX * t, offY - alongY * t);

                least = MathF.Min(least, gapX * gapX + gapY * gapY);

                // The way to the cell's middle, whose side is known, never leaves the cell, so whatever it crosses is listed here.
                if (shape.HalfWidth <= 0 && Crosses(x, y, middleX, middleY, edge)) {

                    inside = !inside;

                }

            }

            var distance = MathF.Sqrt(least);
            var depth = shape.HalfWidth > 0 ? shape.HalfWidth - distance - MathF.Max(half - shape.HalfWidth, 0) : inside ? distance : -distance;
            var stored = Math.Clamp(depth + Reach, 0, 2 * Reach);

            switch (shape.Kind) {

                case PavingKind.Asphalt: paving.Asphalt = MathF.Max(paving.Asphalt, stored); break;
                case PavingKind.Concrete: paving.Concrete = MathF.Max(paving.Concrete, stored); break;
                case PavingKind.Gravel: paving.Gravel = MathF.Max(paving.Gravel, stored); break;
                case PavingKind.Lawn: paving.Lawn = MathF.Max(paving.Lawn, stored); break;
                default: paving.Building = MathF.Max(paving.Building, stored); break;

            }

        }

    }

    private static bool Crosses(float ax, float ay, float bx, float by, float4 edge) {

        static float Side(float ax, float ay, float bx, float by, float px, float py) => (bx - ax) * (py - ay) - (by - ay) * (px - ax);

        return Side(ax, ay, bx, by, edge.X, edge.Y) >= 0 != Side(ax, ay, bx, by, edge.Z, edge.W) >= 0
            && Side(edge.X, edge.Y, edge.Z, edge.W, ax, ay) >= 0 != Side(edge.X, edge.Y, edge.Z, edge.W, bx, by) >= 0;

    }

    // Sorts a region's edges into cells.
    private static Sheet Lay(Region region) {

        var up = TerrainSites.Direction(region.LatitudeDeg * Math.PI / 180, region.LongitudeDeg * Math.PI / 180);
        var frame = TerrainSites.Frame(up, 0);
        var points = region.Shapes.SelectMany(s => s.Rings).SelectMany(r => r).ToArray();
        var margin = Reach + region.Shapes.Max(s => s.HalfWidth);

        var left = (int)MathF.Floor((points.Min(p => p.X) - margin) / Cell);
        var top = (int)MathF.Floor((points.Min(p => p.Y) - margin) / Cell);
        var across = (int)MathF.Floor((points.Max(p => p.X) + margin) / Cell) - left + 1;
        var down = (int)MathF.Floor((points.Max(p => p.Y) + margin) / Cell) - top + 1;

        var cells = new List<(int Cell, Entry Entry)>();
        var edges = new List<float4>();
        var near = new Dictionary<int, List<float4>>();

        for (var s = 0; s < region.Shapes.Count; s++) {

            var shape = region.Shapes[s];
            var closed = shape.HalfWidth <= 0;

            near.Clear();

            foreach (var ring in shape.Rings) {

                for (var i = 0; i < ring.Length - (closed ? 0 : 1); i++) {

                    var (a, b) = (ring[i], ring[(i + 1) % ring.Length]);
                    var edge = new float4(a.X, a.Y, b.X, b.Y);
                    var reach = Reach + shape.HalfWidth;

                    for (var row = Row(MathF.Min(a.Y, b.Y) - reach); row <= Row(MathF.Max(a.Y, b.Y) + reach); row++) {

                        for (var column = Column(MathF.Min(a.X, b.X) - reach); column <= Column(MathF.Max(a.X, b.X) + reach); column++) {

                            var middle = new float2((left + column + 0.5f) * Cell, (top + row + 0.5f) * Cell);

                            if (Distance(middle, a, b) > reach + Cell * 0.7072f) {

                                continue;

                            }

                            if (!near.TryGetValue(row * across + column, out var list)) {

                                near[row * across + column] = list = [];

                            }

                            list.Add(edge);

                        }

                    }

                }

            }

            foreach (var (cell, list) in near) {

                cells.Add((cell, new Entry(s, edges.Count, list.Count, closed && Holds(shape.Rings, new float2((left + cell % across + 0.5f) * Cell, (top + cell / across + 0.5f) * Cell)))));
                edges.AddRange(list);

            }

            if (!closed) {

                continue;

            }

            // Cells wholly inside, far from any edge.
            var ringed = shape.Rings.SelectMany(r => r).ToArray();

            for (var row = Row(ringed.Min(p => p.Y)); row <= Row(ringed.Max(p => p.Y)); row++) {

                for (var column = Column(ringed.Min(p => p.X)); column <= Column(ringed.Max(p => p.X)); column++) {

                    var cell = row * across + column;

                    if (!near.ContainsKey(cell) && Holds(shape.Rings, new float2((left + column + 0.5f) * Cell, (top + row + 0.5f) * Cell))) {

                        cells.Add((cell, new Entry(s, 0, 0, true)));

                    }

                }

            }

        }

        var starts = new int[across * down + 1];

        foreach (var (cell, _) in cells) {

            starts[cell + 1]++;

        }

        for (var i = 1; i < starts.Length; i++) {

            starts[i] += starts[i - 1];

        }

        return new Sheet {

            Up = up,
            East = frame * double3.UnitX,
            South = frame * double3.UnitZ,

            Left = left,
            Top = top,
            Across = across,
            Down = down,

            Shapes = region.Shapes,
            Starts = starts,
            Entries = [.. cells.OrderBy(c => c.Cell).Select(c => c.Entry)],
            Edges = [.. edges],

        };

        int Column(float x) => Math.Clamp((int)MathF.Floor(x / Cell) - left, 0, across - 1);

        int Row(float y) => Math.Clamp((int)MathF.Floor(y / Cell) - top, 0, down - 1);

    }

    private static float Distance(float2 p, float2 a, float2 b) {

        var along = b - a;
        var t = Math.Clamp(float2.Dot(p - a, along) / MathF.Max(float2.Dot(along, along), 1e-9f), 0, 1);

        return (p - a - along * t).Length();

    }

    private static bool Holds(float2[][] rings, float2 p) {

        var inside = false;

        foreach (var ring in rings) {

            for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++) {

                if (ring[i].Y > p.Y != ring[j].Y > p.Y && p.X < (ring[j].X - ring[i].X) * (p.Y - ring[i].Y) / (ring[j].Y - ring[i].Y) + ring[i].X) {

                    inside = !inside;

                }

            }

        }

        return inside;

    }

}
