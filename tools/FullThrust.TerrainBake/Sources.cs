using Brutal.StbApi;
using FullThrust.Core.Terrain;

namespace FullThrust.TerrainBake;

// A circle baked deeper than the global level from higher-resolution regional data. Angles in degrees, radius in metres.
public sealed record Region(string Name, double Latitude, double Longitude, double Radius, int MaxLevel);

// What a body's baked tiles are made of: heights, sRGB albedo and land cover at a point, read at a footprint in degrees.
public interface IBodySource {

    string Name { get; }

    double Radius { get; }

    // Deepest level baked everywhere.
    int GlobalLevel { get; }

    IReadOnlyList<Region> Regions { get; }

    void Sample(double latitude, double longitude, double footprint, out float height, Span<float> rgb, out TerrainCover cover);

}

public static class SourceFiles {

    public const string EtopoUrl = "https://www.ngdc.noaa.gov/mgg/global/relief/ETOPO2022/data/15s/15s_surface_elev_gtif/";
    public const string BlueMarbleUrl = "https://assets.science.nasa.gov/content/dam/science/esd/eo/images/bmng/bmng-base/june/";
    public const string LandCoverUrl = "https://zenodo.org/records/3939050/files/PROBAV_LC100_global_v3.0.1_2019-nrt_Discrete-Classification-map_EPSG-4326.tif?download=1";
    public const string ElevationUrl = "https://prd-tnm.s3.amazonaws.com/StagedProducts/Elevation/13/TIFF/current/n29w081/USGS_13_n29w081.tif";
    public const string WorldCoverUrl = "https://esa-worldcover.s3.eu-central-1.amazonaws.com/v200/2021/map/ESA_WorldCover_10m_2021_v200_N27W081_Map.tif";
    public const string LolaUrl = "https://imbrium.mit.edu/DATA/LOLA_GDR/CYLINDRICAL/IMG/LDEM_128.IMG";
    public const string ClementineUrl = "https://planetarymaps.usgs.gov/mosaic/Lunar_Clementine_UVVIS_750nm_Global_Mosaic_118m_v2.tif";

    public static readonly string[] BlueMarbleTiles = ["A1", "A2", "B1", "B2", "C1", "C2", "D1", "D2"];

    public static string BlueMarble(string tile) => $"world.200406.3x21600x21600.{tile}.jpg";

    public static string Etopo(int north, int west) => $"ETOPO_2022_v1_15s_{(north >= 0 ? 'N' : 'S')}{Math.Abs(north):00}{(west >= 0 ? 'E' : 'W')}{Math.Abs(west):000}_surface.tif";

    // Every 15 degree ETOPO tile: north edges 90 down to -75, west edges -180 up to 165.
    public static IEnumerable<(int North, int West)> EtopoTiles() {

        for (var north = 90; north > -90; north -= 15) {

            for (var west = -180; west < 180; west += 15) {

                yield return (north, west);

            }

        }

    }

}

// ETOPO 2022 heights, Blue Marble Next Generation imagery and Copernicus land cover, with USGS 3DEP and ESA WorldCover around the launch site.
public sealed class EarthSource : IBodySource, IDisposable {

    public const int Width = 86400;
    public const int Height = 43200;

    private readonly MappedGrid _height;
    private readonly MappedGrid _albedo;
    private readonly GridPyramid _heights;
    private readonly GridPyramid _albedos;
    private readonly TiffGrid _cover;
    private readonly TiffGrid _regionalHeight;
    private readonly TiffGrid _regionalCover;
    private readonly Region _region;
    private readonly Brutal.Numerics.double3 _regionDirection;
    private readonly ArrayGrid? _coarseCover;

    // fineOnly skips the reduced copies that only footprints wider than the global level read, which take minutes and gigabytes to build.
    public EarthSource(string sources, Region region, bool fineOnly = false) {

        var prepared = Path.Combine(sources, "prepared");

        _region = region;
        _regionDirection = TerrainSites.Direction(region.Latitude * Math.PI / 180, region.Longitude * Math.PI / 180);
        _height = new MappedGrid(Path.Combine(prepared, "earth-height.raw"), MappedGrid.Kind.Int16, Width, Height, -180, 90, 1.0 / 240, true);
        _albedo = new MappedGrid(Path.Combine(prepared, "earth-albedo.raw"), MappedGrid.Kind.Rgb8, Width, Height, -180, 90, 1.0 / 240, true);

        Console.WriteLine("Building Earth height and imagery pyramids");

        _heights = new GridPyramid(_height, fineOnly ? 1 : 7, false, 4);
        _albedos = new GridPyramid(_albedo, fineOnly ? 1 : 7, false, 4, true);
        _cover = new TiffGrid(Path.Combine(sources, "lc100", "PROBAV_LC100_2019_Discrete-Classification-map.tif"));
        _regionalHeight = new TiffGrid(Path.Combine(sources, "regional", "USGS_13_n29w081.tif"));
        _regionalCover = new TiffGrid(Path.Combine(sources, "regional", "ESA_WorldCover_10m_2021_v200_N27W081_Map.tif"));

        Console.WriteLine("Reducing land cover for coarse levels");

        _coarseCover = fineOnly ? null : ReduceCover(_cover, 16, 4);

    }

    public string Name => "Earth";

    public double Radius => 6371000;

    public int GlobalLevel => 7;

    public IReadOnlyList<Region> Regions => [_region];

    public void Sample(double latitude, double longitude, double footprint, out float height, Span<float> rgb, out TerrainCover cover) {

        var heights = _heights.For(footprint);
        var albedos = _albedos.For(footprint);

        // Heights magnified past their grid take the smooth spline, or every grid cell lights as its own facet.
        height = footprint < heights.Pixel / 2 ? GridSampling.Cubic(heights, latitude, longitude) : GridSampling.Bilinear(heights, latitude, longitude);

        for (var c = 0; c < 3; c++) {

            rgb[c] = GridSampling.Bilinear(albedos, latitude, longitude, c);

        }

        cover = Global(latitude, longitude, height, footprint);

        var weight = RegionWeight(latitude, longitude);

        if (weight <= 0) {

            return;

        }

        // Regional heights are bare-earth 10 m data; the sea reads as zero there, so open water keeps ETOPO's bathymetry.
        var fine = GridSampling.Locate(_regionalHeight, latitude, longitude, out _, out _) ? GridSampling.Bilinear(_regionalHeight, latitude, longitude) : float.NaN;
        var fineCover = GridSampling.Locate(_regionalCover, latitude, longitude, out _, out _) ? WorldCover((int)GridSampling.Nearest(_regionalCover, latitude, longitude)) : TerrainCover.None;

        if (fineCover == TerrainCover.Water && (float.IsNaN(fine) || fine < 1.0f)) {

            // Lagoons and the sea alike sit at sea level here.
            fineCover = TerrainCover.Ocean;

        }

        if (!float.IsNaN(fine) && fineCover != TerrainCover.Ocean) {

            height += (fine - height) * (float)weight;

        } else if (fineCover == TerrainCover.Ocean) {

            height = Math.Min(height, -0.5f - 2 * (float)weight);

        }

        if (fineCover != TerrainCover.None && weight > 0.5) {

            cover = fineCover;

        }

    }

    // 1 well inside the region, easing to 0 at its edge so regional and global data meet without a step.
    public double RegionWeight(double latitude, double longitude) {

        // Cheap rejection first: a degree of latitude is 111 km, and every sample passes through here.
        if (Math.Abs(latitude - _region.Latitude) * 111000 > _region.Radius) {

            return 0;

        }

        var a = TerrainSites.Direction(latitude * Math.PI / 180, longitude * Math.PI / 180);
        var distance = (a - _regionDirection).Length() * Radius;
        var t = Math.Clamp((distance - 0.6 * _region.Radius) / (0.35 * _region.Radius), 0, 1);

        return 1 - t * t * (3 - 2 * t);

    }

    private TerrainCover Global(double latitude, double longitude, float height, double footprint) {

        var cover = TerrainCover.None;
        // Wide footprints read the reduced map: scattered reads of the full one would decode a block per sample.
        IGrid grid = _coarseCover is { } coarse && footprint > coarse.Pixel * 0.5 ? coarse : _cover;

        if (GridSampling.Locate(grid, latitude, longitude, out _, out _)) {

            var value = GridSampling.Nearest(grid, latitude, longitude);

            cover = float.IsNaN(value) ? TerrainCover.None : LandCover100((int)value);

        }

        if (cover == TerrainCover.None) {

            // Outside the land cover map: the polar ice sheets, Arctic islands and open sea.
            cover = height < 0 ? TerrainCover.Ocean : Math.Abs(latitude) > 58 ? TerrainCover.Snow : TerrainCover.Bare;

        }

        return cover;

    }

    // Most common class of each factor x factor block, voting on every stride-th pixel; no-data votes as 255.
    private static ArrayGrid ReduceCover(IGrid source, int factor, int stride) {

        var width = source.Width / factor;
        var height = source.Height / factor;
        var grid = new ArrayGrid(width, height, 1, source.West, source.North, source.Pixel * factor, source.Global, true);

        // Bands of 16 output rows, walked column by column, so each source block is decoded once.
        Parallel.For(0, (height + 15) / 16, new ParallelOptions { MaxDegreeOfParallelism = Baker.Threads }, band => {

            Span<int> counts = stackalloc int[256];

            for (var x = 0; x < width; x++) {

                for (var y = band * 16; y < Math.Min(height, band * 16 + 16); y++) {

                    counts.Clear();

                    var best = 255;

                    for (var j = stride / 2; j < factor; j += stride) {

                        for (var i = stride / 2; i < factor; i += stride) {

                            var v = source.Value(x * factor + i, y * factor + j, 0);
                            var c = float.IsNaN(v) ? 255 : (int)v & 255;

                            if (++counts[c] > counts[best]) {

                                best = c;

                            }

                        }

                    }

                    grid.Set(x, y, 0, best == 255 ? float.NaN : best);

                }

            }

        });

        return grid;

    }

    // Copernicus Global Land Service LC100 discrete classes.
    private static TerrainCover LandCover100(int value) => value switch {

        111 or 113 or 121 or 123 => TerrainCover.NeedleForest,
        112 or 114 or 122 or 124 => TerrainCover.BroadleafForest,
        115 or 116 or 125 or 126 => TerrainCover.MixedForest,
        20 => TerrainCover.Shrub,
        30 => TerrainCover.Grass,
        40 => TerrainCover.Crop,
        50 => TerrainCover.Urban,
        60 => TerrainCover.Bare,
        70 => TerrainCover.Snow,
        80 => TerrainCover.Water,
        90 => TerrainCover.Wetland,
        100 => TerrainCover.Tundra,
        200 => TerrainCover.Ocean,
        _ => TerrainCover.None,

    };

    // ESA WorldCover classes.
    private static TerrainCover WorldCover(int value) => value switch {

        10 => TerrainCover.MixedForest,
        20 => TerrainCover.Shrub,
        30 => TerrainCover.Grass,
        40 => TerrainCover.Crop,
        50 => TerrainCover.Urban,
        60 => TerrainCover.Bare,
        70 => TerrainCover.Snow,
        80 => TerrainCover.Water,
        90 => TerrainCover.Wetland,
        95 => TerrainCover.Mangrove,
        100 => TerrainCover.Tundra,
        _ => TerrainCover.None,

    };

    // ETOPO tiles and Blue Marble JPEGs into two mapped rasters on one 15 arc-second grid.
    public static void Prepare(string sources) {

        var prepared = Path.Combine(sources, "prepared");

        Directory.CreateDirectory(prepared);

        var heightPath = Path.Combine(prepared, "earth-height.raw");

        if (!File.Exists(heightPath)) {

            Console.WriteLine("Mosaicking ETOPO 2022 heights");

            var temporary = heightPath + ".partial";

            using (var file = File.OpenHandle(temporary, FileMode.Create, FileAccess.Write, FileShare.None, FileOptions.None, (long)Width * Height * 2)) {

                Parallel.ForEach(SourceFiles.EtopoTiles(), new ParallelOptions { MaxDegreeOfParallelism = Baker.Threads }, tile => {

                    using var tiff = new GeoTiff(Path.Combine(sources, "etopo15s", SourceFiles.Etopo(tile.North, tile.West)));
                    var row = new byte[tiff.Width * 2];
                    var x0 = (tile.West + 180) * 240;
                    var y0 = (90 - tile.North) * 240;

                    for (var y = 0; y < tiff.Height; y++) {

                        for (var x = 0; x < tiff.Width; x++) {

                            var v = tiff.Pixel(x, y);
                            var h = float.IsNaN(v) || v < -20000 ? 0 : Math.Clamp(MathF.Round(v), short.MinValue, short.MaxValue);

                            BitConverter.TryWriteBytes(row.AsSpan(x * 2), (short)h);

                        }

                        RandomAccess.Write(file, row, ((long)(y0 + y) * Width + x0) * 2);

                    }

                });

            }

            File.Move(temporary, heightPath);

        }

        var albedoPath = Path.Combine(prepared, "earth-albedo.raw");

        if (!File.Exists(albedoPath)) {

            Console.WriteLine("Unpacking Blue Marble Next Generation imagery");

            var temporary = albedoPath + ".partial";

            using (var file = File.OpenHandle(temporary, FileMode.Create, FileAccess.Write, FileShare.None, FileOptions.None, (long)Width * Height * 3)) {

                foreach (var tile in SourceFiles.BlueMarbleTiles) {

                    var column = tile[0] - 'A';
                    var southern = tile[1] == '2';
                    using var image = Stb.Load(Path.Combine(sources, "bmng", SourceFiles.BlueMarble(tile)), 3);

                    if (image.Width != 21600 || image.Height != 21600) {

                        throw new InvalidDataException($"Blue Marble tile {tile} is {image.Width}x{image.Height}.");

                    }

                    var pixels = image.AsSpan();
                    var x0 = column * 21600;
                    var y0 = southern ? 21600 : 0;

                    for (var y = 0; y < 21600; y++) {

                        RandomAccess.Write(file, pixels.Slice(y * 21600 * 3, 21600 * 3), ((long)(y0 + y) * Width + x0) * 3);

                    }

                    Console.WriteLine($"  {tile}");

                }

            }

            File.Move(temporary, albedoPath);

        }

    }

    public void Dispose() {

        _height.Dispose();
        _albedo.Dispose();
        _cover.Dispose();
        _regionalHeight.Dispose();
        _regionalCover.Dispose();

    }

}

// LRO LOLA heights and Clementine 750 nm albedo; maria are the dark plains of the albedo map, split by Otsu's threshold.
public sealed class MoonSource : IBodySource, IDisposable {

    private const double MariaFootprint = 0.1;

    private readonly MappedGrid _height;
    private readonly MappedGrid _albedo;
    private readonly GridPyramid _heights;
    private readonly GridPyramid _albedos;
    private readonly float _threshold;

    public MoonSource(string sources) {

        _height = new MappedGrid(Path.Combine(sources, "lola", "LDEM_128.IMG"), MappedGrid.Kind.Int16, 46080, 23040, 0, 90, 1.0 / 128, true, 0, 0.5);

        var clementine = Path.Combine(sources, "clementine", "Lunar_Clementine_UVVIS_750nm_Global_Mosaic_118m_v2.tif");
        long offset;

        using (var tiff = new GeoTiff(clementine)) {

            offset = tiff.ContiguousOffset();

            if (offset < 0 || tiff.Width != 92160 || tiff.Height != 46080) {

                throw new InvalidDataException("Expected the uncompressed 92160 x 46080 Clementine mosaic.");

            }

        }

        _albedo = new MappedGrid(clementine, MappedGrid.Kind.UInt8, 92160, 46080, -180, 90, 360.0 / 92160, true, offset, 1, true);

        Console.WriteLine("Building Moon height and albedo pyramids");

        _heights = new GridPyramid(_height, 6, false, 4);
        _albedos = new GridPyramid(_albedo, 10, false, 4);
        _threshold = Otsu(_albedos.For(MariaFootprint));

        Console.WriteLine($"  maria below albedo {_threshold:F1}");

    }

    public string Name => "Moon";

    public double Radius => 1737400;

    public int GlobalLevel => 6;

    public IReadOnlyList<Region> Regions => [];

    public void Sample(double latitude, double longitude, double footprint, out float height, Span<float> rgb, out TerrainCover cover) {

        height = GridSampling.Bilinear(_heights.For(footprint), latitude, longitude);

        var albedo = _albedos.Filled(latitude, longitude, footprint);
        var smooth = _albedos.Filled(latitude, longitude, MariaFootprint);
        // Clementine streaks badly near the poles, where its low sun angles left seams; the smoothed map hides them.
        var polar = (float)Math.Clamp((Math.Abs(latitude) - 70) / 12, 0, 1);

        albedo += (smooth - albedo) * polar;

        rgb[0] = albedo;
        rgb[1] = albedo;
        rgb[2] = albedo;

        cover = smooth < _threshold ? TerrainCover.Mare : TerrainCover.Highland;

    }

    private static float Otsu(IGrid grid) {

        var histogram = new double[256];
        var total = 0.0;

        for (var y = 0; y < grid.Height; y++) {

            // Equal-area weighting, or the poles would count as much as the equator.
            var weight = Math.Cos((grid.North - (y + 0.5) * grid.Pixel) * Math.PI / 180);

            for (var x = 0; x < grid.Width; x++) {

                var v = grid.Value(x, y, 0);

                if (v >= 1) {

                    histogram[Math.Clamp((int)v, 0, 255)] += weight;
                    total += weight;

                }

            }

        }

        var sum = 0.0;

        for (var i = 0; i < 256; i++) {

            sum += i * histogram[i];

        }

        var best = 0.0;
        var threshold = 0;
        var weightBelow = 0.0;
        var sumBelow = 0.0;

        for (var i = 0; i < 256; i++) {

            weightBelow += histogram[i];
            sumBelow += i * histogram[i];

            var weightAbove = total - weightBelow;

            if (weightBelow <= 0 || weightAbove <= 0) {

                continue;

            }

            var meanBelow = sumBelow / weightBelow;
            var meanAbove = (sum - sumBelow) / weightAbove;
            var between = weightBelow * weightAbove * (meanBelow - meanAbove) * (meanBelow - meanAbove);

            if (between > best) {

                best = between;
                threshold = i;

            }

        }

        return threshold + 0.5f;

    }

    public void Dispose() {

        _height.Dispose();
        _albedo.Dispose();

    }

}
