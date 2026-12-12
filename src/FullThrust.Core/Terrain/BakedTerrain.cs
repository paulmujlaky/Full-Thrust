using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// Gives the renderer the baked tiles behind a terrain, so surface imagery and per-pixel relief can follow the mesh.
public interface ITerrainTileSource {

    // Metres per stored height unit in tile height data.
    double HeightScale { get; }

    // The deepest tile containing the node and no deeper than it; false only if the pack lacks the face root.
    bool TryFindTile(in TerrainNode node, out TerrainNode tile);

    // Raw tile layers in TerrainTileFormat layout; scratch needs TerrainTilePack.ScratchBytes. Allocation-free and thread-safe.
    void ReadTile(in TerrainNode tile, Span<byte> albedo, Span<short> height, Span<byte> cover, Span<byte> scratch);

}

// Real elevation and land cover from a baked tile pack, smoothed with a cubic B-spline and continued below the data by a detail generator.
public sealed class BakedTerrain : ITerrain, ITerrainTileSource, IDisposable {

    private const int CacheTiles = 512;

    [ThreadStatic]
    private static Cursor? _cursor;

    private readonly TerrainTilePack _pack;
    private readonly TerrainTileCache _cache;
    private readonly ITerrainDetail _detail;
    private readonly TerrainSites _sites;
    private readonly double _radius;
    private readonly double _faceArc;
    private readonly bool _cratered;

    // The tile a thread sampled last: consecutive samples nearly always land in it, skipping the search and the cache lock.
    private sealed class Cursor {

        public BakedTerrain? Owner;
        public int Level = -1;
        public int Face;
        public int X;
        public int Y;
        public int Tile = -1;

    }

    public BakedTerrain(TerrainData data, double radius, TerrainTilePack pack, ITerrainDetail detail) {

        if (Math.Abs(pack.Radius - radius) > 1) {

            throw new InvalidDataException($"{pack.Path} was baked for radius {pack.Radius} m, not {radius} m.");

        }

        _pack = pack;
        _detail = detail;
        _radius = radius;
        _faceArc = radius * Math.PI / 2;
        _cratered = string.Equals(data.Type, "cratered", StringComparison.OrdinalIgnoreCase);
        _cache = new TerrainTileCache(pack, CacheTiles);

        HasOcean = data.Ocean;
        MinHeight = pack.MinHeight - detail.MaxAmplitude - 50;
        MaxHeight = pack.MaxHeight + detail.MaxAmplitude + 50;

        _sites = new TerrainSites(data.Sites, radius, HasOcean, direction => Data(direction, 0.5, out _).Height);

    }

    public bool HasOcean { get; }

    public double MinHeight { get; }

    public double MaxHeight { get; }

    public IReadOnlyList<TerrainSite> Sites => _sites.Sites;

    public double HeightScale => _pack.HeightScale;

    public TerrainTilePack Pack => _pack;

    public long TileLoads => _cache.Loads;

    public double Height(double3 direction, double resolution = 1.0) => Sample(direction, resolution).Height;

    public TerrainSample Sample(double3 direction, double resolution) {

        var sample = Data(direction, resolution, out var context);
        var strength = 1 - _sites.Influence(direction);

        _detail.Apply(direction, resolution, new TerrainDetailContext(context.Texel, context.Gradient, strength, context.Floor), ref sample);
        TerrainWater.Shape(ref sample);
        _sites.Apply(direction, ref sample);

        return sample;

    }

    public bool TryFindTile(in TerrainNode node, out TerrainNode tile) {

        var index = _pack.FindCovering(node);

        tile = index >= 0 ? _pack.Node(index) : default;

        return index >= 0;

    }

    public void ReadTile(in TerrainNode tile, Span<byte> albedo, Span<short> height, Span<byte> cover, Span<byte> scratch) {

        var index = _pack.Find(tile);

        if (index < 0) {

            throw new ArgumentException($"No baked tile {tile}.");

        }

        _pack.ReadAlbedo(index, albedo, scratch);
        _pack.ReadHeight(index, height, scratch);
        _pack.ReadCover(index, cover, scratch);

    }

    // Level whose texels are no wider than the resolution, so coarse chunks read prefiltered data instead of aliasing the finest.
    private int LevelFor(double resolution) {

        var level = (int)Math.Ceiling(Math.Log2(_faceArc / (TerrainTileFormat.Interior * Math.Max(resolution, 0.01))));

        return Math.Clamp(level, 0, _pack.MaxLevel);

    }

    private TerrainSample Data(double3 direction, double resolution, out TerrainDetailContext context) {

        var face = CubeSphere.Face(direction, out var u, out var v);
        var level = LevelFor(resolution);
        var sample = Data(face, u, v, level, direction, out context);

        // Neighbouring faces sample on different texel lattices, so within two texels of an edge they are blended: equally at an edge, a third each at a cube corner.
        var band = 4.0 / ((1 << level) * TerrainTileFormat.Interior);
        var wu = 1 - SmoothStep(0, band, 1 - Math.Abs(u));
        var wv = 1 - SmoothStep(0, band, 1 - Math.Abs(v));

        if (wu <= 0 && wv <= 0) {

            return sample;

        }

        var total = 1.0;
        var height = sample.Height;
        double ocean = sample.Ocean;
        double water = sample.Water;
        var waterLevel = sample.WaterLevel * sample.Water;
        double moisture = sample.Moisture;
        var gradient = context.Gradient;
        var floor = context.Floor;

        foreach (var (edge, weight) in (ReadOnlySpan<(int, double)>)[(u > 0 ? 0 : 1, wu), (v > 0 ? 2 : 3, wv)]) {

            if (weight <= 0) {

                continue;

            }

            var other = CubeSphere.Neighbour(face, edge);

            CubeSphere.Project(other, direction, out var ou, out var ov);

            var across = Data(other, ou, ov, level, direction, out var acrossContext);

            total += weight;
            height += across.Height * weight;
            ocean += across.Ocean * weight;
            water += across.Water * weight;
            waterLevel += across.WaterLevel * across.Water * weight;
            moisture += across.Moisture * weight;
            gradient += acrossContext.Gradient * weight;
            floor += acrossContext.Floor * weight;

        }

        sample.Height = height / total;
        sample.Ocean = (float)(ocean / total);
        sample.Water = (float)(water / total);
        sample.WaterLevel = water > 0 ? waterLevel / water : 0;
        sample.Moisture = (float)(moisture / total);
        context = new TerrainDetailContext(context.Texel, gradient / total, 1, floor / total);

        return sample;

    }

    private TerrainSample Data(int face, double u, double v, int level, double3 direction, out TerrainDetailContext context) {

        var cursor = _cursor ??= new Cursor();
        var cells = 1 << level;
        var x = Math.Clamp((int)Math.Floor((u + 1) * 0.5 * cells), 0, cells - 1);
        var y = Math.Clamp((int)Math.Floor((v + 1) * 0.5 * cells), 0, cells - 1);

        // The covering tile is the same for every point of a node at its level, so the cursor's tile still fits if this point's ancestor at that level is the cursor's node.
        if (cursor.Owner != this || cursor.Face != face || cursor.Level > level || (x >> (level - cursor.Level)) != cursor.X || (y >> (level - cursor.Level)) != cursor.Y || (cursor.Level < level && _pack.HasChildren(cursor.Tile))) {

            var tile = _pack.FindCovering(new TerrainNode(face, level, x, y));

            if (tile < 0) {

                throw new InvalidDataException($"{_pack.Path} has no tile under face {face}.");

            }

            var node = _pack.Node(tile);

            cursor.Owner = this;
            cursor.Tile = tile;
            cursor.Level = node.Level;
            cursor.Face = face;
            cursor.X = node.X;
            cursor.Y = node.Y;

        }

        var found = new TerrainNode(face, cursor.Level, cursor.X, cursor.Y);
        var texelFace = found.Size / TerrainTileFormat.Interior;
        var tx = (u - found.U0) / texelFace + TerrainTileFormat.Border - 0.5;
        var ty = (v - found.V0) / texelFace + TerrainTileFormat.Border - 0.5;

        TerrainSample sample;
        double du;
        double dv;
        double floor;

        while (true) {

            var entry = _cache.Get(cursor.Tile, out var version);

            sample = Read(entry, tx, ty, direction, out du, out dv, out floor);

            if (entry.IsCurrent(cursor.Tile, version)) {

                break;

            }

        }

        // Texel units to metres along the face directions.
        CubeSphere.Tangents(face, u, v, out var tu, out var tv);

        var su = texelFace * _radius;
        var sv = texelFace * _radius;
        var lu = tu.LengthSquared() * su;
        var lv = tv.LengthSquared() * sv;
        var gradient = tu * (du * HeightScale / lu) + tv * (dv * HeightScale / lv);
        // The nominal texel, the same on both sides of a face edge, so the detail's wavelengths line up there.
        var texel = _faceArc / ((1 << found.Level) * TerrainTileFormat.Interior);

        context = new TerrainDetailContext(texel, gradient, 1, floor);

        return sample;

    }

    // Cubic B-spline over the 4x4 texels around the point: C2, so normals and lighting have no creases at texel edges.
    private TerrainSample Read(TerrainTileCache.Entry entry, double tx, double ty, double3 direction, out double du, out double dv, out double floor) {

        const int Side = TerrainTileFormat.Size;

        var ix = (int)Math.Floor(tx);
        var iy = (int)Math.Floor(ty);
        var fx = tx - ix;
        var fy = ty - iy;

        Span<double> wx = stackalloc double[4];
        Span<double> wy = stackalloc double[4];
        Span<double> dx = stackalloc double[4];
        Span<double> dy = stackalloc double[4];

        Spline(fx, wx, dx);
        Spline(fy, wy, dy);

        var height = 0.0;
        var gx = 0.0;
        var gy = 0.0;
        var heights = entry.Height;

        for (var j = 0; j < 4; j++) {

            var row = (iy - 1 + j) * Side + ix - 1;
            var h = 0.0;
            var hx = 0.0;

            for (var i = 0; i < 4; i++) {

                double value = heights[row + i];

                h += wx[i] * value;
                hx += dx[i] * value;

            }

            height += wy[j] * h;
            gx += wy[j] * hx;
            gy += dy[j] * h;

        }

        du = gx;
        dv = gy;

        // Cover takes the nearest texel of a slightly jittered position, so class borders wander instead of following the texel grid.
        var jitter = Jitter(direction);
        var jx = Math.Clamp(tx + jitter.X, 2, Side - 3);
        var jy = Math.Clamp(ty + jitter.Y, 2, Side - 3);
        var cx = (int)Math.Round(jx);
        var cy = (int)Math.Round(jy);
        var cover = (TerrainCover)entry.Cover[cy * Side + cx];

        Neighbour(entry.Cover, Side, jx, jy, cover, out var neighbour, out var neighbourShare);

        // Bilinear share of maria.
        var bx = (int)Math.Floor(tx);
        var by = (int)Math.Floor(ty);
        var ox = tx - bx;
        var oy = ty - by;
        var mare = 0.0;

        floor = 0;

        for (var k = 0; k < 4; k++) {

            var kx = k & 1;
            var ky = k >> 1;
            var w = (kx == 0 ? 1 - ox : ox) * (ky == 0 ? 1 - oy : oy);
            var c = (TerrainCover)entry.Cover[(by + ky) * Side + bx + kx];

            mare += c == TerrainCover.Mare ? w : 0;
            floor += w * _detail.Floor(c);

        }

        var sample = new TerrainSample {

            Height = height * HeightScale,
            Moisture = _cratered ? (float)mare : 0.5f,
            Cover = cover,
            Neighbour = neighbour,
            NeighbourShare = neighbourShare,

        };

        // B-spline filtered water, so the shoreline never follows the texel grid.
        if (HasOcean) {

            TerrainWater.Filter(entry.Cover, entry.Height, Side, tx, ty, HeightScale, ref sample);

        }

        return sample;

    }

    // The land cover with the most weight around (x, y) after the centre's own, and its share of the two; water is left to TerrainWater.
    private static void Neighbour(ReadOnlySpan<byte> covers, int side, double x, double y, TerrainCover centre, out TerrainCover neighbour, out float share) {

        Span<double> shares = stackalloc double[TerrainCovers.Count];

        shares.Clear();

        // Four quadratic B-splines half a texel apart on the diagonals: a kernel some four texels wide, so borders ease over two texels or so.
        for (var k = 0; k < 4; k++) {

            Accumulate(covers, side, x + ((k & 1) == 0 ? -0.5 : 0.5), y + ((k & 2) == 0 ? -0.5 : 0.5), shares);

        }

        neighbour = TerrainCover.None;
        share = 0;

        var best = 0.0;

        for (var c = 0; c < TerrainCovers.Count; c++) {

            var candidate = (TerrainCover)c;

            if (candidate == centre || candidate == TerrainCover.None || TerrainCovers.IsWater(candidate) || shares[c] <= best) {

                continue;

            }

            best = shares[c];
            neighbour = candidate;

        }

        if (best > 0) {

            var own = shares[Math.Min((int)centre, TerrainCovers.Count - 1)];

            share = (float)(best / (best + own));

        }

    }

    // Adds a quarter of the quadratic B-spline weights over the 3x3 texels nearest (x, y) to each cover's share.
    private static void Accumulate(ReadOnlySpan<byte> covers, int side, double x, double y, Span<double> shares) {

        var cx = (int)Math.Round(x);
        var cy = (int)Math.Round(y);

        Span<double> wx = stackalloc double[3];
        Span<double> wy = stackalloc double[3];

        TerrainWater.Quadratic(x - cx, wx);
        TerrainWater.Quadratic(y - cy, wy);

        for (var j = 0; j < 3; j++) {

            for (var i = 0; i < 3; i++) {

                var c = Math.Min((int)covers[(cy - 1 + j) * side + cx - 1 + i], TerrainCovers.Count - 1);

                shares[c] += 0.25 * wx[i] * wy[j];

            }

        }

    }

    private static double SmoothStep(double edge0, double edge1, double x) {

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);

        return t * t * (3 - 2 * t);

    }

    private static void Spline(double t, Span<double> w, Span<double> d) {

        var s = 1 - t;
        var t2 = t * t;
        var t3 = t2 * t;

        w[0] = s * s * s / 6;
        w[1] = (3 * t3 - 6 * t2 + 4) / 6;
        w[2] = (-3 * t3 + 3 * t2 + 3 * t + 1) / 6;
        w[3] = t3 / 6;

        d[0] = -s * s / 2;
        d[1] = (3 * t2 - 4 * t) / 2;
        d[2] = (-3 * t2 + 2 * t + 1) / 2;
        d[3] = t2 / 2;

    }

    // Smooth offsets of up to about half a texel, from a hash lattice far finer than any tile.
    private double2 Jitter(double3 direction) {

        var p = direction * (_radius / 180);
        var a = ValueNoise(p.X, p.Y, p.Z) - 0.5;
        var b = ValueNoise(p.Y + 31.4, p.Z - 17.2, p.X + 5.9) - 0.5;

        return new double2(a, b);

    }

    private static double ValueNoise(double x, double y, double z) {

        var fx = Math.Floor(x);
        var fy = Math.Floor(y);
        var fz = Math.Floor(z);
        var tx = x - fx;
        var ty = y - fy;
        var tz = z - fz;

        tx = tx * tx * (3 - 2 * tx);
        ty = ty * ty * (3 - 2 * ty);
        tz = tz * tz * (3 - 2 * tz);

        var sum = 0.0;

        for (var corner = 0; corner < 8; corner++) {

            var cx = corner & 1;
            var cy = (corner >> 1) & 1;
            var cz = (corner >> 2) & 1;
            var w = (cx == 0 ? 1 - tx : tx) * (cy == 0 ? 1 - ty : ty) * (cz == 0 ? 1 - tz : tz);

            sum += w * Hash(fx + cx, fy + cy, fz + cz);

        }

        return sum;

    }

    private static double Hash(double x, double y, double z) {

        unchecked {

            var h = (ulong)(long)x * 0x9E3779B97F4A7C15UL ^ (ulong)(long)y * 0xC2B2AE3D27D4EB4FUL ^ (ulong)(long)z * 0x165667B19E3779F9UL;

            h ^= h >> 33;
            h *= 0xFF51AFD7ED558CCDUL;
            h ^= h >> 33;

            return (h >> 11) * (1.0 / (1UL << 53));

        }

    }

    public void Dispose() => _pack.Dispose();

}
