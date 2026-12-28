using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace FullThrust.TerrainBake;

// Which tiles the servers have, asked for once and kept.
public static class Catalogue {

    public const string Heights30 = "https://copernicus-dem-30m.s3.amazonaws.com/";
    public const string Heights90 = "https://copernicus-dem-90m.s3.amazonaws.com/";
    public const string Covers = "https://esa-worldcover.s3.eu-central-1.amazonaws.com/";
    public const string Etopo = "https://www.ngdc.noaa.gov/mgg/global/relief/ETOPO2022/data/60s/60s_surface_elev_gtif/ETOPO_2022_v1_60s_N90W180_surface.tif";

    public static string Corner(int latitude, int longitude, bool degrees) => degrees
        ? $"{(latitude >= 0 ? 'N' : 'S')}{Math.Abs(latitude):00}_00_{(longitude >= 0 ? 'E' : 'W')}{Math.Abs(longitude):000}_00"
        : $"{(latitude >= 0 ? 'N' : 'S')}{Math.Abs(latitude):00}{(longitude >= 0 ? 'E' : 'W')}{Math.Abs(longitude):000}";

    public static string Heights(int latitude, int longitude, bool fine) {

        var name = $"Copernicus_DSM_COG_{(fine ? 10 : 30)}_{Corner(latitude, longitude, true)}_DEM";

        return $"{(fine ? Heights30 : Heights90)}{name}/{name}.tif";

    }

    public static string Cover(int latitude, int longitude) => $"{Covers}v200/2021/map/ESA_WorldCover_10m_2021_v200_{Corner(latitude, longitude, false)}_Map.tif";

    // Lower left corners of the one-degree height tiles, sea left out.
    public static List<(int Latitude, int Longitude)> HeightTiles(string folder) => Parse(Keep(folder, "heights.txt", () => System.Text.Encoding.ASCII.GetString(Web.Get(Heights90 + "tileList.txt")!)), @"_([NS])(\d\d)_00_([EW])(\d\d\d)_00_DEM");

    // And of the three-degree land cover tiles.
    public static List<(int Latitude, int Longitude)> CoverTiles(string folder) => Parse(Keep(folder, "covers.txt", () => {

        var names = "";
        var after = "";

        while (true) {

            var page = System.Text.Encoding.UTF8.GetString(Web.Get($"{Covers}?list-type=2&prefix=v200/2021/map/&start-after={after}")!);
            var keys = Regex.Matches(page, "<Key>(.*?)</Key>").Select(m => m.Groups[1].Value).ToArray();

            if (keys.Length == 0) {

                return names;

            }

            names += string.Join('\n', keys) + "\n";
            after = keys[^1];

        }

    }), @"v200_([NS])(\d\d)([EW])(\d\d\d)_Map");

    private static string Keep(string folder, string name, Func<string> fetch) {

        var path = Path.Combine(folder, name);

        if (!File.Exists(path)) {

            File.WriteAllText(path, fetch());

        }

        return File.ReadAllText(path);

    }

    private static List<(int, int)> Parse(string text, string pattern) => Regex.Matches(text, pattern).Select(m => (int.Parse(m.Groups[2].Value) * (m.Groups[1].Value == "N" ? 1 : -1), int.Parse(m.Groups[4].Value) * (m.Groups[3].Value == "E" ? 1 : -1))).Distinct().ToList();

}

public interface IHeights {

    // Metres above sea level, or NaN where nothing was measured, which is open sea.
    float Sample(double latitude, double longitude);

}

// One-degree tiles of heights whose columns thin out towards the poles.
public sealed class DegreeHeights : IHeights {

    private readonly HashSet<(int, int)> _known;
    private readonly Cache<(int Latitude, int Longitude), Tile> _tiles;

    public sealed record Tile(int Width, int Height, float[] Values, double PixelOffset);

    public DegreeHeights(IEnumerable<(int, int)> known, int capacity, Func<(int Latitude, int Longitude), Tile> load) {

        _known = [.. known];
        _tiles = new(capacity, load);

    }

    public float Sample(double latitude, double longitude) {

        var row = (int)Math.Floor(latitude);
        var column = (int)Math.Floor(longitude);
        var tile = Find(row, column);

        if (tile is null) {

            return float.NaN;

        }

        // Pixel centres; a tile's first lies on its north west corner at full size, and half a finer pixel further in for each halving.
        var y = (row + 1 - latitude) * tile.Height - tile.PixelOffset;
        var top = Math.Floor(y);
        var t = (float)(y - top);
        var above = Row(row, column, (int)top, longitude);
        var below = Row(row, column, (int)top + 1, longitude);

        return float.IsNaN(above) ? below : float.IsNaN(below) ? above : above + (below - above) * t;

    }

    private Tile? Find(int row, int column) {

        column = (column + 540) % 360 - 180;

        return _known.Contains((row, column)) ? _tiles.Get((row, column)) : null;

    }

    private float Row(int row, int column, int y, double longitude) {

        var tile = Find(row, column);

        if (tile is not null && y < 0) {

            row++;
            tile = Find(row, column);
            y += tile?.Height ?? 0;

        } else if (tile is not null && y >= tile.Height) {

            y -= tile.Height;
            row--;
            tile = Find(row, column);

        }

        if (tile is null) {

            return float.NaN;

        }

        var x = (longitude - column) * tile.Width - tile.PixelOffset;
        var left = (int)Math.Floor(x);
        var t = (float)(x - left);
        var a = Pixel(tile, row, column, left, y);
        var b = Pixel(tile, row, column, left + 1, y);

        return float.IsNaN(a) ? b : float.IsNaN(b) ? a : a + (b - a) * t;

    }

    private float Pixel(Tile tile, int row, int column, int x, int y) {

        if (x >= 0 && x < tile.Width) {

            return tile.Values[y * tile.Width + x];

        }

        var beside = Find(row, column + (x < 0 ? -1 : 1));

        if (beside is null || beside.Height != tile.Height) {

            return float.NaN;

        }

        x += x < 0 ? beside.Width : -tile.Width;

        return x >= 0 && x < beside.Width ? beside.Values[y * beside.Width + x] : float.NaN;

    }

}

// ESA WorldCover's classes, from the overview whose pixels are near the width asked for.
public sealed class Covers : IDisposable {

    public const byte Unknown = 0;
    public const byte Tree = 10;
    public const byte Shrub = 20;
    public const byte Grass = 30;
    public const byte Crop = 40;
    public const byte Built = 50;
    public const byte Bare = 60;
    public const byte Snow = 70;
    public const byte Water = 80;
    public const byte Wetland = 90;
    public const byte Mangrove = 95;
    public const byte Moss = 100;

    private readonly HashSet<(int, int)> _known;
    private readonly Cache<(int, int), (Cog Cog, Cog.Image Image)> _files;
    private readonly Cache<(int, int, int), byte[]> _blocks;
    private readonly ConcurrentBag<Cog> _open = [];

    public Covers(IEnumerable<(int, int)> known, int height, int blocks, Func<(int, int), Cog> open) {

        _known = [.. known];
        _files = new(100_000, key => {

            var cog = open(key);

            _open.Add(cog);

            return (cog, Web.Pick(cog, height));

        });

        _blocks = new(blocks, key => {

            var (cog, image) = _files.Get((key.Item1, key.Item2));

            return cog.Block(image, key.Item3);

        });

    }

    public void Dispose() {

        foreach (var cog in _open) {

            cog.Dispose();

        }

    }

    // A tile whose class is asked for over and over, which spares looking it up each time.
    public struct Cursor {

        public (int, int, int) Key;
        public byte[]? Block;

    }

    public byte Sample(double latitude, double longitude, ref Cursor cursor) {

        var row = (int)Math.Floor(latitude / 3) * 3;
        var column = (int)Math.Floor(longitude / 3) * 3;

        if (column >= 180) {

            column -= 360;
            longitude -= 360;

        } else if (column < -180) {

            column += 360;
            longitude += 360;

        }

        if (!_known.Contains((row, column))) {

            return Unknown;

        }

        var image = _files.Get((row, column)).Image;
        var x = Math.Clamp((int)((longitude - column) / 3 * image.Width), 0, image.Width - 1);
        var y = Math.Clamp((int)((row + 3 - latitude) / 3 * image.Height), 0, image.Height - 1);
        var key = (row, column, y / image.BlockHeight * image.Across + x / image.BlockWidth);

        if (cursor.Block is null || cursor.Key != key) {

            cursor.Key = key;
            cursor.Block = _blocks.Get(key);

        }

        return cursor.Block[y % image.BlockHeight * image.BlockWidth + x % image.BlockWidth];

    }

}

// ETOPO 2022 at one minute, for the sea floor and ground no other source reaches.
public sealed class SeaFloor : IHeights {

    private const int Width = 21600;
    private const int Height = 10800;

    private readonly short[] _values = new short[Width * Height];

    public SeaFloor(string path) {

        using var cog = Cog.Open(path);

        var image = cog.Images[0];

        Parallel.For(0, image.Offsets.Length, index => {

            var block = cog.Block(image, index);
            var bx = index % image.Across * image.BlockWidth;
            var by = index / image.Across * image.BlockHeight;

            for (var y = 0; y < Math.Min(image.BlockHeight, Height - by); y++) {

                for (var x = 0; x < Math.Min(image.BlockWidth, Width - bx); x++) {

                    _values[(by + y) * Width + bx + x] = (short)Math.Round(BitConverter.ToSingle(block, (y * image.BlockWidth + x) * 4));

                }

            }

        });

    }

    public float Sample(double latitude, double longitude) {

        var x = (longitude + 180) * 60 - 0.5;
        var y = Math.Clamp((90 - latitude) * 60 - 0.5, 0, Height - 1.001);
        var ix = (int)Math.Floor(x);
        var iy = (int)y;
        var tx = (float)(x - ix);
        var ty = (float)(y - iy);
        var x0 = (ix + Width) % Width;
        var x1 = (x0 + 1) % Width;
        var a = _values[iy * Width + x0] * (1 - tx) + _values[iy * Width + x1] * tx;
        var b = _values[(iy + 1) * Width + x0] * (1 - tx) + _values[(iy + 1) * Width + x1] * tx;

        return a * (1 - ty) + b * ty;

    }

}
