using System.Runtime.CompilerServices;
using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// Finer measured heights over one place, on a square grid seen from straight above its centre, rows running south.
public sealed class TerrainPatch {

    public const uint Magic = 0x50544C46;

    // Texels at the rim the cubic stencil needs, where the patch has no weight.
    private const int Rim = 2;

    private readonly float[] _texels;

    public TerrainPatch(double latitude, double longitude, double spacing, int width, int height, float[] texels) {

        if (texels.Length != width * height) {

            throw new ArgumentException("Texel count does not match the patch's size.", nameof(texels));

        }

        Latitude = latitude;
        Longitude = longitude;
        Spacing = spacing;
        Width = width;
        Height = height;
        _texels = texels;

        Up = new double3(Math.Cos(latitude) * Math.Cos(longitude), Math.Sin(latitude), -Math.Cos(latitude) * Math.Sin(longitude));
        East = double3.Normalize(double3.Cross(double3.UnitY, Up));
        North = double3.Cross(Up, East);

        MinHeight = texels.Min();
        MaxHeight = texels.Max();

    }

    // Radians.
    public double Latitude { get; }

    public double Longitude { get; }

    // Metres between texels.
    public double Spacing { get; }

    public int Width { get; }

    public int Height { get; }

    public float[] Texels => _texels;

    // The body-fixed frame at the centre.
    public double3 Up { get; }

    public double3 East { get; }

    public double3 North { get; }

    public double MinHeight { get; }

    public double MaxHeight { get; }

    // Metres over which the patch fades into the ground round it, and the largest radius in metres of the made craters it is too coarse to hold.
    public double Blend { get; init; }

    public double Detail { get; init; }

    // Height at a point on the reference sphere and the patch's share there, zero outside it.
    public double Sample(double3 point, out double weight) {

        weight = 0;

        var x = double3.Dot(point, East);
        var y = double3.Dot(point, North);
        var inside = Math.Min((Width / 2.0 - Rim) * Spacing - Math.Abs(x), (Height / 2.0 - Rim) * Spacing - Math.Abs(y));

        if (inside <= 0 || double3.Dot(point, Up) <= 0) {

            return 0;

        }

        weight = Noise.SmoothStep(0, Blend, inside);

        return Cubic(x / Spacing + Width / 2.0 - 0.5, Height / 2.0 - y / Spacing - 0.5);

    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private double Cubic(double x, double y) {

        var ix = (int)Math.Floor(x);
        var iy = (int)Math.Floor(y);

        CubeGrid.Weights(x - ix, out var a0, out var a1, out var a2, out var a3);
        CubeGrid.Weights(y - iy, out var b0, out var b1, out var b2, out var b3);

        var row = (iy - 1) * Width + ix - 1;
        var t = _texels;

        var r0 = a0 * t[row] + a1 * t[row + 1] + a2 * t[row + 2] + a3 * t[row + 3];
        row += Width;
        var r1 = a0 * t[row] + a1 * t[row + 1] + a2 * t[row + 2] + a3 * t[row + 3];
        row += Width;
        var r2 = a0 * t[row] + a1 * t[row + 1] + a2 * t[row + 2] + a3 * t[row + 3];
        row += Width;
        var r3 = a0 * t[row] + a1 * t[row + 1] + a2 * t[row + 2] + a3 * t[row + 3];

        return b0 * r0 + b1 * r1 + b2 * r2 + b3 * r3;

    }

    public static TerrainPatch Load(string path, double blend, double detail) {

        using var file = File.OpenRead(path);
        using var reader = new BinaryReader(file);

        if (reader.ReadUInt32() != Magic) {

            throw new InvalidDataException($"{path} is not a terrain patch.");

        }

        var latitude = reader.ReadDouble();
        var longitude = reader.ReadDouble();
        var spacing = reader.ReadDouble();
        var width = reader.ReadInt32();
        var height = reader.ReadInt32();
        var scale = reader.ReadSingle();
        var level = reader.ReadSingle();

        if (width is < 8 or > 8192 || height is < 8 or > 8192) {

            throw new InvalidDataException($"{path} has a size that is not supported.");

        }

        var texels = new float[width * height];

        HeightCoding.Unpack(reader.ReadBytes(reader.ReadInt32()), texels, width, scale);

        for (var i = 0; i < texels.Length; i++) {

            texels[i] += level;

        }

        return new TerrainPatch(latitude, longitude, spacing, width, height, texels) { Blend = blend, Detail = detail };

    }

    // Heights are kept in whole steps of scale metres about their middle.
    public void Write(Stream stream, float scale) {

        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true);
        var level = (float)Math.Round((MinHeight + MaxHeight) / 2);
        var packed = HeightCoding.Pack(_texels.Select(t => t - level).ToArray(), Width, scale);

        writer.Write(Magic);
        writer.Write(Latitude);
        writer.Write(Longitude);
        writer.Write(Spacing);
        writer.Write(Width);
        writer.Write(Height);
        writer.Write(scale);
        writer.Write(level);
        writer.Write(packed.Length);
        writer.Write(packed);

    }

}
