using Brutal.Numerics;
using FullThrust.Core.Terrain;

namespace FullThrust.TerrainBake;

// Builds a tile straight from the sources at its own spacing.
public sealed class TileMaker(IHeights land, IHeights sea, Covers covers) {

    // Texels past a tile's border that shore distances and town fillings still see.
    private const int Margin = 9;
    private const int Wide = ReliefTile.Side + 2 * Margin;
    private const int Half = Wide * 2;

    // Metres either side of sea level at which water counts as the sea: surely, and where the coarse map of the sea floor does not take it for land, as it does beside cliffs.
    private const float Sea = 0.4f;
    private const float NearSea = 1.6f;

    // Metres water that joins the sea may read over it and still belong to it.
    private const float Tidal = 60;

    // Texels round a point its water's level is looked for in.
    private const int LevelReach = 3;

    private const byte LakeKind = 1;
    private const byte SeaKind = 2;
    private const byte JoinedKind = 3;

    private readonly byte[] _kinds = new byte[Wide * Wide];
    private readonly float[] _levels = new float[Wide * Wide];

    private readonly double[] _latitudes = new double[Lattice * Lattice];
    private readonly double[] _longitudes = new double[Lattice * Lattice];
    private readonly byte[] _water = new byte[Half * Half];
    private readonly ushort[] _counts = new ushort[Wide * Wide * 12];
    private readonly byte[] _classes = new byte[Wide * Wide];
    private readonly byte[] _built = new byte[Wide * Wide];
    private readonly float[] _heights = new float[Wide * Wide];
    private readonly float[] _scratch = new float[Wide * Wide];
    private readonly float[] _wet = new float[Half * Half];
    private readonly float[] _dry = new float[Half * Half];

    // Latitude and longitude are worked out this far apart and read between.
    private const int Lattice = 41;
    private const double Stride = Wide / (double)(Lattice - 1);

    private Covers.Cursor _cursor;
    private bool _direct;
    private TerrainNode _node;

    public ReliefTile Tile { get; } = new();

    // Shares of each texel under water and under towns, 0 to 255, for coarser tiles made from this one.
    public byte[] WaterShare { get; } = new byte[ReliefTile.Texels];
    public byte[] BuiltShare { get; } = new byte[ReliefTile.Texels];

    public bool HasLand { get; private set; }

    public bool HasWater { get; private set; }

    public void Make(in TerrainNode node) {

        _node = node;
        Locate();
        ReadCovers();
        ReadHeights();
        LevelTowns();
        Distances();
        Fill();

    }

    private double Face(double texel, double start) => start + (texel - Margin - ReliefTile.Border) / ReliefTile.Interior * _node.Size;

    private void Locate() {

        var centre = double.NaN;

        _direct = false;

        for (var y = 0; y < Lattice; y++) {

            for (var x = 0; x < Lattice; x++) {

                At(x * Stride, y * Stride, out var latitude, out var longitude);

                if (double.IsNaN(centre)) {

                    centre = longitude;

                }

                longitude -= Math.Round((longitude - centre) / 360) * 360;
                _latitudes[y * Lattice + x] = latitude;
                _longitudes[y * Lattice + x] = longitude;
                _direct |= Math.Abs(latitude) > 84;

            }

        }

    }

    private void At(double x, double y, out double latitude, out double longitude) {

        var d = CubeSphere.Direction(_node.Face, Face(x, _node.U0), Face(y, _node.V0));

        latitude = Math.Asin(Math.Clamp(d.Y, -1, 1)) * 180 / Math.PI;
        longitude = Math.Atan2(-d.Z, d.X) * 180 / Math.PI;

    }

    private void Place(double x, double y, out double latitude, out double longitude) {

        if (_direct) {

            At(x, y, out latitude, out longitude);
            return;

        }

        x /= Stride;
        y /= Stride;

        var ix = Math.Min((int)x, Lattice - 2);
        var iy = Math.Min((int)y, Lattice - 2);
        var tx = x - ix;
        var ty = y - iy;
        var i = iy * Lattice + ix;

        latitude = (_latitudes[i] * (1 - tx) + _latitudes[i + 1] * tx) * (1 - ty) + (_latitudes[i + Lattice] * (1 - tx) + _latitudes[i + Lattice + 1] * tx) * ty;
        longitude = (_longitudes[i] * (1 - tx) + _longitudes[i + 1] * tx) * (1 - ty) + (_longitudes[i + Lattice] * (1 - tx) + _longitudes[i + Lattice + 1] * tx) * ty;
        longitude -= Math.Round(longitude / 360) * 360;

    }

    // Sixteen looks at the land cover to a texel.
    private void ReadCovers() {

        Array.Clear(_counts);

        for (var hy = 0; hy < Half; hy++) {

            for (var hx = 0; hx < Half; hx++) {

                var wet = 0;
                var texel = hy / 2 * Wide + hx / 2;

                for (var k = 0; k < 4; k++) {

                    Place((hx + 0.25 + 0.5 * (k & 1)) / 2, (hy + 0.25 + 0.5 * (k >> 1)) / 2, out var latitude, out var longitude);

                    var cover = covers.Sample(latitude, longitude, ref _cursor);

                    if (cover == Covers.Unknown) {

                        // Nobody mapped the open sea, nor Antarctica.
                        var bed = sea.Sample(latitude, longitude);

                        cover = bed <= 0 && !(latitude < -60 && bed > -5) ? Covers.Water : Covers.Snow;

                    }

                    wet += cover == Covers.Water ? 1 : 0;
                    _counts[texel * 12 + (cover == Covers.Mangrove ? 11 : cover / 10)]++;

                }

                _water[hy * Half + hx] = (byte)(wet >= 2 ? 1 : 0);

            }

        }

        for (var i = 0; i < _classes.Length; i++) {

            var best = 0;
            var most = 0;

            for (var c = 1; c < 12; c++) {

                if (c is 5 or 8 || _counts[i * 12 + c] <= most) {

                    continue;

                }

                most = _counts[i * 12 + c];
                best = c;

            }

            _classes[i] = (byte)best;
            _built[i] = (byte)_counts[i * 12 + 5];

        }

        // Under towns and open water, whatever grows nearest.
        for (var pass = 0; pass < Margin; pass++) {

            var changed = false;

            for (var i = 0; i < _classes.Length; i++) {

                var x = i % Wide;
                var y = i / Wide;

                if (_classes[i] != 0) {

                    continue;

                }

                for (var k = 0; k < 4 && _classes[i] == 0; k++) {

                    var nx = x + (k == 0 ? -1 : k == 1 ? 1 : 0);
                    var ny = y + (k == 2 ? -1 : k == 3 ? 1 : 0);

                    if (nx >= 0 && ny >= 0 && nx < Wide && ny < Wide && _classes[ny * Wide + nx] is not 0 and < 100 and var found) {

                        _classes[i] = (byte)(found + 100);
                        changed = true;

                    }

                }

            }

            for (var i = 0; i < _classes.Length; i++) {

                _classes[i] = (byte)(_classes[i] % 100);

            }

            if (!changed) {

                break;

            }

        }

    }

    private void ReadHeights() {

        for (var i = 0; i < _heights.Length; i++) {

            Place(i % Wide + 0.5, i / Wide + 0.5, out var latitude, out var longitude);
            _heights[i] = land.Sample(latitude, longitude);

        }

    }

    // Radar sees roofs: towns are cut down to the streets between them.
    private void LevelTowns() {

        var spacing = _node.Size / ReliefTile.Interior * 5_003_771;

        if (spacing > 160) {

            return;

        }

        var reach = spacing > 60 ? 1 : 2;

        Array.Copy(_heights, _scratch, _heights.Length);

        for (var y = reach; y < Wide - reach; y++) {

            for (var x = reach; x < Wide - reach; x++) {

                var i = y * Wide + x;

                if (_built[i] < 4) {

                    continue;

                }

                var lowest = float.MaxValue;

                for (var oy = -reach; oy <= reach; oy++) {

                    for (var ox = -reach; ox <= reach; ox++) {

                        lowest = Math.Min(lowest, _scratch[i + oy * Wide + ox]);

                    }

                }

                _heights[i] = float.IsNaN(lowest) ? _heights[i] : lowest;

            }

        }

    }

    // Exact distances between half-texel cells, by Felzenszwalb and Huttenlocher's lower envelopes.
    private void Distances() {

        for (var i = 0; i < _water.Length; i++) {

            _wet[i] = _water[i] != 0 ? 0 : 1e9f;
            _dry[i] = _water[i] != 0 ? 1e9f : 0;

        }

        Envelope(_wet, Half);
        Envelope(_dry, Half);

    }

    public static void Envelope(float[] field, int Half) {

        Span<float> line = stackalloc float[Half];
        Span<int> spots = stackalloc int[Half];
        Span<float> bounds = stackalloc float[Half + 1];

        for (var pass = 0; pass < 2; pass++) {

            var step = pass == 0 ? 1 : Half;
            var next = pass == 0 ? Half : 1;

            for (var n = 0; n < Half; n++) {

                var start = n * next;

                for (var i = 0; i < Half; i++) {

                    line[i] = field[start + i * step];

                }

                var k = 0;

                spots[0] = 0;
                bounds[0] = float.NegativeInfinity;
                bounds[1] = float.PositiveInfinity;

                for (var q = 1; q < Half; q++) {

                    float s;

                    while (true) {

                        var v = spots[k];

                        s = (line[q] + q * q - line[v] - v * v) / (2 * q - 2 * v);

                        if (s > bounds[k]) {

                            break;

                        }

                        k--;

                    }

                    k++;
                    spots[k] = q;
                    bounds[k] = s;
                    bounds[k + 1] = float.PositiveInfinity;

                }

                k = 0;

                for (var q = 0; q < Half; q++) {

                    while (bounds[k + 1] < q) {

                        k++;

                    }

                    field[start + q * step] = Math.Min((q - spots[k]) * (q - spots[k]) + line[spots[k]], 1e9f);

                }

            }

        }

    }

    // Texels to the shore, negative over water.
    private float ShoreAt(int x, int y) {

        var distance = 0f;

        for (var k = 0; k < 4; k++) {

            var h = (y * 2 + (k >> 1)) * Half + x * 2 + (k & 1);

            distance += _water[h] != 0 ? 0.5f - MathF.Sqrt(_dry[h]) : MathF.Sqrt(_wet[h]) - 0.5f;

        }

        // Four half-texel cells summed: an eighth of it is texels.
        return distance / 8;

    }

    // Tells sea from lakes. Under cliffs and in river mouths the heights read too high for the sea, which water that joins it still is.
    private void Flood() {

        Array.Clear(_kinds);

        for (var y = LevelReach; y < Wide - LevelReach; y++) {

            for (var x = LevelReach; x < Wide - LevelReach; x++) {

                if (ShoreAt(x, y) >= 0) {

                    continue;

                }

                var i = y * Wide + x;
                var level = LakeLevel(x, y);

                Place(x + 0.5, y + 0.5, out var latitude, out var longitude);

                var bed = sea.Sample(latitude, longitude);
                var open = float.IsNaN(level) || Math.Abs(level) < (bed < 12 ? NearSea : Sea);

                _levels[i] = open ? Math.Min(bed, -1.5f) : level;
                _kinds[i] = open ? SeaKind : LakeKind;

            }

        }

        for (var pass = 0; pass < Margin - LevelReach; pass++) {

            for (var i = Wide + 1; i < _kinds.Length - Wide - 1; i++) {

                if (_kinds[i] == LakeKind && _levels[i] < Tidal && (_kinds[i - 1] == SeaKind || _kinds[i + 1] == SeaKind || _kinds[i - Wide] == SeaKind || _kinds[i + Wide] == SeaKind)) {

                    _kinds[i] = JoinedKind;

                }

            }

            for (var i = 0; i < _kinds.Length; i++) {

                if (_kinds[i] == JoinedKind) {

                    _kinds[i] = SeaKind;
                    _levels[i] = -1.5f;

                }

            }

        }

    }

    private void Fill() {

        HasLand = false;
        HasWater = false;
        Flood();

        for (var y = 0; y < ReliefTile.Side; y++) {

            for (var x = 0; x < ReliefTile.Side; x++) {

                var target = y * ReliefTile.Side + x;
                var wx = x + Margin;
                var wy = y + Margin;
                var i = wy * Wide + wx;
                var distance = ShoreAt(wx, wy);
                var height = _heights[i];

                WaterShare[target] = (byte)Math.Min(_counts[i * 12 + 8] * 16, 255);
                BuiltShare[target] = (byte)Math.Min(_built[i] * 16, 255);

                Tile.Shores[target] = (sbyte)Math.Clamp(Math.Round(distance * ReliefTile.ShoreSteps), -127, 127);

                if (distance < 0) {

                    HasWater = true;
                    Tile.Heights[target] = _levels[i];
                    Tile.Covers[target] = (byte)(_kinds[i] == SeaKind ? TerrainCover.Ocean : TerrainCover.Water);

                    continue;

                }

                HasLand = true;

                if (float.IsNaN(height)) {

                    Place(wx + 0.5, wy + 0.5, out var latitude, out var longitude);
                    height = Math.Max(sea.Sample(latitude, longitude), 0.5f);

                }

                Tile.Heights[target] = Sharpen(i, height);
                Tile.Covers[target] = (byte)Cover(_classes[i]);

            }

        }

    }

    // Water lies as low as the lowest of it round here: near a shore the radar mixed its bank in.
    private float LakeLevel(int x, int y) {

        var lowest = float.NaN;

        for (var oy = -LevelReach; oy <= LevelReach; oy++) {

            for (var ox = -LevelReach; ox <= LevelReach; ox++) {

                var i = (y + oy) * Wide + x + ox;

                if (_counts[i * 12 + 8] < 12 || float.IsNaN(_heights[i])) {

                    continue;

                }

                lowest = float.IsNaN(lowest) ? _heights[i] : Math.Min(lowest, _heights[i]);

            }

        }

        return float.IsNaN(lowest) ? _heights[y * Wide + x] : lowest;

    }

    // The cubic spline the game reads heights with rounds them off by a sixth of their curvature, which is put back here.
    private float Sharpen(int i, float height) {

        var sum = 0f;

        foreach (var step in (ReadOnlySpan<int>)[1, Wide]) {

            if (_counts[(i - step) * 12 + 8] > 4 || _counts[(i + step) * 12 + 8] > 4) {

                continue;

            }

            var bend = _heights[i - step] + _heights[i + step] - 2 * _heights[i];

            sum += float.IsNaN(bend) ? 0 : bend;

        }

        return height - sum / 6;

    }

    private static TerrainCover Cover(int kind) => kind switch {

        1 => TerrainCover.MixedForest,
        2 => TerrainCover.Shrub,
        3 => TerrainCover.Grass,
        4 => TerrainCover.Crop,
        6 => TerrainCover.Bare,
        7 => TerrainCover.Snow,
        9 => TerrainCover.Wetland,
        10 => TerrainCover.Tundra,
        11 => TerrainCover.Mangrove,
        _ => TerrainCover.Grass,

    };

}
