using Brutal.Numerics;
using FullThrust.Core.Rendering;

namespace FullThrust.Core.Terrain;

// A chunk's ground as textures, several texels to each of its quads: what the mesh is too coarse to show. One builder per thread; Build does not allocate.
public sealed class TerrainMapBuilder {

    public const int Texels = 128;

    // Texels kept past each edge, so that every level can be filtered right up to it.
    public const int Border = 4;
    public const int Side = Texels + 2 * Border;
    public const int Levels = 3;

    // Block compressed, two channels each: the normal, dry and high ground, rock and snow or mare and ejecta, canopy and shore, asphalt and concrete.
    public const int Maps = 5;

    // The tone changes slowly, so it has half the texels, uncompressed.
    public const int ToneSide = Side / 2;
    public const int ToneLevels = Levels - 1;

    // Texels to either side of the water's edge that the shore channel spans, and of its own edge that paving's do. Mirrored by terrain_surface.glsl.
    public const float ShoreReach = 8;

    // Metres of distance from paving that even the finest maps hold: a road's worn verge is wider than eight of their texels.
    public const float PavingReach = 5;

    private const int Wide = Side + 2;

    private readonly double3[] _directions = new double3[Wide * Wide];
    private readonly double3[] _positions = new double3[Wide * Wide];
    private readonly TerrainSample[] _samples = new TerrainSample[Wide * Wide];
    private readonly byte[][] _maps = Enumerable.Range(0, Maps).Select(_ => new byte[Side * Side * 2]).ToArray();
    private readonly byte[] _tone = new byte[ToneSide * ToneSide * 4];

    // What every chunk of open sea comes to.
    private byte[]? _openSea;

    // Every map's levels in turn, finest first, then the tone's.
    public static readonly int MapBytes = Enumerable.Range(0, Levels).Sum(l => LevelBytes(l));
    public static readonly int ToneBytes = Enumerable.Range(0, ToneLevels).Sum(l => ToneLevelBytes(l));
    public static readonly int TotalBytes = Maps * MapBytes + ToneBytes;

    public static int LevelBytes(int level) => BlockCompression.Bytes(Side >> level, Side >> level, BlockCompression.Bc5BlockBytes);

    public static int ToneLevelBytes(int level) => (ToneSide >> level) * (ToneSide >> level) * 4;

    public void Build(ITerrain terrain, TerrainPalette palette, double radius, in TerrainNode node, Span<byte> output) {

        var step = node.Size / Texels;
        var texel = CubeSphere.EdgeLength(node, radius) / Texels;
        var ocean = terrain.HasOcean;

        for (var y = 0; y < Wide; y++) {

            for (var x = 0; x < Wide; x++) {

                _directions[y * Wide + x] = CubeSphere.Direction(node.Face, node.U0 + (x - Border - 0.5) * step, node.V0 + (y - Border - 0.5) * step);

            }

        }

        if (ocean && OpenSea(terrain, texel)) {

            _openSea ??= Water();
            _openSea.CopyTo(output);

            return;

        }

        terrain.Fill(_directions, Wide, texel, _samples);

        for (var i = 0; i < _samples.Length; i++) {

            _positions[i] = _directions[i] * (radius + _samples[i].Height);

        }

        for (var y = 0; y < Side; y++) {

            for (var x = 0; x < Side; x++) {

                Texel(palette, node.Face, (float)texel, ocean, x, y);

            }

        }

        Encode(output);

    }

    // Whether this is no lagoon and no shore comes within the textures' reach of any texel, told from every eighth.
    private bool OpenSea(ITerrain terrain, double texel) {

        const int Stride = 8;

        for (var y = 0; y < Wide + Stride - 1; y += Stride) {

            for (var x = 0; x < Wide + Stride - 1; x += Stride) {

                var sample = terrain.Sample(_directions[Math.Min(y, Wide - 1) * Wide + Math.Min(x, Wide - 1)], texel);

                if (sample.Ocean < 1 || sample.Shelter > 0 || sample.ShoreDistance > -(ShoreReach + Stride) * texel) {

                    return false;

                }

            }

        }

        return true;

    }

    private byte[] Water() {

        var output = new byte[TotalBytes];

        Array.Fill(_maps[0], Signed(0));
        Array.Clear(_maps[1]);
        Array.Clear(_maps[2]);

        for (var i = 0; i < _maps[3].Length; i++) {

            _maps[3][i] = (i & 1) == 0 ? Unit(0) : Signed(-1);
            _maps[4][i] = Signed(-1);

        }

        for (var i = 0; i < _tone.Length; i++) {

            _tone[i] = (i & 3) == 3 ? (byte)255 : Tone(1);

        }

        Encode(output);

        return output;

    }

    private void Encode(Span<byte> output) {

        for (var m = 0; m < Maps; m++) {

            Shrink(_maps[m], 2, Side, Levels, (pixels, side, target) => BlockCompression.EncodeBc5(pixels, side, side, target), LevelBytes, output.Slice(m * MapBytes, MapBytes));

        }

        Shrink(_tone, 4, ToneSide, ToneLevels, (pixels, _, target) => pixels[..target.Length].CopyTo(target), ToneLevelBytes, output.Slice(Maps * MapBytes, ToneBytes));

    }

    private void Texel(TerrainPalette palette, int face, float texel, bool ocean, int x, int y) {

        var i = (y + 1) * Wide + x + 1;
        var direction = _directions[i];

        ref var sample = ref _samples[i];

        var normal = double3.Normalize(double3.Cross(_positions[i + 1] - _positions[i - 1], _positions[i + Wide] - _positions[i - Wide]));

        CubeSphere.Frame(face, direction, out var across, out var along);

        palette.Surface(sample, direction, (float)(1 - double3.Dot(normal, direction)), out var weights);

        var t = (y * Side + x) * 2;
        var paving = sample.Paving;
        var gravel = paving.Share(paving.Gravel, Math.Max(texel, 0.8f));

        if (gravel > 0) {

            weights.Lerp(TerrainChannel.Dry, gravel);

        }

        _maps[0][t] = Signed(Spread((float)double3.Dot(normal, across)));
        _maps[0][t + 1] = Signed(Spread((float)double3.Dot(normal, along)));

        if (!ocean) {

            _maps[2][t] = Unit(weights[(int)TerrainChannel.Mare]);
            _maps[2][t + 1] = Unit(weights[(int)TerrainChannel.Ejecta]);

            return;

        }

        _maps[1][t] = Unit(weights[(int)TerrainChannel.Dry]);
        _maps[1][t + 1] = Unit(weights[(int)TerrainChannel.Highland]);
        _maps[2][t] = Unit(weights[(int)TerrainChannel.Rock]);
        _maps[2][t + 1] = Unit(weights[(int)TerrainChannel.Snow]);
        _maps[3][t] = Unit(sample.Canopy);
        _maps[3][t + 1] = Signed(sample.ShoreDistance / (ShoreReach * texel));
        _maps[4][t] = Signed(Paving.Near(paving.Asphalt, MathF.Max(ShoreReach * texel, PavingReach)));
        _maps[4][t + 1] = Signed(Paving.Near(paving.Concrete, MathF.Max(ShoreReach * texel, PavingReach)));

        if ((x & y & 1) == 0) {

            return;

        }

        var tone = (_samples[i].Tone + _samples[i - 1].Tone + _samples[i - Wide].Tone + _samples[i - Wide - 1].Tone) * 0.25f;

        t = (y / 2 * ToneSide + x / 2) * 4;

        _tone[t] = Tone(tone.X);
        _tone[t + 1] = Tone(tone.Y);
        _tone[t + 2] = Tone(tone.Z);
        _tone[t + 3] = Unit(sample.Sand);

    }

    private delegate void Encoder(ReadOnlySpan<byte> pixels, int side, Span<byte> output);

    // Writes a map's levels, averaging each into the next in place.
    private static void Shrink(byte[] pixels, int channels, int side, int levels, Encoder encode, Func<int, int> bytes, Span<byte> output) {

        for (var level = 0; level < levels; level++) {

            encode(pixels, side, output[..bytes(level)]);
            output = output[bytes(level)..];

            for (var i = 0; i < side / 2 * (side / 2) * channels; i++) {

                var row = side * channels;
                var y = i / (side / 2 * channels);
                var x = i % (side / 2 * channels);
                var s = 2 * y * row + x / channels * 2 * channels + x % channels;

                pixels[i] = (byte)((pixels[s] + pixels[s + channels] + pixels[s + row] + pixels[s + row + channels] + 2) >> 2);

            }

            side /= 2;

        }

    }

    // Gentle slopes get more of the steps than steep ones. Undone by terrain_surface.glsl.
    private static float Spread(float n) => MathF.CopySign((MathF.Sqrt(0.16f + 2.4f * MathF.Abs(n)) - 0.4f) / 1.2f, n);

    private static byte Tone(float tone) => Unit(MathF.Log2(tone) / (2 * MathF.Log2(TerrainPalette.ToneReach)) + 0.5f);

    private static byte Signed(float value) => (byte)(MathF.Round(Math.Clamp(value, -1, 1) * 127) + 128);

    private static byte Unit(float value) => (byte)MathF.Round(Math.Clamp(value, 0, 1) * 255);

}
