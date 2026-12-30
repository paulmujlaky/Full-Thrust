using System.Runtime.InteropServices;
using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// Chunk-local vertex: position relative to the chunk centre in the body-fixed frame, packed sRGB albedo with roughness in alpha.
[StructLayout(LayoutKind.Sequential)]
public struct TerrainVertex {

    public float3 Position;
    public float3 Normal;
    public uint Color;

    // TerrainWeights for channels 0-3 and 4-7, as unorm bytes.
    public uint Materials0;
    public uint Materials1;

    // x: signed metres above the nearest water before clamping, so the shader can draw the shoreline between vertices; y: metres across the ground to that water's edge.
    public float2 Shore;

    // What to add to reach the parent chunk's surface here: the vertex shader blends towards it with distance, so levels never pop or crack.
    public float3 MorphPosition;
    public float3 MorphNormal;
    public float2 MorphShore;

    // Unorm bytes from GroundHorizon: open sky and rock supply here, then both on the parent's surface.
    public uint Ground;

    // The TerrainCover class here, for ground scatter, then a byte each of how far laid and mown ground are, in steps of an eighth of a metre, and of moisture.
    public uint Cover;

    // Metres of the nearest water surface: zero for the sea.
    public float WaterLevel;

}

// One quadtree chunk: a grid plus skirts hiding cracks between levels. One builder per thread; Build does not allocate.
public sealed class TerrainChunkBuilder {

    public const int Quads = 32;
    public const int Side = Quads + 1;
    public const int GridVertices = Side * Side;
    public const int VertexCount = GridVertices + 4 * Side;

    private const int Border = Side + 2;

    // The parent's vertices under this chunk: every second vertex, plus one ring for normals.
    private const int ParentSide = Quads / 2 + 1;
    private const int ParentBorder = ParentSide + 2;

    public static readonly ushort[] Indices = BuildIndices();

    // The grid comes first in Indices; the skirts follow.
    public const int GridIndexCount = Quads * Quads * 6;

    private readonly double3[] _positions = new double3[Border * Border];
    private readonly double3[] _directions = new double3[Border * Border];
    private readonly TerrainSample[] _samples = new TerrainSample[Border * Border];

    private readonly double3[] _parentPositions = new double3[ParentBorder * ParentBorder];
    private readonly double3[] _parentNormals = new double3[ParentSide * ParentSide];
    private readonly double[] _parentHeights = new double[ParentBorder * ParentBorder];
    private readonly TerrainSample[] _parentSamples = new TerrainSample[ParentBorder * ParentBorder];

    private readonly GroundHorizon _horizon = new();

    // Vertices farther apart than this leave the sea's edge to the ground's textures: beside it they duck under the sea, which is drawn wherever those say water.
    private const double CoarseShore = 30;
    private const double Ducked = -0.6;

    public TerrainBounds Build(ITerrain terrain, TerrainPalette palette, double radius, in TerrainNode node, Span<TerrainVertex> output) {

        var step = node.Size / Quads;
        var edge = CubeSphere.EdgeLength(node, radius);
        var resolution = edge / Quads;
        var ocean = terrain.HasOcean;
        var mean = 0.0;

        for (var gy = 0; gy < Border; gy++) {

            for (var gx = 0; gx < Border; gx++) {

                var i = gy * Border + gx;
                var direction = CubeSphere.Direction(node.Face, node.U0 + (gx - 1) * step, node.V0 + (gy - 1) * step);
                var sample = terrain.Sample(direction, resolution);
                var height = ocean ? Mesh(sample, resolution) : sample.Height;

                _directions[i] = direction;
                _samples[i] = sample;
                _positions[i] = direction * (radius + height);

                mean += height;

            }

        }

        var center = CubeSphere.Center(node) * (radius + mean / (Border * Border));
        var skirt = edge * 0.02 + 2;
        var extent = 0.0;

        for (var y = 0; y < Side; y++) {

            for (var x = 0; x < Side; x++) {

                var i = (y + 1) * Border + x + 1;
                var direction = _directions[i];
                var sample = _samples[i];

                var tangent = _positions[i + 1] - _positions[i - 1];
                var bitangent = _positions[i + Border] - _positions[i - Border];
                var normal = double3.Normalize(double3.Cross(tangent, bitangent));

                if (double3.Dot(normal, direction) < 0) {

                    normal = -normal;

                }

                var slope = (float)(1 - double3.Dot(normal, direction));
                var surface = palette.Surface(sample, direction, slope, out var weights);
                var local = _positions[i] - center;

                output[y * Side + x] = new TerrainVertex {

                    Position = ToFloat(local),
                    Normal = ToFloat(normal),

                    Color = Pack(surface),
                    Materials0 = weights.Pack(0),
                    Materials1 = weights.Pack(4),

                    Shore = new float2((float)Shoreline(sample, ocean), Math.Max(sample.ShoreDistance, 0)),
                    WaterLevel = (float)sample.WaterLevel,

                    Cover = (uint)sample.Cover | Eighths(sample.Paving.Growth) << 8 | Eighths(sample.Paving.Mown) << 16 | (uint)MathF.Round(Math.Clamp((float)sample.Moisture, 0, 1) * 255) << 24,

                };

                extent = Math.Max(extent, local.Length());

            }

        }

        if (node.Level > 0) {

            Morph(terrain, radius, node, center, output);

        }

        if (ocean && OpenSea(_samples) && OpenSea(_parentSamples)) {

            GroundHorizon.Fill(output[..GridVertices], new float2(1, 0));

        } else {

            _horizon.Measure(terrain, radius, node, _samples, _parentSamples, output[..GridVertices]);

        }

        for (var k = 0; k < Side; k++) {

            Skirt(output, 0, k, EdgeIndex(0, k), center, skirt);
            Skirt(output, 1, k, EdgeIndex(1, k), center, skirt);
            Skirt(output, 2, k, EdgeIndex(2, k), center, skirt);
            Skirt(output, 3, k, EdgeIndex(3, k), center, skirt);

        }

        return new TerrainBounds(center, extent + skirt);

    }

    private static uint Eighths(float metres) => (uint)Math.Min(metres * 8, 255);

    private static bool OpenSea(ReadOnlySpan<TerrainSample> samples) {

        foreach (ref readonly var sample in samples) {

            if (sample.Ocean < 1 || sample.ShoreDistance > -GroundHorizon.Offshore) {

                return false;

            }

        }

        return true;

    }

    // What the mesh shows with its vertices so many metres apart.
    private static double Mesh(in TerrainSample sample, double resolution) {

        if (resolution >= CoarseShore && sample.Water < 0.5f && sample.WaterLevel == 0 && sample.ShoreDistance < 1.2 * resolution && sample.Height < 0.05 * resolution) {

            return Ducked;

        }

        return TerrainExtensions.Mesh(sample);

    }

    // Samples the parent's surface at its own resolution and stores, per vertex, the step onto it.
    private void Morph(ITerrain terrain, double radius, in TerrainNode node, double3 center, Span<TerrainVertex> output) {

        var step = node.Size / Quads;
        var resolution = CubeSphere.EdgeLength(node, radius) / Quads * 2;
        var ocean = terrain.HasOcean;

        for (var py = 0; py < ParentBorder; py++) {

            for (var px = 0; px < ParentBorder; px++) {

                var direction = CubeSphere.Direction(node.Face, node.U0 + (px - 1) * 2 * step, node.V0 + (py - 1) * 2 * step);
                var sample = terrain.Sample(direction, resolution);

                _parentHeights[py * ParentBorder + px] = Shoreline(sample, ocean);
                _parentSamples[py * ParentBorder + px] = sample;
                _parentPositions[py * ParentBorder + px] = direction * (radius + (ocean ? Mesh(sample, resolution) : sample.Height));

            }

        }

        for (var py = 0; py < ParentSide; py++) {

            for (var px = 0; px < ParentSide; px++) {

                var i = (py + 1) * ParentBorder + px + 1;
                var normal = double3.Normalize(double3.Cross(_parentPositions[i + 1] - _parentPositions[i - 1], _parentPositions[i + ParentBorder] - _parentPositions[i - ParentBorder]));
                var direction = double3.Normalize(_parentPositions[i]);

                _parentNormals[py * ParentSide + px] = double3.Dot(normal, direction) < 0 ? -normal : normal;

            }

        }

        for (var y = 0; y < Side; y++) {

            for (var x = 0; x < Side; x++) {

                ParentEdge(x, y, out var ax, out var ay, out var bx, out var by);

                var a = (ay / 2 + 1) * ParentBorder + ax / 2 + 1;
                var b = (by / 2 + 1) * ParentBorder + bx / 2 + 1;

                var position = (_parentPositions[a] + _parentPositions[b]) * 0.5;
                var normal = double3.Normalize(_parentNormals[ay / 2 * ParentSide + ax / 2] + _parentNormals[by / 2 * ParentSide + bx / 2]);
                var height = (_parentHeights[a] + _parentHeights[b]) * 0.5;

                ref var vertex = ref output[y * Side + x];

                vertex.MorphPosition = ToFloat(position - center) - vertex.Position;
                vertex.MorphNormal = ToFloat(normal) - vertex.Normal;
                vertex.MorphShore = new float2((float)height - vertex.Shore.X, (Math.Max(_parentSamples[a].ShoreDistance, 0) + Math.Max(_parentSamples[b].ShoreDistance, 0)) * 0.5f - vertex.Shore.Y);

            }

        }

    }

    // Between the parent's vertices its surface is the edge or diagonal of its triangles, which is where these two lie.
    public static void ParentEdge(int x, int y, out int ax, out int ay, out int bx, out int by) {

        ax = x & ~1;
        ay = y & ~1;
        bx = x + (x & 1);
        by = y + (y & 1);

        if ((x & y & 1) != 0) {

            ax = x + 1;
            ay = y - 1;
            bx = x - 1;
            by = y + 1;

        }

    }

    private void Skirt(Span<TerrainVertex> output, int edge, int k, int gridIndex, double3 center, double depth) {

        var x = gridIndex % Side;
        var y = gridIndex / Side;
        var direction = _directions[(y + 1) * Border + x + 1];
        var vertex = output[gridIndex];

        vertex.Position = ToFloat(_positions[(y + 1) * Border + x + 1] - direction * depth - center);

        output[GridVertices + edge * Side + k] = vertex;

    }

    // Edges: 0 bottom (y = 0), 1 top (y = Quads), 2 left (x = 0), 3 right (x = Quads).
    private static int EdgeIndex(int edge, int k) => edge switch {

        0 => k,
        1 => Quads * Side + k,
        2 => k * Side,
        _ => k * Side + Quads,

    };

    private static ushort[] BuildIndices() {

        var indices = new List<ushort>(Quads * Quads * 6 + 4 * Quads * 6);

        for (var y = 0; y < Quads; y++) {

            for (var x = 0; x < Quads; x++) {

                var a = y * Side + x;
                var b = a + 1;
                var c = a + Side;
                var d = c + 1;

                indices.AddRange([(ushort)a, (ushort)b, (ushort)c, (ushort)b, (ushort)d, (ushort)c]);

            }

        }

        for (var edge = 0; edge < 4; edge++) {

            for (var k = 0; k < Quads; k++) {

                var e0 = EdgeIndex(edge, k);
                var e1 = EdgeIndex(edge, k + 1);
                var s0 = GridVertices + edge * Side + k;
                var s1 = s0 + 1;

                indices.AddRange([(ushort)e0, (ushort)s0, (ushort)e1, (ushort)e1, (ushort)s0, (ushort)s1]);

            }

        }

        return indices.ToArray();

    }

    // Least magnitude a vertex's shore height is pushed to, so its sign always says wet or dry.
    private const double ShoreEpsilon = 1e-5;

    // Signed height above the nearest water for drawing the shore: below zero exactly where water covers the ground, so land below its level stays dry. Only the sign is forced: a coast a few centimetres high over hundreds of metres must keep its true heights, or every vertex reads the same and the waterline steps along the grid.
    public static double Shoreline(in TerrainSample sample, bool ocean) {

        if (!ocean) {

            return sample.Height;

        }

        var height = sample.Height - sample.WaterLevel;

        return sample.Water >= 0.5f ? Math.Min(height, -ShoreEpsilon) : Math.Max(height, ShoreEpsilon);

    }

    private static float3 ToFloat(double3 v) => new((float)v.X, (float)v.Y, (float)v.Z);

    public static uint Pack(float4 surface) {

        var r = (uint)MathF.Round(ToSrgb(surface.X) * 255);
        var g = (uint)MathF.Round(ToSrgb(surface.Y) * 255);
        var b = (uint)MathF.Round(ToSrgb(surface.Z) * 255);
        var a = (uint)MathF.Round(Math.Clamp(surface.W, 0, 1) * 255);

        return r | (g << 8) | (b << 16) | (a << 24);

    }

    private static float ToSrgb(float c) {

        c = Math.Clamp(c, 0, 1);

        return c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;

    }

}
