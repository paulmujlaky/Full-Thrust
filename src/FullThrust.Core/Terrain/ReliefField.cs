using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// Shares of the ground covers the palette tells apart; they sum to one on land.
public enum GroundKind {

    Forest,
    Shrub,
    Grass,
    Crop,
    Bare,
    Snow,
    Wetland,
    Tundra,

}

[InlineArray(Count)]
public struct GroundShares {

    public const int Count = 8;

    private float _element;

    private static readonly sbyte[] Kinds = Build();

    // Which share a stored cover adds to, or -1 for water.
    public static int KindOf(byte cover) => Kinds[cover];

    private static sbyte[] Build() {

        var kinds = new sbyte[256];

        Array.Fill(kinds, (sbyte)GroundKind.Grass);

        void Set(TerrainCover cover, int kind) => kinds[(int)cover] = (sbyte)kind;

        Set(TerrainCover.Ocean, -1);
        Set(TerrainCover.Water, -1);
        Set(TerrainCover.Snow, (int)GroundKind.Snow);
        Set(TerrainCover.Bare, (int)GroundKind.Bare);
        Set(TerrainCover.Sparse, (int)GroundKind.Bare);
        Set(TerrainCover.Shrub, (int)GroundKind.Shrub);
        Set(TerrainCover.Crop, (int)GroundKind.Crop);
        Set(TerrainCover.NeedleForest, (int)GroundKind.Forest);
        Set(TerrainCover.BroadleafForest, (int)GroundKind.Forest);
        Set(TerrainCover.MixedForest, (int)GroundKind.Forest);
        Set(TerrainCover.Wetland, (int)GroundKind.Wetland);
        Set(TerrainCover.Mangrove, (int)GroundKind.Wetland);
        Set(TerrainCover.Tundra, (int)GroundKind.Tundra);

        return kinds;

    }

}

// What the measurements say about one point.
public struct ReliefPoint {

    // Metres above sea level of dry ground here, and its rise per metre across the surface.
    public double Land;
    public double3 Gradient;

    // Signed metres to the nearest shore, negative over water.
    public double Shore;

    // The surface of the nearest lake, and the sea's bed.
    public double LakeLevel;
    public double SeaBed;

    // 0..1 of the water nearby that is sea rather than lake.
    public double Sea;

    // Metres between the measurements made here, easing from one spacing to another at a region's edge, and those between the texels read.
    public double Spacing;
    public double Texel;

    public GroundShares Shares;

    // 0..1 of the wet ground that is mangrove.
    public float Mangrove;

}

// The Earth as measured: every pack's tiles together, the deepest one covering a point read with a cubic B-spline.
public sealed class ReliefField : IDisposable {

    // Levels over the world's finest at which the colour ends: it changes slowly, and hardly compresses.
    public const int TintAbove = 3;

    private const int CacheTiles = 1100;

    // Points a side at which a tile knows how finely the ground there was measured.
    private const int DepthSide = 9;

    private readonly ReliefPack[] _packs;
    private readonly ReliefRegion[] _regions;
    private readonly (double3 From, double3 To, double3 Centre, double Reach)[] _spines;
    private readonly Dictionary<ulong, (int Pack, long Offset, int Length)> _tiles;
    private readonly double _radius;
    private readonly double _faceArc;

    private readonly Lock _lock = new();
    private readonly Entry[] _entries = new Entry[CacheTiles];
    private readonly Dictionary<ulong, Entry> _held = new(CacheTiles * 2);

    private int _made;
    private int _clock;

    [ThreadStatic]
    private static Cursor[]? _cursors;

    [ThreadStatic]
    private static byte[]? _scratch;

    private sealed class Entry {

        public readonly ReliefTile Tile = new();
        public readonly float[] Depths = new float[DepthSide * DepthSide];

        // Odd while the tile is being read in; a reader who finds it changed starts again.
        public int Version;
        public ulong Key = ulong.MaxValue;
        public volatile bool Ready;
        public bool Used;

    }

    // The tile a thread read last at each of a few levels.
    private struct Cursor {

        public ReliefField? Owner;
        public TerrainNode Asked;
        public TerrainNode Found;
        public Entry? Entry;
        public int Version;

    }

    public ReliefField(IEnumerable<ReliefPack> packs, double radius) {

        _packs = packs.ToArray();
        _radius = radius;
        _faceArc = radius * Math.PI / 2;
        _tiles = new(_packs.Sum(p => p.Tiles.Count));

        for (var p = 0; p < _packs.Length; p++) {

            foreach (var (key, offset, length) in _packs[p].Tiles) {

                _tiles[key] = (p, offset, length);

            }

        }

        BaseLevel = _packs[0].Level;
        _regions = _packs.SelectMany(p => p.Regions).ToArray();

        _spines = _regions.Select(r => {

            var from = TerrainSites.Direction(r.Latitude * Math.PI / 180, r.Longitude * Math.PI / 180);
            var to = TerrainSites.Direction(r.ToLatitude * Math.PI / 180, r.ToLongitude * Math.PI / 180);

            return (from, to, double3.Normalize(from + to), (from - to).Length() / 2 + (r.Radius + r.Blend) / radius);

        }).ToArray();

    }

    public int BaseLevel { get; }

    public IReadOnlyList<ReliefRegion> Regions => _regions;

    public double Radius => _radius;

    // Metres between texels at a level.
    public double Spacing(double level) => _faceArc / (ReliefTile.Interior * Math.Pow(2, level));

    // 1 within a region, easing to 0 past its blend.
    public static double Share(in ReliefRegion region, double3 from, double3 to, double radius, double3 direction) {

        var ab = to - from;
        var t = Math.Clamp(double3.Dot(direction - from, ab) / Math.Max(double3.Dot(ab, ab), 1e-30), 0, 1);
        var distance = (direction - (from + ab * t)).Length() * radius;

        return 1 - Noise.SmoothStep(region.Radius, region.Radius + region.Blend, distance);

    }

    private double Depth(double3 direction, double reach) {

        var depth = (double)BaseLevel;

        for (var i = 0; i < _regions.Length; i++) {

            var (from, to, centre, far) = _spines[i];

            if ((direction - centre).LengthSquared() > (far + reach) * (far + reach) * 1.05) {

                continue;

            }

            depth = Math.Max(depth, double.Lerp(BaseLevel, _regions[i].Level, Share(_regions[i], from, to, _radius, direction)));

        }

        return depth;

    }

    private int LevelFor(double resolution) => Math.Clamp((int)Math.Ceiling(Math.Log2(_faceArc / (ReliefTile.Interior * Math.Max(resolution, 0.01))) - 1e-6), 0, 20);

    // Everything known about a point, read from texels no wider than resolution where there are any.
    public void Sample(double3 direction, double resolution, bool shares, out ReliefPoint point) {

        var level = LevelFor(resolution);
        var face = CubeSphere.Face(direction, out var u, out var v);
        var reach = 2.0 / (ReliefTile.Interior << Math.Min(level, 10));

        if (Within(u, v, reach)) {

            Read(face, u, v, level, shares, out point);
            return;

        }

        // Tiles only reach a few texels past their face, and a region's are smaller than the world's.
        for (var f = 0; f < 6; f++) {

            if (CubeSphere.Project(f, direction, out var fu, out var fv) && Math.Max(Math.Abs(fu), Math.Abs(fv)) < 1 + reach) {

                reach = Math.Min(reach, 2.0 / (ReliefTile.Interior << Find(f, fu, fv, level, 0).Found.Level));

            }

        }

        if (Within(u, v, reach)) {

            Read(face, u, v, level, shares, out point);
            return;

        }

        // Faces hold their own lattices, so within a texel of an edge what they say is mixed.
        point = default;

        var total = 0.0;

        for (var f = 0; f < 6; f++) {

            if (!CubeSphere.Project(f, direction, out var fu, out var fv)) {

                continue;

            }

            var w = Seam(fu, reach) * Seam(fv, reach);

            if (w <= 0) {

                continue;

            }

            Read(f, fu, fv, level, shares, out var part);
            total += w;

            point.Land += w * part.Land;
            point.Gradient += part.Gradient * w;
            point.Shore += w * part.Shore;
            point.LakeLevel += w * part.LakeLevel;
            point.SeaBed += w * part.SeaBed;
            point.Sea += w * part.Sea;
            point.Spacing += w * part.Spacing;
            point.Texel += w * part.Texel;
            point.Mangrove += (float)w * part.Mangrove;

            for (var k = 0; k < GroundShares.Count; k++) {

                point.Shares[k] += (float)w * part.Shares[k];

            }

        }

        var scale = 1 / total;

        point.Land *= scale;
        point.Gradient *= scale;
        point.Shore *= scale;
        point.LakeLevel *= scale;
        point.SeaBed *= scale;
        point.Sea *= scale;
        point.Spacing *= scale;
        point.Texel *= scale;
        point.Mangrove *= (float)scale;

        for (var k = 0; k < GroundShares.Count; k++) {

            point.Shares[k] *= (float)scale;

        }

    }

    private static bool Within(double u, double v, double reach) => Math.Abs(u) <= 1 - reach && Math.Abs(v) <= 1 - reach;

    private static double Seam(double t, double reach) => Noise.SmoothStep(1 + reach, 1 - reach, Math.Abs(t));

    // The land's colour as satellites see it, in linear light, with the ground shares it averages over; false where there is none.
    public bool Tint(double3 direction, double resolution, out float3 color, out GroundShares shares) {

        color = default;
        shares = default;

        var face = CubeSphere.Face(direction, out var u, out var v);

        while (true) {

            ref var cursor = ref Find(face, u, v, Math.Min(LevelFor(resolution), BaseLevel - TintAbove), 1);
            var entry = cursor.Entry!;
            var version = cursor.Version;
            var tile = entry.Tile;

            Local(cursor.Found, u, v, out var x, out var y);

            var ix = (int)Math.Floor(x);
            var iy = (int)Math.Floor(y);
            Span<float> wx = stackalloc float[4];
            Span<float> wy = stackalloc float[4];

            Spline((float)(x - ix), wx);
            Spline((float)(y - iy), wy);

            var tint = tile.Tint;
            var sum = float3.Zero;
            var land = 0f;

            shares = default;

            if (tint.Length > 0) {

                for (var j = 0; j < 4; j++) {

                    for (var i = 0; i < 4; i++) {

                        var t = (iy - 1 + j) * ReliefTile.Side + ix - 1 + i;
                        var w = wx[i] * wy[j];
                        var kind = GroundShares.KindOf(tile.Covers[t]);

                        // The tint runs on under the water, painted in from the land beside it.
                        sum += new float3(Linear[tint[t * 3]], Linear[tint[t * 3 + 1]], Linear[tint[t * 3 + 2]]) * w;

                        if (kind >= 0) {

                            shares[kind] += w;
                            land += w;

                        }

                    }

                }

            }

            if (Volatile.Read(ref entry.Version) != version) {

                cursor.Owner = null;
                continue;

            }

            if (land <= 0) {

                return false;

            }

            for (var k = 0; k < GroundShares.Count; k++) {

                shares[k] /= land;

            }

            color = sum;

            return true;

        }

    }

    private static readonly float[] Linear = Enumerable.Range(0, 256).Select(i => {

        var c = i / 255f;

        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

    }).ToArray();

    private void Read(int face, double u, double v, int level, bool shares, out ReliefPoint point) {

        while (true) {

            ref var cursor = ref Find(face, u, v, level, 0);
            var entry = cursor.Entry!;
            var version = cursor.Version;

            Read(entry, cursor.Found, face, u, v, shares, out point);

            if (Volatile.Read(ref entry.Version) == version) {

                return;

            }

            cursor.Owner = null;

        }

    }

    private static void Local(in TerrainNode node, double u, double v, out double x, out double y) {

        var scale = ReliefTile.Interior / node.Size;

        x = (u - node.U0) * scale + ReliefTile.Border - 0.5;
        y = (v - node.V0) * scale + ReliefTile.Border - 0.5;

    }

    private void Read(Entry entry, in TerrainNode node, int face, double u, double v, bool wanted, out ReliefPoint point) {

        point = default;
        Local(node, u, v, out var x, out var y);

        var ix = (int)Math.Floor(x);
        var iy = (int)Math.Floor(y);
        Span<float> wx = stackalloc float[4];
        Span<float> wy = stackalloc float[4];
        Span<float> dx = stackalloc float[4];
        Span<float> dy = stackalloc float[4];

        Spline((float)(x - ix), wx);
        Spline((float)(y - iy), wy);
        Slopes((float)(x - ix), dx);
        Slopes((float)(y - iy), dy);

        var tile = entry.Tile;
        var heights = tile.Heights;
        var covers = tile.Covers;
        var shores = tile.Shores;

        // Heights are taken from the middle of the stencil, so floats keep their precision on high ground.
        var middle = heights[iy * ReliefTile.Side + ix];
        var mangrove = 0f;

        // Four texels at once, whose weights on land, lake or sea are masked off for the others.
        var acrossWeight = Vector128.Create<float>(wx);
        var acrossSlope = Vector128.Create<float>(dx);
        var middles = Vector128.Create(middle);
        var lands = Vector128<float>.Zero;
        var rises = Vector128<float>.Zero;
        var slopesX = Vector128<float>.Zero;
        var slopesY = Vector128<float>.Zero;
        var biasX = Vector128<float>.Zero;
        var biasY = Vector128<float>.Zero;
        var ways = Vector128<float>.Zero;
        var seas = Vector128<float>.Zero;
        var beds = Vector128<float>.Zero;
        var lakes = Vector128<float>.Zero;
        var levels = Vector128<float>.Zero;

        for (var j = 0; j < 4; j++) {

            var row = (iy - 1 + j) * ReliefTile.Side + ix - 1;
            var kinds = Vector128.CreateScalar(MemoryMarshal.Read<uint>(covers.AsSpan(row, 4))).AsByte();
            var kind = Vector128.WidenLower(Vector128.WidenLower(kinds));
            var isSea = Vector128.Equals(kind, Vector128.Create((uint)TerrainCover.Ocean)).AsSingle();
            var isLake = Vector128.Equals(kind, Vector128.Create((uint)TerrainCover.Water)).AsSingle();
            var isWet = isSea | isLake;
            var h = Vector128.Create<float>(heights.AsSpan(row, 4)) - middles;
            var far = Vector128.ConvertToSingle(Vector128.WidenLower(Vector128.WidenLower(Vector128.CreateScalar(MemoryMarshal.Read<int>(MemoryMarshal.AsBytes(shores.AsSpan(row, 4)))).AsSByte())));

            var w = acrossWeight * wy[j];
            var dry = Vector128.AndNot(w, isWet);
            var turnX = Vector128.AndNot(acrossSlope * wy[j], isWet);
            var turnY = Vector128.AndNot(acrossWeight * dy[j], isWet);

            ways += w * far;
            seas += w & isSea;
            beds += (w & isSea) * h;
            lakes += w & isLake;
            levels += (w & isLake) * h;
            lands += dry;
            rises += dry * h;
            slopesX += turnX * h;
            slopesY += turnY * h;
            biasX += turnX;
            biasY += turnY;

            for (var i = 0; i < 4 && wanted; i++) {

                var cover = covers[row + i];
                var share = GroundShares.KindOf(cover);

                if (share >= 0) {

                    point.Shares[share] += w[i];
                    mangrove += cover == (byte)TerrainCover.Mangrove ? w[i] : 0;

                }

            }

        }

        var land = Vector128.Sum(lands);
        var height = Vector128.Sum(rises);
        var gx = Vector128.Sum(slopesX);
        var gy = Vector128.Sum(slopesY);
        var ax = Vector128.Sum(biasX);
        var ay = Vector128.Sum(biasY);
        var shore = Vector128.Sum(ways);
        var sea = Vector128.Sum(seas);
        var bed = Vector128.Sum(beds);
        var lake = Vector128.Sum(lakes);
        var level = Vector128.Sum(levels);

        var size = node.Size / ReliefTile.Interior;
        var texel = size * _faceArc / 2;

        point.Texel = texel;
        point.Shore = shore / ReliefTile.ShoreSteps * texel;
        point.Sea = sea + lake > 0 ? sea / (sea + lake) : 1;
        point.SeaBed = sea > 0 ? middle + bed / sea : 0;
        point.LakeLevel = lake > 0 ? middle + level / lake : 0;

        if (land > 1e-4f) {

            var mean = height / land;

            point.Land = middle + mean;

            // Along the face's axes, which on the sphere are not quite square to one another nor of one length.
            CubeSphere.Tangents(face, u, v, out var tu, out var tv);

            var su = (gx - mean * ax) / (land * size * _radius);
            var sv = (gy - mean * ay) / (land * size * _radius);
            var uu = tu.LengthSquared();
            var vv = tv.LengthSquared();
            var uv = double3.Dot(tu, tv);
            var determinant = uu * vv - uv * uv;

            point.Gradient = tu * ((su * vv - sv * uv) / determinant) + tv * ((sv * uu - su * uv) / determinant);

            if (wanted) {

                for (var k = 0; k < GroundShares.Count; k++) {

                    point.Shares[k] /= land;

                }

                point.Mangrove = mangrove / land;

            }

        } else {

            point.Land = lake > sea ? point.LakeLevel : 0;

            if (wanted) {

                point.Shares[(int)GroundKind.Grass] = 1;

            }

        }

        // How finely the ground was measured, between the points the tile knows it at.
        var px = Math.Clamp((u - node.U0) / node.Size * (DepthSide - 1), 0, DepthSide - 1.0001);
        var py = Math.Clamp((v - node.V0) / node.Size * (DepthSide - 1), 0, DepthSide - 1.0001);
        var at = (int)py * DepthSide + (int)px;
        var fx = (float)(px - (int)px);
        var fy = (float)(py - (int)py);
        var depths = entry.Depths;
        var depth = (depths[at] * (1 - fx) + depths[at + 1] * fx) * (1 - fy) + (depths[at + DepthSide] * (1 - fx) + depths[at + DepthSide + 1] * fx) * fy;

        point.Spacing = _faceArc / ReliefTile.Interior * Math.Exp(-depth * Ln2);

    }

    private const double Ln2 = 0.69314718055994531;

    private static void Spline(float t, Span<float> w) {

        var s = 1 - t;

        w[0] = s * s * s / 6;
        w[1] = (4 - 6 * t * t + 3 * t * t * t) / 6;
        w[2] = (4 - 6 * s * s + 3 * s * s * s) / 6;
        w[3] = t * t * t / 6;

    }

    private static void Slopes(float t, Span<float> w) {

        var s = 1 - t;

        w[0] = -s * s / 2;
        w[1] = (3 * t * t - 4 * t) / 2;
        w[2] = -(3 * s * s - 4 * s) / 2;
        w[3] = t * t / 2;

    }

    // The deepest tile there is over a point, no deeper than level. use keeps the callers that read different levels by turns from pushing each other out.
    private ref Cursor Find(int face, double u, double v, int level, int use) {

        var cursors = _cursors ??= new Cursor[4];
        ref var cursor = ref cursors[use];
        var cells = 1 << level;
        var x = Math.Clamp((int)Math.Floor((u + 1) * 0.5 * cells), 0, cells - 1);
        var y = Math.Clamp((int)Math.Floor((v + 1) * 0.5 * cells), 0, cells - 1);
        var asked = new TerrainNode(face, level, x, y);

        if (cursor.Owner == this && cursor.Asked == asked) {

            return ref cursor;

        }

        var node = asked;

        while (!_tiles.ContainsKey(node.Key)) {

            if (node.Level == 0) {

                throw new InvalidDataException("The terrain packs hold nothing for a whole face. Make them again with tools/fetch-terrain.sh.");

            }

            node = node.Parent;

        }

        if (cursor.Owner != this || cursor.Found != node || Volatile.Read(ref cursor.Entry!.Version) != cursor.Version) {

            cursor.Entry = Hold(node);
            cursor.Version = Volatile.Read(ref cursor.Entry.Version);
            cursor.Found = node;

        }

        cursor.Entry!.Used = true;
        cursor.Asked = asked;
        cursor.Owner = this;

        // Taken for another tile between finding it and noting its version.
        if (cursor.Entry.Key != node.Key || (cursor.Version & 1) != 0) {

            cursor.Owner = null;

            return ref Find(face, u, v, level, use);

        }

        return ref cursor;

    }

    private Entry Hold(in TerrainNode node) {

        Entry entry;

        lock (_lock) {

            if (_held.TryGetValue(node.Key, out entry!)) {

                goto wait;

            }

            entry = Victim();
            _held.Remove(entry.Key);
            _held[node.Key] = entry;
            Interlocked.Increment(ref entry.Version);
            entry.Ready = false;
            entry.Key = node.Key;
            entry.Used = true;

        }

        var (pack, offset, length) = _tiles[node.Key];

        _packs[pack].Read(offset, length, entry.Tile, ref _scratch!);

        for (var i = 0; i < DepthSide * DepthSide; i++) {

            entry.Depths[i] = (float)Depth(CubeSphere.Direction(node.Face, node.U0 + i % DepthSide * node.Size / (DepthSide - 1), node.V0 + i / DepthSide * node.Size / (DepthSide - 1)), 0);

        }

        Interlocked.Increment(ref entry.Version);
        entry.Ready = true;

        return entry;

        wait:

        var spin = new SpinWait();

        while (!entry.Ready && entry.Key == node.Key) {

            spin.SpinOnce();

        }

        return entry;

    }

    // A tile nobody has read since the clock's hand last passed.
    private Entry Victim() {

        if (_made < CacheTiles) {

            return _entries[_made++] = new Entry();

        }

        while (true) {

            var entry = _entries[_clock];

            _clock = (_clock + 1) % CacheTiles;

            if (!entry.Ready) {

                continue;

            }

            if (!entry.Used) {

                return entry;

            }

            entry.Used = false;

        }

    }

    public void Dispose() {

        foreach (var pack in _packs) {

            pack.Dispose();

        }

    }

}
