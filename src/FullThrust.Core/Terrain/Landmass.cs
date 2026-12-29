using System.IO.Compression;
using System.Runtime.InteropServices;
using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

public enum LandmassChannel {

    // Metres above the reference radius (sea level on bodies with an ocean).
    Height = 0,

    // Standard deviation in metres of the real land surface around a texel: where the coarse shapes hide rugged ground.
    Relief = 1,

    // 0..1 dark lunar mare rather than bright highland, from the real albedo.
    Mare = 2,

}

// A smooth field over the sphere on six cube faces whose stored borders overlap, sampled with a C2 cubic B-spline.
public sealed class CubeGrid {

    // Faces overlap by this many texels so the cubic stencil and the seam blend never leave a face.
    public const int Border = 3;

    // Within this many texels of a face edge the neighbouring faces are blended in; the cubic reaches two texels further, so it can be at most Border - 2.
    private const double SeamTexels = 1;

    private readonly float[] _texels;

    public CubeGrid(int faceSize, float[] texels) {

        FaceSize = faceSize;
        Side = faceSize + 2 * Border;

        if (texels.Length != 6 * Side * Side) {

            throw new ArgumentException("Texel count does not match the face size.", nameof(texels));

        }

        _texels = texels;

    }

    public int FaceSize { get; }

    // Texels along a stored face row, borders included.
    public int Side { get; }

    public float[] Texels => _texels;

    public static int Count(int faceSize) => 6 * (faceSize + 2 * Border) * (faceSize + 2 * Border);

    // Fills every texel, borders included, from a function of its direction.
    public static CubeGrid Build(int faceSize, Func<double3, double> value) {

        var side = faceSize + 2 * Border;
        var texels = new float[Count(faceSize)];

        Parallel.For(0, 6 * side, row => {

            var face = row / side;
            var y = row % side;

            for (var x = 0; x < side; x++) {

                texels[row * side + x] = (float)value(CubeSphere.Direction(face, Coordinate(faceSize, x), Coordinate(faceSize, y)));

            }

        });

        return new CubeGrid(faceSize, texels);

    }

    // Face coordinates in [-1, 1] of a stored texel centre, borders reaching past the face.
    public static double Coordinate(int faceSize, int index) => -1 + (index - Border + 0.5) * 2.0 / faceSize;

    public double Sample(double3 direction) {

        var face = CubeSphere.Face(direction, out var u, out var v);
        var limit = 1 - SeamTexels * 2.0 / FaceSize;

        if (Math.Abs(u) <= limit && Math.Abs(v) <= limit) {

            return SampleFace(face, u, v);

        }

        var sum = 0.0;
        var weights = 0.0;

        for (var f = 0; f < 6; f++) {

            if (!CubeSphere.Project(f, direction, out var fu, out var fv)) {

                continue;

            }

            var w = SeamWeight(fu) * SeamWeight(fv);

            if (w <= 0) {

                continue;

            }

            sum += w * SampleFace(f, fu, fv);
            weights += w;

        }

        return sum / weights;

    }

    private double SeamWeight(double t) {

        var reach = SeamTexels * 2.0 / FaceSize;
        var x = Math.Clamp((1 + reach - Math.Abs(t)) / (2 * reach), 0, 1);

        return x * x * (3 - 2 * x);

    }

    private double SampleFace(int face, double u, double v) {

        var x = (u + 1) * 0.5 * FaceSize + Border - 0.5;
        var y = (v + 1) * 0.5 * FaceSize + Border - 0.5;
        var ix = (int)Math.Floor(x);
        var iy = (int)Math.Floor(y);
        var tx = x - ix;
        var ty = y - iy;

        var x0 = Math.Clamp(ix - 1, 0, Side - 4);
        var y0 = Math.Clamp(iy - 1, 0, Side - 4);

        Weights(tx, out var a0, out var a1, out var a2, out var a3);
        Weights(ty, out var b0, out var b1, out var b2, out var b3);

        var row = face * Side * Side + y0 * Side + x0;
        var t = _texels;

        var r0 = a0 * t[row] + a1 * t[row + 1] + a2 * t[row + 2] + a3 * t[row + 3];
        row += Side;
        var r1 = a0 * t[row] + a1 * t[row + 1] + a2 * t[row + 2] + a3 * t[row + 3];
        row += Side;
        var r2 = a0 * t[row] + a1 * t[row + 1] + a2 * t[row + 2] + a3 * t[row + 3];
        row += Side;
        var r3 = a0 * t[row] + a1 * t[row + 1] + a2 * t[row + 2] + a3 * t[row + 3];

        return b0 * r0 + b1 * r1 + b2 * r2 + b3 * r3;

    }

    // Shares of the four texels a cubic B-spline reads, t of the way from the second to the third.
    public static void Weights(double t, out double w0, out double w1, out double w2, out double w3) {

        var s = 1 - t;

        w0 = s * s * s / 6;
        w1 = (4 - 6 * t * t + 3 * t * t * t) / 6;
        w2 = (1 + 3 * t + 3 * t * t - 3 * t * t * t) / 6;
        w3 = t * t * t / 6;

    }

}

// Smoothed coarse shape of a body: the broad elevation that procedural detail refines, and what else the real ground says about it.
public sealed class Landmass {

    public const uint Magic = 0x4D4C5446;
    public const int Version = 2;
    public const int Border = CubeGrid.Border;

    private readonly CubeGrid?[] _channels = new CubeGrid?[Enum.GetValues<LandmassChannel>().Length];

    public Landmass(int faceSize, float[][] channels) : this(channels.Select((c, i) => ((LandmassChannel)i, new CubeGrid(faceSize, c))).ToArray()) { }

    public Landmass(params (LandmassChannel Channel, CubeGrid Grid)[] channels) {

        foreach (var (channel, grid) in channels) {

            _channels[(int)channel] = grid;

        }

        var heights = _channels[(int)LandmassChannel.Height] ?? throw new ArgumentException("A landmass needs heights.", nameof(channels));

        FaceSize = heights.FaceSize;
        MinHeight = heights.Texels.Min();
        MaxHeight = heights.Texels.Max();

    }

    public int FaceSize { get; }

    public int Side => FaceSize + 2 * Border;

    public double MinHeight { get; }

    public double MaxHeight { get; }

    public static Landmass Flat(int faceSize = 4) => new(faceSize, [new float[CubeGrid.Count(faceSize)], new float[CubeGrid.Count(faceSize)]]);

    public double TexelCoordinate(int index) => CubeGrid.Coordinate(FaceSize, index);

    // Zero for a channel the body's data leaves out.
    public double Sample(LandmassChannel channel, double3 direction) => _channels[(int)channel]?.Sample(direction) ?? 0;

    public CubeGrid Grid(LandmassChannel channel) => _channels[(int)channel] ?? throw new InvalidDataException($"The landmass has no {channel} channel.");

    public static Landmass Load(string path) {

        using var file = File.OpenRead(path);

        return Read(file);

    }

    public static Landmass Read(Stream stream) {

        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, true);

        if (reader.ReadUInt32() != Magic) {

            throw new InvalidDataException("Not a landmass file.");

        }

        var version = reader.ReadInt32();

        if (version == Version) {

            return ReadBlocks(reader);

        }

        if (version != 1) {

            throw new InvalidDataException($"Landmass version {version} is not supported (expected {Version}).");

        }

        var faceSize = reader.ReadInt32();
        var border = reader.ReadInt32();
        var channels = reader.ReadInt32();

        if (border != Border || channels != 2 || faceSize is < 1 or > 8192) {

            throw new InvalidDataException("Landmass layout is not supported.");

        }

        var side = faceSize + 2 * border;
        var scales = new float[channels];

        for (var c = 0; c < channels; c++) {

            scales[c] = reader.ReadSingle();

        }

        using var inflate = new ZLibStream(stream, CompressionMode.Decompress, true);
        var result = new float[channels][];

        for (var c = 0; c < channels; c++) {

            var steps = new short[6 * side * side];
            var texels = new float[steps.Length];
            var scale = scales[c];

            inflate.ReadExactly(MemoryMarshal.AsBytes(steps.AsSpan()));

            Parallel.For(0, 6 * side, row => {

                var previous = 0;

                for (var i = row * side; i < (row + 1) * side; i++) {

                    previous += steps[i];
                    texels[i] = (short)previous * scale;

                }

            });

            result[c] = texels;

        }

        return new Landmass(faceSize, result);

    }

    // Each channel has a size of its own, and each of its faces a block of its own, so they unpack side by side.
    private static Landmass ReadBlocks(BinaryReader reader) {

        var channels = new (LandmassChannel Channel, CubeGrid Grid)[reader.ReadInt32()];

        for (var c = 0; c < channels.Length; c++) {

            var channel = (LandmassChannel)reader.ReadInt32();
            var faceSize = reader.ReadInt32();
            var scale = reader.ReadSingle();

            if (!Enum.IsDefined(channel) || faceSize is < 1 or > 8192) {

                throw new InvalidDataException("Landmass layout is not supported.");

            }

            var side = faceSize + 2 * Border;
            var blocks = Enumerable.Range(0, 6).Select(_ => reader.ReadBytes(reader.ReadInt32())).ToArray();
            var texels = new float[CubeGrid.Count(faceSize)];

            Parallel.For(0, 6, face => HeightCoding.Unpack(blocks[face], texels.AsSpan(face * side * side, side * side), side, scale));

            channels[c] = (channel, new CubeGrid(faceSize, texels));

        }

        return new Landmass(channels);

    }

    // Each channel is stored as whole steps of its scale.
    public void Write(Stream stream, params ReadOnlySpan<float> scales) {

        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true);
        var kept = 0;

        writer.Write(Magic);
        writer.Write(Version);
        writer.Write(_channels.Count(c => c is not null));

        for (var c = 0; c < _channels.Length; c++) {

            if (_channels[c] is not { } grid) {

                continue;

            }

            var scale = scales[kept++];
            var blocks = new byte[6][];

            Parallel.For(0, 6, face => blocks[face] = HeightCoding.Pack(grid.Texels.AsSpan(face * grid.Side * grid.Side, grid.Side * grid.Side), grid.Side, scale));

            writer.Write(c);
            writer.Write(grid.FaceSize);
            writer.Write(scale);

            foreach (var block in blocks) {

                writer.Write(block.Length);
                writer.Write(block);

            }

        }

    }

}
