using System.Diagnostics;
using Brutal.Numerics;
using FullThrust.Core.Rendering;
using FullThrust.Core.Terrain;

namespace FullThrust.TerrainBake;

// Each face and region bakes to its own part file first, so an interrupted bake resumes where it stopped.
public sealed class Baker {

    // Moderate on purpose: long all-core loads have been unstable on the development machine.
    public static int Threads { get; set; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 12);

    private const int Subsamples = 2;

    // Height steps as a share of a texel: slope steps under a ninth of a degree, and at the global level the metre ETOPO itself keeps.
    public const double StepShare = 0.002;

    private readonly IBodySource _source;
    private readonly int _globalLevel;
    private readonly bool _regions;

    // A shallower global level without regions makes a quick preview pack.
    public Baker(IBodySource source, int? globalLevel = null, bool regions = true) {

        _source = source;
        _globalLevel = globalLevel ?? source.GlobalLevel;
        _regions = regions;

    }

    public void Bake(string output) {

        var parts = output + ".parts";

        Directory.CreateDirectory(parts);

        var names = new List<string>();

        for (var face = 0; face < 6; face++) {

            var nodes = new List<TerrainNode>();

            for (var level = 0; level <= _globalLevel; level++) {

                for (var y = 0; y < 1 << level; y++) {

                    for (var x = 0; x < 1 << level; x++) {

                        nodes.Add(new TerrainNode(face, level, x, y));

                    }

                }

            }

            names.Add(BakePart(Path.Combine(parts, $"face{face}.pack"), nodes));

        }

        foreach (var region in _regions ? _source.Regions : []) {

            names.Add(BakePart(Path.Combine(parts, $"{region.Name}.pack"), RegionNodes(region)));

        }

        Merge(names, output);

    }

    private string BakePart(string path, List<TerrainNode> nodes) {

        if (File.Exists(path)) {

            Console.WriteLine($"{Path.GetFileName(path)}: already baked");

            return path;

        }

        var temporary = path + ".partial";
        var clock = Stopwatch.StartNew();
        var done = 0;

        using (var writer = new TerrainTilePackWriter(temporary, _source.Radius)) {

            var gate = new Lock();

            Parallel.ForEach(nodes, new ParallelOptions { MaxDegreeOfParallelism = Threads }, () => new TileBuffers(), (node, _, buffers) => {

                Sample(node, buffers);
                EncodeAlbedo(buffers);

                var exponent = Quantise(CubeSphere.EdgeLength(node, _source.Radius) / TerrainTileFormat.Interior, buffers.Height, buffers.Cover);

                lock (gate) {

                    writer.Add(node, buffers.Height, exponent, buffers.Cover, buffers.Albedo);

                    if (++done % 2000 == 0) {

                        Console.WriteLine($"  {Path.GetFileName(path)}: {done}/{nodes.Count} tiles, {clock.Elapsed:mm\\:ss}");

                    }

                }

                return buffers;

            }, _ => { });

        }

        File.Move(temporary, path, true);
        Console.WriteLine($"{Path.GetFileName(path)}: {nodes.Count} tiles in {clock.Elapsed:mm\\:ss}");

        return path;

    }

    public sealed class TileBuffers {

        public readonly float[] Height = new float[TerrainTileFormat.Texels];
        public readonly byte[] Cover = new byte[TerrainTileFormat.Texels];
        public readonly byte[] Albedo = new byte[TerrainTileFormat.AlbedoBytes];
        public readonly float[] Linear = new float[TerrainTileFormat.Texels * 3];
        public readonly byte[] Srgb = new byte[TerrainTileFormat.Texels * 3];
        public readonly float[] Mip = new float[TerrainTileFormat.Texels * 3];

    }

    // Heights in metres as sampled, majority cover and linear colour of a tile.
    public void Sample(TerrainNode node, TileBuffers buffers) {

        const int Side = TerrainTileFormat.Size;

        var texel = node.Size / TerrainTileFormat.Interior;
        // Degrees between subsamples, measured along a meridian.
        var footprint = CubeSphere.EdgeLength(node, _source.Radius) / TerrainTileFormat.Interior / Subsamples / _source.Radius * (180 / Math.PI);

        Span<float> rgb = stackalloc float[3];
        Span<int> votes = stackalloc int[TerrainCovers.Count];

        for (var ty = 0; ty < Side; ty++) {

            for (var tx = 0; tx < Side; tx++) {

                var height = 0.0;
                var r = 0.0;
                var g = 0.0;
                var b = 0.0;

                votes.Clear();

                for (var sy = 0; sy < Subsamples; sy++) {

                    for (var sx = 0; sx < Subsamples; sx++) {

                        var u = node.U0 + (tx - TerrainTileFormat.Border + (sx + 0.5) / Subsamples) * texel;
                        var v = node.V0 + (ty - TerrainTileFormat.Border + (sy + 0.5) / Subsamples) * texel;
                        var direction = CubeSphere.Direction(node.Face, u, v);
                        var latitude = Math.Asin(Math.Clamp(direction.Y, -1, 1)) * (180 / Math.PI);
                        var longitude = Math.Atan2(-direction.Z, direction.X) * (180 / Math.PI);

                        _source.Sample(latitude, longitude, footprint, out var h, rgb, out var cover);

                        height += h;
                        r += SrgbToLinear(rgb[0]);
                        g += SrgbToLinear(rgb[1]);
                        b += SrgbToLinear(rgb[2]);
                        votes[(int)cover]++;

                    }

                }

                const double Count = Subsamples * Subsamples;

                var i = ty * Side + tx;
                var winner = 0;

                for (var c = 1; c < votes.Length; c++) {

                    // Open sea wins ties, keeping thin spits and channels from closing over.
                    if (votes[c] > votes[winner] || (votes[c] == votes[winner] && c == (int)TerrainCover.Ocean)) {

                        winner = c;

                    }

                }

                buffers.Height[i] = (float)(height / Count);
                buffers.Cover[i] = (byte)winner;
                buffers.Linear[i * 3] = (float)(r / Count);
                buffers.Linear[i * 3 + 1] = (float)(g / Count);
                buffers.Linear[i * 3 + 2] = (float)(b / Count);

            }

        }

    }

    // Rounds a tile's heights to whole steps of a power of two no wider than the share of a texel, and returns its exponent.
    public static int Quantise(double texelMetres, Span<float> height, ReadOnlySpan<byte> cover, double share = StepShare) {

        var exponent = (int)Math.Floor(Math.Log2(texelMetres * share));
        var min = float.MaxValue;
        var max = float.MinValue;

        foreach (var h in height) {

            min = Math.Min(min, h);
            max = Math.Max(max, h);

        }

        // The codec holds 65536 steps of relief in a tile.
        while ((max - min) / Math.ScaleB(1.0, exponent) > 60000) {

            exponent++;

        }

        var step = Math.ScaleB(1.0, exponent);

        for (var i = 0; i < height.Length; i++) {

            var ocean = cover[i] == (byte)TerrainCover.Ocean;
            // Sea texels stay below sea level, so the shore lies where the cover puts it.
            var h = ocean ? Math.Min(height[i], -1) : height[i];
            // The deep sea bed is only ever seen through kilometres of water, so it keeps coarser steps.
            var s = ocean && h < -60 ? Math.Max(step, 8) : step;

            height[i] = (float)(Math.Round(h / s) * s);

        }

        return exponent;

    }

    // BC1 mip chain from linear colour, each level a 2x2 box of the one above.
    private static void EncodeAlbedo(TileBuffers buffers) {

        var size = TerrainTileFormat.Size;
        var source = buffers.Linear;

        for (var mip = 0; mip < TerrainTileFormat.AlbedoMips; mip++) {

            if (mip > 0) {

                var next = size / 2;

                for (var y = 0; y < next; y++) {

                    for (var x = 0; x < next; x++) {

                        for (var c = 0; c < 3; c++) {

                            buffers.Mip[(y * next + x) * 3 + c] = 0.25f * (source[((2 * y) * size + 2 * x) * 3 + c] + source[((2 * y) * size + 2 * x + 1) * 3 + c] + source[((2 * y + 1) * size + 2 * x) * 3 + c] + source[((2 * y + 1) * size + 2 * x + 1) * 3 + c]);

                        }

                    }

                }

                buffers.Mip.AsSpan(0, next * next * 3).CopyTo(buffers.Linear);
                source = buffers.Linear;
                size = next;

            }

            for (var i = 0; i < size * size * 3; i++) {

                buffers.Srgb[i] = (byte)Math.Clamp(MathF.Round(LinearToSrgb(source[i]) * 255), 0, 255);

            }

            BlockCompression.EncodeBc1(buffers.Srgb.AsSpan(0, size * size * 3), size, size, buffers.Albedo.AsSpan(TerrainTileFormat.MipOffset(mip), TerrainTileFormat.MipBytes(mip)));

        }

    }

    // Nodes deeper than the global level whose parent touches the region; siblings always come together.
    private List<TerrainNode> RegionNodes(Region region) {

        var centre = TerrainSites.Direction(region.Latitude * Math.PI / 180, region.Longitude * Math.PI / 180);
        var parents = new List<TerrainNode>();
        var nodes = new List<TerrainNode>();

        for (var face = 0; face < 6; face++) {

            var level = _globalLevel;

            for (var y = 0; y < 1 << level; y++) {

                for (var x = 0; x < 1 << level; x++) {

                    var node = new TerrainNode(face, level, x, y);

                    if (Touches(node, centre, region.Radius)) {

                        parents.Add(node);

                    }

                }

            }

        }

        for (var level = _globalLevel + 1; level <= region.MaxLevel; level++) {

            var next = new List<TerrainNode>();

            foreach (var parent in parents) {

                for (var i = 0; i < 4; i++) {

                    var child = parent.Child(i);

                    nodes.Add(child);

                    if (Touches(child, centre, region.Radius)) {

                        next.Add(child);

                    }

                }

            }

            parents = next;

        }

        return nodes;

    }

    private bool Touches(in TerrainNode node, double3 centre, double radius) {

        var distance = (CubeSphere.Center(node) - centre).Length() * _source.Radius;

        return distance <= radius + CubeSphere.EdgeLength(node, _source.Radius) * 0.75;

    }

    private static void Merge(List<string> parts, string output) {

        var temporary = output + ".partial";
        var first = new TerrainTilePack(parts[0], false);
        var record = new byte[TerrainTilePack.ScratchBytes * 2];

        using (var writer = new TerrainTilePackWriter(temporary, first.Radius)) {

            first.Dispose();

            foreach (var path in parts) {

                using var pack = new TerrainTilePack(path, false);

                writer.Include(pack.MinHeight, pack.MaxHeight);

                for (var i = 0; i < pack.Count; i++) {

                    var length = pack.ReadRecord(i, record, out var height, out var cover, out var albedo);

                    writer.AddRaw(pack.Node(i), record.AsSpan(0, length), height, cover, albedo);

                }

            }

        }

        File.Move(temporary, output, true);

        using var merged = new TerrainTilePack(output);

        Console.WriteLine($"{Path.GetFileName(output)}: {merged.Count} tiles, deepest level {merged.MaxLevel}, heights {merged.MinHeight:F0} to {merged.MaxHeight:F0} m, {new FileInfo(output).Length / (1024.0 * 1024):F0} MiB");

    }

    private static double SrgbToLinear(float value) {

        var c = value / 255.0;

        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

    }

    private static float LinearToSrgb(float c) {

        c = Math.Clamp(c, 0, 1);

        return c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;

    }

}
