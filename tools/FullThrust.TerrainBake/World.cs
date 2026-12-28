using System.Diagnostics;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using Brutal.StbApi;
using FullThrust.Core.Terrain;

namespace FullThrust.TerrainBake;

// The whole Earth down to Finest, coarser levels averaged from it, with the colour satellites see on land.
public sealed class World(string sources, string output) {

    public const int Finest = 8;
    private const int Below = Finest - 1;
    private const int FaceSize = ReliefTile.Interior << Below;

    // Steps of the heights averaged between levels, in metres.
    private const float Step = 0.5f;

    // Sea floor this deep needs no fine tiles: nobody sees it.
    private const float Unseen = -260;

    private const byte Built = 0x80;

    private readonly string _heightFolder = Path.Combine(sources, "heights");
    private readonly string _coverFolder = Path.Combine(sources, "covers");

    // One level of all six faces, without borders.
    private sealed class Level(int size) {

        public readonly int Size = size;
        public readonly short[][] Heights = Faces<short>(size, 1);
        public readonly byte[][] Covers = Faces<byte>(size, 1);
        public readonly byte[][] Water = Faces<byte>(size, 1);
        public byte[][] Tint = [];

        // Kept out until the colours are laid, by when the sources are gone from memory.
        public void Tinted() => Tint = Faces<byte>(Size, 3);

        private static T[][] Faces<T>(int size, int channels) => Enumerable.Range(0, 6).Select(_ => GC.AllocateUninitializedArray<T>(size * size * channels)).ToArray();

    }

    public void Fetch() {

        Directory.CreateDirectory(_heightFolder);
        Directory.CreateDirectory(_coverFolder);

        var heights = Catalogue.HeightTiles(sources).Where(t => !File.Exists(HeightPath(t))).ToList();
        var covers = Catalogue.CoverTiles(sources).Where(t => !File.Exists(CoverPath(t))).ToList();

        Console.WriteLine($"{heights.Count} height tiles and {covers.Count} land cover tiles to fetch.");

        Each("Heights", heights, 56, t => {

            var bytes = Web.Overview(Catalogue.Heights(t.Latitude, t.Longitude, false), 300, 300_000);

            if (bytes is null) {

                return;

            }

            using var cog = Cog.Open(bytes, "heights");
            var image = Web.Pick(cog, 300);
            var values = cog.Heights(image);

            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);

            writer.Write(image.Width);
            writer.Write(image.Height);
            writer.Write(HeightCoding.Pack(values, image.Width, HeightStep));
            Save(HeightPath(t), stream.ToArray());

        });

        Each("Covers", covers, 40, t => {

            if (Web.Overview(Catalogue.Cover(t.Latitude, t.Longitude), 4500, 700_000) is { } bytes) {

                Save(CoverPath(t), bytes);

            }

        });

    }

    private const float HeightStep = 0.3f;

    private string HeightPath((int Latitude, int Longitude) t) => Path.Combine(_heightFolder, Catalogue.Corner(t.Latitude, t.Longitude, false));

    private string CoverPath((int Latitude, int Longitude) t) => Path.Combine(_coverFolder, Catalogue.Corner(t.Latitude, t.Longitude, false));

    public static void Save(string path, byte[] bytes) {

        File.WriteAllBytes(path + ".part", bytes);
        File.Move(path + ".part", path, true);

    }

    public static void Each<T>(string name, IReadOnlyCollection<T> items, int threads, Action<T> work) {

        var clock = Stopwatch.StartNew();
        var done = 0;

        ThreadPool.SetMinThreads(threads + 8, 16);

        Parallel.ForEach(items, new ParallelOptions { MaxDegreeOfParallelism = threads }, item => {

            work(item);

            var n = Interlocked.Increment(ref done);

            if (n % Math.Max(items.Count / 12, 1) == 0) {

                Console.WriteLine($"{name}: {n} of {items.Count}, {clock.Elapsed.TotalSeconds:F0} s, {Interlocked.Read(ref Web.Received) / 1e6:F0} MB received");

            }

        });

    }

    public Covers OpenCovers() => new(Catalogue.CoverTiles(sources).Where(t => File.Exists(CoverPath(t))), 4500, 900, t => Cog.Open(CoverPath(t)));

    public DegreeHeights OpenHeights() => new(Catalogue.HeightTiles(sources).Where(t => File.Exists(HeightPath(t))), 3000, t => {

        var bytes = File.ReadAllBytes(HeightPath(t));
        var width = BitConverter.ToInt32(bytes);
        var height = BitConverter.ToInt32(bytes, 4);
        var values = new float[width * height];

        HeightCoding.Unpack(bytes[8..], values, width, HeightStep);

        // Four 90 m pixels averaged, the first centred on the corner.
        return new DegreeHeights.Tile(width, height, values, 0.375);

    });

    public void Bake() {

        var clock = Stopwatch.StartNew();
        var sea = new SeaFloor(Path.Combine(sources, "etopo-60s.tif"));
        var level = new Level(FaceSize);

        using var pack = new ReliefPackWriter(Path.Combine(output, "earth.relief"), Finest, []);

        Measure(sea, level, pack);
        GC.Collect();

        Colour(level);
        Console.WriteLine($"Coloured after {clock.Elapsed.TotalSeconds:F0} s, {pack.Bytes / 1e6:F0} MB so far");

        for (var l = Below; l >= 0; l--) {

            var size = 1 << l;

            Parallel.For(0, 6 * size * size, i => Cut(new TerrainNode(i / (size * size), l, i % size, i / size % size), level, pack));

            if (l > 0) {

                level = Halve(level);

            }

        }

        pack.Finish();
        Console.WriteLine($"{pack.Count} tiles, {new FileInfo(Path.Combine(output, "earth.relief")).Length / 1e6:F0} MB in {clock.Elapsed.TotalSeconds:F0} s");

    }

    // In its own method, so that the sources can go when it returns.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Measure(SeaFloor sea, Level level, ReliefPackWriter pack) {

        var land = OpenHeights();
        var covers = OpenCovers();
        var nodes = Enumerable.Range(0, 6 << (2 * Below)).Select(i => new TerrainNode(i >> (2 * Below), Below, Interleave(i), Interleave(i >> 1))).ToList();

        using var makers = new ThreadLocal<TileMaker>(() => new TileMaker(land, sea, covers));

        Each("Finest tiles", nodes, Environment.ProcessorCount, node => Finer(node, makers.Value!, sea, level, pack));

    }

    // Every second bit, so neighbouring nodes follow one another and share the sources they read.
    private static int Interleave(int i) {

        var n = 0;

        for (var b = 0; b < Below; b++) {

            n |= (i >> (2 * b) & 1) << b;

        }

        return n;

    }

    private static void Finer(TerrainNode node, TileMaker maker, SeaFloor sea, Level level, ReliefPackWriter pack) {

        var x0 = node.X * ReliefTile.Interior;
        var y0 = node.Y * ReliefTile.Interior;
        var heights = level.Heights[node.Face];
        var covers = level.Covers[node.Face];
        var water = level.Water[node.Face];

        if (Unmapped(node, sea)) {

            for (var y = 0; y < ReliefTile.Interior; y++) {

                for (var x = 0; x < ReliefTile.Interior; x++) {

                    var d = CubeSphere.Direction(node.Face, node.U0 + (x + 0.5) / ReliefTile.Interior * node.Size, node.V0 + (y + 0.5) / ReliefTile.Interior * node.Size);
                    var i = (y0 + y) * level.Size + x0 + x;

                    heights[i] = (short)(Math.Min(sea.Sample(Math.Asin(d.Y) * 180 / Math.PI, Math.Atan2(-d.Z, d.X) * 180 / Math.PI), -20) / Step);
                    covers[i] = (byte)TerrainCover.Ocean;
                    water[i] = 255;

                }

            }

            return;

        }

        for (var c = 0; c < 4; c++) {

            maker.Make(node.Child(c));

            if (maker.HasLand || maker.Tile.Heights.Max() > Unseen) {

                pack.Add(node.Child(c), ReliefTile.Pack(maker.Tile, StepFor(maker.Tile, Finest)));

            }

            var half = ReliefTile.Interior / 2;

            for (var y = 0; y < half; y++) {

                for (var x = 0; x < half; x++) {

                    var s = (ReliefTile.Border + 2 * y) * ReliefTile.Side + ReliefTile.Border + 2 * x;
                    var i = (y0 + (c >> 1) * half + y) * level.Size + x0 + (c & 1) * half + x;

                    Average(maker.Tile.Heights, maker.Tile.Covers, maker.WaterShare, s, ReliefTile.Side, 1 / Step, out heights[i], out covers[i], out water[i]);

                    if (maker.BuiltShare[s] + maker.BuiltShare[s + 1] + maker.BuiltShare[s + ReliefTile.Side] + maker.BuiltShare[s + ReliefTile.Side + 1] > 80) {

                        covers[i] |= Built;

                    }

                }

            }

        }

    }

    private static bool Unmapped(in TerrainNode node, SeaFloor sea) {

        for (var y = 0; y <= 12; y++) {

            for (var x = 0; x <= 12; x++) {

                var d = CubeSphere.Direction(node.Face, node.U0 + x / 12.0 * node.Size, node.V0 + y / 12.0 * node.Size);

                if (sea.Sample(Math.Asin(d.Y) * 180 / Math.PI, Math.Atan2(-d.Z, d.X) * 180 / Math.PI) > Unseen * 1.6f) {

                    return false;

                }

            }

        }

        return true;

    }

    // Fine steps where the ground is nearly level, which is where they would show, and finer ones the closer the texels lie.
    public static float StepFor(ReliefTile tile, int level) {

        var high = float.MinValue;
        var low = float.MaxValue;

        for (var i = 0; i < ReliefTile.Texels; i++) {

            if (tile.Covers[i] != (byte)TerrainCover.Ocean) {

                high = Math.Max(high, tile.Heights[i]);
                low = Math.Min(low, tile.Heights[i]);

            }

        }

        var step = high < low ? 2 : level > Finest ? Math.Clamp((high - low) / 900, 0.15f, 1.6f) : Math.Clamp((high - low) / 350, 0.75f, 4);

        // A tile's whole range has to fit sixteen bits, trenches included.
        return Math.Max(step, (tile.Heights.Max() - tile.Heights.Min()) / 60000);

    }

    private static void Average(ReadOnlySpan<float> heights, ReadOnlySpan<byte> covers, ReadOnlySpan<byte> shares, int s, int stride, float scale, out short height, out byte cover, out byte share) {

        Span<int> at = [s, s + 1, s + stride, s + stride + 1];
        Span<byte> found = stackalloc byte[4];
        var wet = 0;

        foreach (var i in at) {

            wet += shares[i];

        }

        share = (byte)((wet + 2) / 4);

        var sum = 0f;
        var count = 0;

        cover = 0;

        // Only the winning side is averaged, so a shore's land does not sink towards the sea floor.
        for (var side = share >= 128 ? 1 : 0; count == 0; side ^= 1) {

            foreach (var i in at) {

                var kind = (byte)(covers[i] & ~Built);

                if ((TerrainCovers.IsWater((TerrainCover)kind) ? 1 : 0) != side) {

                    continue;

                }

                sum += heights[i];
                found[count++] = kind;

            }

            var most = 0;

            for (var a = 0; a < count; a++) {

                var votes = 0;

                for (var b = 0; b < count; b++) {

                    votes += found[a] == found[b] ? 1 : 0;

                }

                if (votes > most) {

                    most = votes;
                    cover = found[a];

                }

            }

        }

        height = (short)Math.Clamp(sum / count * scale, short.MinValue, short.MaxValue);

    }

    private static Level Halve(Level level) {

        var half = new Level(level.Size / 2);

        half.Tinted();

        Parallel.For(0, 6 * half.Size, row => {

            var face = row / half.Size;
            var y = row % half.Size;
            var from = new float[2 * level.Size];

            for (var x = 0; x < from.Length; x++) {

                from[x] = level.Heights[face][2 * y * level.Size + x];

            }

            for (var x = 0; x < half.Size; x++) {

                var s = 2 * y * level.Size + 2 * x;
                var i = y * half.Size + x;

                Average(from, level.Covers[face].AsSpan(2 * y * level.Size, 2 * level.Size), level.Water[face].AsSpan(2 * y * level.Size, 2 * level.Size), 2 * x, level.Size, 1, out half.Heights[face][i], out half.Covers[face][i], out half.Water[face][i]);

                for (var c = 0; c < 3; c++) {

                    half.Tint[face][i * 3 + c] = (byte)((level.Tint[face][s * 3 + c] + level.Tint[face][(s + 1) * 3 + c] + level.Tint[face][(s + level.Size) * 3 + c] + level.Tint[face][(s + level.Size + 1) * 3 + c] + 2) / 4);

                }

            }

        });

        return half;

    }

    // NASA's Blue Marble for July, when the least snow lies in the north, with everything under water or near towns painted over from the country round it.
    private void Colour(Level level) {

        const int Side = 21600;

        level.Tinted();

        foreach (var row in (int[])[0, 1]) {

            for (var column = 0; column < 4; column++) {

                using var image = Stb.Load(Path.Combine(sources, $"marble-{"ABCD"[column]}{row + 1}.jpg"), 3);
                var west = -180 + 90 * column;
                var north = 90 - 90 * row;

                Parallel.For(0, 6 * level.Size, line => {

                    var pixels = image.AsSpan();
                    var face = line / level.Size;
                    var y = line % level.Size;
                    var tint = level.Tint[face];

                    for (var x = 0; x < level.Size; x++) {

                        var i = y * level.Size + x;

                        if (level.Water[face][i] == 255) {

                            continue;

                        }

                        var d = CubeSphere.Direction(face, -1 + (x + 0.5) * 2 / level.Size, -1 + (y + 0.5) * 2 / level.Size);
                        var px = (Math.Atan2(-d.Z, d.X) * 180 / Math.PI - west) * 240 - 0.5;
                        var py = (north - Math.Asin(d.Y) * 180 / Math.PI) * 240 - 0.5;

                        if (px < -0.5 || py < -0.5 || px >= Side - 0.5 || py >= Side - 0.5) {

                            continue;

                        }

                        var ix = Math.Clamp((int)Math.Floor(px), 0, Side - 2);
                        var iy = Math.Clamp((int)Math.Floor(py), 0, Side - 2);
                        var tx = (float)Math.Clamp(px - ix, 0, 1);
                        var ty = (float)Math.Clamp(py - iy, 0, 1);
                        var at = (iy * Side + ix) * 3;

                        for (var c = 0; c < 3; c++) {

                            var a = pixels[at + c] * (1 - tx) + pixels[at + 3 + c] * tx;
                            var b = pixels[at + Side * 3 + c] * (1 - tx) + pixels[at + Side * 3 + 3 + c] * tx;

                            tint[i * 3 + c] = (byte)(a * (1 - ty) + b * ty + 0.5f);

                        }

                    }

                });

            }

        }

        Console.WriteLine("Blue Marble laid over the faces");

        for (var face = 0; face < 6; face++) {

            Inpaint(level.Tint[face], level.Water[face], level.Covers[face], level.Size);

        }

    }

    // Averages of what is known are passed up a pyramid and filled back down.
    private static void Inpaint(byte[] tint, byte[] water, byte[] covers, int size) {

        var sums = new List<float4[]>();
        var known = new float4[size / 2 * (size / 2)];
        var half = size / 2;

        bool Good(int x, int y) {

            for (var oy = -1; oy <= 1; oy++) {

                for (var ox = -1; ox <= 1; ox++) {

                    var i = Math.Clamp(y + oy, 0, size - 1) * size + Math.Clamp(x + ox, 0, size - 1);

                    if (water[i] > 24 || (covers[i] & Built) != 0) {

                        return false;

                    }

                }

            }

            return true;

        }

        var good = new bool[size * size];

        Parallel.For(0, size, y => {

            for (var x = 0; x < size; x++) {

                good[y * size + x] = Good(x, y);

            }

        });

        Parallel.For(0, half, y => {

            for (var x = 0; x < half; x++) {

                var sum = new float4(0, 0, 0, 0);

                for (var k = 0; k < 4; k++) {

                    var i = (2 * y + (k >> 1)) * size + 2 * x + (k & 1);

                    if (good[i]) {

                        sum += new float4(tint[i * 3], tint[i * 3 + 1], tint[i * 3 + 2], 1);

                    }

                }

                known[y * half + x] = sum;

            }

        });

        sums.Add(known);

        for (var s = half / 2; s >= 1; s /= 2) {

            var finer = sums[^1];
            var coarser = new float4[s * s];
            var width = s;

            Parallel.For(0, s, y => {

                for (var x = 0; x < width; x++) {

                    var i = 2 * y * width * 2 + 2 * x;

                    // Capped, so near ground counts for more than far.
                    var sum = finer[i] + finer[i + 1] + finer[i + 2 * width] + finer[i + 2 * width + 1];

                    coarser[y * width + x] = sum.W > 4 ? sum * (4 / sum.W) : sum;

                }

            });

            sums.Add(coarser);

        }

        for (var l = sums.Count - 2; l >= 0; l--) {

            var coarser = sums[l + 1];
            var finer = sums[l];
            var s = half >> l;

            Parallel.For(0, s, y => {

                for (var x = 0; x < s; x++) {

                    var here = finer[y * s + x];

                    if (here.W < 1) {

                        var from = Smooth(coarser, s / 2, x, y);

                        finer[y * s + x] = here + from * ((1 - here.W) / Math.Max(from.W, 1e-6f));

                    }

                }

            });

        }

        Parallel.For(0, size, y => {

            for (var x = 0; x < size; x++) {

                var i = y * size + x;

                if (good[i]) {

                    continue;

                }

                var from = Smooth(known, half, x, y);
                var scale = 1 / Math.Max(from.W, 1e-6f);

                tint[i * 3] = (byte)Math.Clamp(from.X * scale + 0.5f, 0, 255);
                tint[i * 3 + 1] = (byte)Math.Clamp(from.Y * scale + 0.5f, 0, 255);
                tint[i * 3 + 2] = (byte)Math.Clamp(from.Z * scale + 0.5f, 0, 255);

            }

        });

    }

    // The next coarser grid read between its cells at one of the finer's.
    private static float4 Smooth(float4[] grid, int size, int x, int y) {

        var fx = (x + 0.5f) / 2 - 0.5f;
        var fy = (y + 0.5f) / 2 - 0.5f;
        var ix = (int)MathF.Floor(fx);
        var iy = (int)MathF.Floor(fy);
        var tx = fx - ix;
        var ty = fy - iy;

        float4 At(int ax, int ay) {

            var cell = grid[Math.Clamp(ay, 0, size - 1) * size + Math.Clamp(ax, 0, size - 1)];

            return cell.W > 0 ? cell * (1 / cell.W) : cell;

        }

        return (At(ix, iy) * (1 - tx) + At(ix + 1, iy) * tx) * (1 - ty) + (At(ix, iy + 1) * (1 - tx) + At(ix + 1, iy + 1) * tx) * ty;

    }

    // A stored tile out of a level's faces, its border read from the faces beside it.
    private static void Cut(TerrainNode node, Level level, ReliefPackWriter pack) {

        const int Margin = 8;
        const int Wide = ReliefTile.Side + 2 * Margin;

        var tile = new ReliefTile { Tint = node.Level > Finest - ReliefField.TintAbove ? [] : new byte[ReliefTile.Texels * 3] };
        var shares = new float[Wide * Wide];
        var land = false;

        for (var y = 0; y < Wide; y++) {

            for (var x = 0; x < Wide; x++) {

                var fx = node.X * ReliefTile.Interior + x - Margin - ReliefTile.Border;
                var fy = node.Y * ReliefTile.Interior + y - Margin - ReliefTile.Border;
                var face = node.Face;

                if (fx < 0 || fy < 0 || fx >= level.Size || fy >= level.Size) {

                    var d = CubeSphere.Direction(face, -1 + (fx + 0.5) * 2 / level.Size, -1 + (fy + 0.5) * 2 / level.Size);

                    face = CubeSphere.Face(d, out var u, out var v);
                    fx = Math.Clamp((int)((u + 1) * 0.5 * level.Size), 0, level.Size - 1);
                    fy = Math.Clamp((int)((v + 1) * 0.5 * level.Size), 0, level.Size - 1);

                }

                var i = fy * level.Size + fx;

                shares[y * Wide + x] = level.Water[face][i] / 255f;

                var tx = x - Margin;
                var ty = y - Margin;

                if (tx < 0 || ty < 0 || tx >= ReliefTile.Side || ty >= ReliefTile.Side) {

                    continue;

                }

                var t = ty * ReliefTile.Side + tx;

                tile.Heights[t] = level.Heights[face][i] * Step;
                tile.Covers[t] = (byte)(level.Covers[face][i] & ~Built);
                land |= !TerrainCovers.IsWater((TerrainCover)tile.Covers[t]);

                for (var c = 0; c < 3 && tile.HasTint; c++) {

                    tile.Tint[t * 3 + c] = level.Tint[face][i * 3 + c];

                }

            }

        }

        if (!land) {

            tile.Tint = [];

            if (node.Level > 4 && tile.Heights.Max() < Unseen) {

                return;

            }

        }

        ShoreField.Fill(shares, Wide, Margin, tile);
        pack.Add(node, ReliefTile.Pack(tile, StepFor(tile, node.Level)));

    }

}

// Shore distances for a tile whose texels only know how much of them is water.
public static class ShoreField {

    public static void Fill(float[] shares, int wide, int margin, ReliefTile tile) {

        var half = wide * 2;
        var wet = new float[half * half];
        var dry = new float[half * half];

        for (var y = 0; y < half; y++) {

            for (var x = 0; x < half; x++) {

                var fx = Math.Clamp((x + 0.5f) / 2 - 0.5f, 0, wide - 1.001f);
                var fy = Math.Clamp((y + 0.5f) / 2 - 0.5f, 0, wide - 1.001f);
                var i = (int)fy * wide + (int)fx;
                var tx = fx - (int)fx;
                var ty = fy - (int)fy;
                var share = (shares[i] * (1 - tx) + shares[i + 1] * tx) * (1 - ty) + (shares[i + wide] * (1 - tx) + shares[i + wide + 1] * tx) * ty;

                wet[y * half + x] = share >= 0.5f ? 0 : 1e9f;
                dry[y * half + x] = share >= 0.5f ? 1e9f : 0;

            }

        }

        TileMaker.Envelope(wet, half);
        TileMaker.Envelope(dry, half);

        for (var y = 0; y < ReliefTile.Side; y++) {

            for (var x = 0; x < ReliefTile.Side; x++) {

                var distance = 0f;

                for (var k = 0; k < 4; k++) {

                    var h = ((y + margin) * 2 + (k >> 1)) * half + (x + margin) * 2 + (k & 1);

                    distance += wet[h] <= 0 ? 0.5f - MathF.Sqrt(dry[h]) : MathF.Sqrt(wet[h]) - 0.5f;

                }

                var i = y * ReliefTile.Side + x;
                var water = TerrainCovers.IsWater((TerrainCover)tile.Covers[i]);

                // The sign has to agree with what covers the texel.
                distance = water ? Math.Min(distance / 8, -0.1f) : Math.Max(distance / 8, 0.1f);
                tile.Shores[i] = (sbyte)Math.Clamp(Math.Round(distance * ReliefTile.ShoreSteps), -127, 127);

            }

        }

    }

}
