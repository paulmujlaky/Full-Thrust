using System.Diagnostics;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using FullThrust.Core.Terrain;

namespace FullThrust.TerrainBake;

// The Moon's heights: laser and stereo together up to sixty degrees, the laser alone round the poles, where its tracks lie close.
public sealed class Moon(string sources, string output) {

    // 167 m between texels, a little finer than the maps.
    private const int Finest = 7;
    private const int Below = Finest - 1;
    private const int FaceSize = ReliefTile.Interior << Below;

    private const int PerDegree = 128;
    private const int Width = 360 * PerDegree;
    private const int MiddleRows = 120 * PerDegree;
    private const int PoleRows = 3904;

    private const float Step = 0.4f;

    private short[] _middle = [];
    private short[] _north = [];
    private short[] _south = [];

    public void Bake() {

        var clock = Stopwatch.StartNew();
        var folder = Path.Combine(sources, "moon");

        Parallel.Invoke(

            () => _middle = Read<float>(Path.Combine(folder, "sldem-128.f32"), MiddleRows, v => v * 1000),
            () => _north = Read<short>(Path.Combine(folder, "ldem-north.i16"), PoleRows, v => v * 0.5f),
            () => _south = Read<short>(Path.Combine(folder, "ldem-south.i16"), PoleRows, v => v * 0.5f)

        );

        using var pack = new ReliefPackWriter(Path.Combine(output, "moon.relief"), Finest, []);

        var faces = Enumerable.Range(0, 6).Select(_ => new float[FaceSize * FaceSize]).ToArray();
        var side = 1 << Below;

        World.Each("The Moon's finest tiles", Enumerable.Range(0, 6 * side * side).ToList(), Environment.ProcessorCount, i => Finer(new TerrainNode(i / (side * side), Below, i % side, i / side % side), faces, pack));

        for (var level = Below; level >= 0; level--) {

            side = 1 << level;

            var held = faces;

            Parallel.For(0, 6 * side * side, i => Add(new TerrainNode(i / (side * side), level, i % side, i / side % side), pack, (face, u, v) => Lookup(held, face, u, v)));

            if (level > 0) {

                faces = Halve(faces);

            }

        }

        pack.Finish();
        Console.WriteLine($"The Moon: {pack.Count} tiles, {new FileInfo(Path.Combine(output, "moon.relief")).Length / 1e6:F0} MB in {clock.Elapsed.TotalSeconds:F0} s");

    }

    private static short[] Read<T>(string path, int rows, Func<T, float> metres) where T : unmanaged {

        var values = GC.AllocateUninitializedArray<short>(rows * Width);
        var row = new T[Width];

        using var stream = File.OpenRead(path);

        for (var y = 0; y < rows; y++) {

            stream.ReadExactly(MemoryMarshal.AsBytes(row.AsSpan()));

            for (var x = 0; x < Width; x++) {

                values[y * Width + x] = (short)Math.Round(metres(row[x]) / Step);

            }

        }

        return values;

    }

    private void Finer(in TerrainNode node, float[][] faces, ReliefPackWriter pack) {

        var face = faces[node.Face];

        for (var c = 0; c < 4; c++) {

            var child = node.Child(c);
            var tile = Add(child, pack, (f, u, v) => Measured(CubeSphere.Direction(f, u, v)));

            for (var y = 0; y < ReliefTile.Interior / 2; y++) {

                for (var x = 0; x < ReliefTile.Interior / 2; x++) {

                    var s = (ReliefTile.Border + 2 * y) * ReliefTile.Side + ReliefTile.Border + 2 * x;

                    face[(child.Y * ReliefTile.Interior / 2 + y) * FaceSize + child.X * ReliefTile.Interior / 2 + x] = (tile[s] + tile[s + 1] + tile[s + ReliefTile.Side] + tile[s + ReliefTile.Side + 1]) / 4;

                }

            }

        }

    }

    // Packs a tile of the heights read gives at face coordinates, and returns them as read.
    private static float[] Add(in TerrainNode node, ReliefPackWriter pack, Func<int, double, double, float> read) {

        const int Wide = ReliefTile.Side + 2;

        var heights = new float[Wide * Wide];
        var step = node.Size / ReliefTile.Interior;

        for (var y = 0; y < Wide; y++) {

            for (var x = 0; x < Wide; x++) {

                heights[y * Wide + x] = read(node.Face, node.U0 + (x - ReliefTile.Border - 0.5) * step, node.V0 + (y - ReliefTile.Border - 0.5) * step);

            }

        }

        var tile = new ReliefTile();
        var plain = new float[ReliefTile.Texels];

        for (var y = 0; y < ReliefTile.Side; y++) {

            for (var x = 0; x < ReliefTile.Side; x++) {

                var i = (y + 1) * Wide + x + 1;
                var target = y * ReliefTile.Side + x;
                var bend = heights[i - 1] + heights[i + 1] + heights[i - Wide] + heights[i + Wide] - 4 * heights[i];

                // The cubic spline the game reads heights with rounds them off by a sixth of their curvature.
                plain[target] = heights[i];
                tile.Heights[target] = heights[i] - bend / 6;
                tile.Covers[target] = (byte)TerrainCover.Highland;
                tile.Shores[target] = 127;

            }

        }

        pack.Add(node, ReliefTile.Pack(tile, Math.Clamp((tile.Heights.Max() - tile.Heights.Min()) / 400, 2, 4)));

        return plain;

    }

    private static float Lookup(float[][] faces, int face, double u, double v) {

        var size = (int)Math.Sqrt(faces[0].Length);

        if (Math.Abs(u) > 1 || Math.Abs(v) > 1) {

            face = CubeSphere.Face(CubeSphere.Direction(face, u, v), out u, out v);

        }

        var x = Math.Clamp((u + 1) * 0.5 * size - 0.5, 0, size - 1.001);
        var y = Math.Clamp((v + 1) * 0.5 * size - 0.5, 0, size - 1.001);
        var i = (int)y * size + (int)x;
        var fx = (float)(x - (int)x);
        var fy = (float)(y - (int)y);
        var values = faces[face];

        return (values[i] * (1 - fx) + values[i + 1] * fx) * (1 - fy) + (values[i + size] * (1 - fx) + values[i + size + 1] * fx) * fy;

    }

    private static float[][] Halve(float[][] faces) {

        var size = (int)Math.Sqrt(faces[0].Length) / 2;

        return faces.Select(face => {

            var half = new float[size * size];

            Parallel.For(0, size, y => {

                for (var x = 0; x < size; x++) {

                    var s = 2 * y * 2 * size + 2 * x;

                    half[y * size + x] = (face[s] + face[s + 1] + face[s + 2 * size] + face[s + 2 * size + 1]) / 4;

                }

            });

            return half;

        }).ToArray();

    }

    private float Measured(double3 direction) {

        var latitude = Math.Asin(Math.Clamp(direction.Y, -1, 1)) * 180 / Math.PI;
        var x = (Math.Atan2(-direction.Z, direction.X) * 180 / Math.PI + 360) % 360 * PerDegree - 0.5;
        var polar = Noise.SmoothStep(59.55, 59.95, Math.Abs(latitude));
        var middle = polar < 1 ? Cubic(_middle, MiddleRows, x, (60 - latitude) * PerDegree - 0.5) : 0;

        if (polar <= 0) {

            return middle;

        }

        var pole = latitude > 0 ? Cubic(_north, PoleRows, x, (90 - latitude) * PerDegree - 0.5) : Cubic(_south, PoleRows, x, (90 - latitude) * PerDegree - 0.5 - (180 * PerDegree - PoleRows));

        return (float)double.Lerp(middle, pole, polar);

    }

    private static float Cubic(short[] values, int rows, double x, double y) {

        var ix = (int)Math.Floor(x);
        var iy = (int)Math.Floor(y);
        var sum = 0f;

        Span<float> wx = stackalloc float[4];
        Span<float> wy = stackalloc float[4];

        Weights((float)(x - ix), wx);
        Weights((float)(y - iy), wy);

        for (var j = 0; j < 4; j++) {

            var row = Math.Clamp(iy - 1 + j, 0, rows - 1) * Width;
            var across = 0f;

            for (var i = 0; i < 4; i++) {

                across += wx[i] * values[row + (ix - 1 + i + Width) % Width];

            }

            sum += wy[j] * across;

        }

        return sum * Step;

    }

    // Catmull and Rom's cubic, which passes through every value.
    private static void Weights(float t, Span<float> w) {

        w[0] = ((-0.5f * t + 1) * t - 0.5f) * t;
        w[1] = (1.5f * t - 2.5f) * t * t + 1;
        w[2] = ((-1.5f * t + 2) * t + 0.5f) * t;
        w[3] = (0.5f * t - 0.5f) * t * t;

    }

}
