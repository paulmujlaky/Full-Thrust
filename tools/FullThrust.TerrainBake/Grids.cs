using System.IO.MemoryMappedFiles;

namespace FullThrust.TerrainBake;

// A geographic raster in plate carrée: pixel (0, 0) has its north-west corner at (North, West), pixels are square in degrees.
public interface IGrid {

    int Width { get; }

    int Height { get; }

    int Channels { get; }

    double West { get; }

    double North { get; }

    double Pixel { get; }

    // Whether the grid spans all longitudes, so x wraps.
    bool Global { get; }

    float Value(int x, int y, int channel);

}

public static class GridSampling {

    // Fractional pixel coordinates of a point, centres at integers.
    public static bool Locate(IGrid grid, double latitude, double longitude, out double x, out double y) {

        x = (longitude - grid.West) / grid.Pixel - 0.5;
        y = (grid.North - latitude) / grid.Pixel - 0.5;

        if (grid.Global) {

            x -= grid.Width * Math.Floor(x / grid.Width);

        }

        return grid.Global ? y > -1 && y < grid.Height : x > -1 && x < grid.Width && y > -1 && y < grid.Height;

    }

    public static float Bilinear(IGrid grid, double latitude, double longitude, int channel = 0) {

        Locate(grid, latitude, longitude, out var x, out var y);

        var x0 = (int)Math.Floor(x);
        var y0 = (int)Math.Floor(y);
        var fx = (float)(x - x0);
        var fy = (float)(y - y0);

        // No-data (NaN) pixels drop out and the rest are renormalised; NaN only where all four are missing.
        var sum = 0f;
        var total = 0f;

        for (var k = 0; k < 4; k++) {

            var value = At(grid, x0 + (k & 1), y0 + (k >> 1), channel);
            var w = ((k & 1) == 0 ? 1 - fx : fx) * ((k >> 1) == 0 ? 1 - fy : fy);

            if (!float.IsNaN(value)) {

                sum += value * w;
                total += w;

            }

        }

        return total > 1e-6f ? sum / total : float.NaN;

    }

    // Cubic B-spline over 4x4 pixels: C2, so a grid magnified many times shows no creases along its pixel edges. No-data drops out as in Bilinear.
    public static float Cubic(IGrid grid, double latitude, double longitude, int channel = 0) {

        Locate(grid, latitude, longitude, out var x, out var y);

        var x0 = (int)Math.Floor(x);
        var y0 = (int)Math.Floor(y);

        Span<float> wx = stackalloc float[4];
        Span<float> wy = stackalloc float[4];

        Spline((float)(x - x0), wx);
        Spline((float)(y - y0), wy);

        var sum = 0f;
        var total = 0f;

        for (var k = 0; k < 16; k++) {

            var value = At(grid, x0 - 1 + (k & 3), y0 - 1 + (k >> 2), channel);
            var w = wx[k & 3] * wy[k >> 2];

            if (!float.IsNaN(value)) {

                sum += value * w;
                total += w;

            }

        }

        return total > 1e-6f ? sum / total : float.NaN;

    }

    private static void Spline(float t, Span<float> w) {

        var s = 1 - t;

        w[0] = s * s * s / 6;
        w[1] = (3 * t * t * t - 6 * t * t + 4) / 6;
        w[2] = (3 * s * s * s - 6 * s * s + 4) / 6;
        w[3] = t * t * t / 6;

    }

    public static float Nearest(IGrid grid, double latitude, double longitude, int channel = 0) {

        Locate(grid, latitude, longitude, out var x, out var y);

        return At(grid, (int)Math.Round(x), (int)Math.Round(y), channel);

    }

    public static float At(IGrid grid, int x, int y, int channel) {

        if (grid.Global) {

            x %= grid.Width;

            if (x < 0) {

                x += grid.Width;

            }

        } else {

            x = Math.Clamp(x, 0, grid.Width - 1);

        }

        return grid.Value(x, Math.Clamp(y, 0, grid.Height - 1), channel);

    }

}

// Raw samples in a file, mapped into memory and shared by every thread.
public sealed unsafe class MappedGrid : IGrid, IDisposable {

    public enum Kind {

        Int16,
        UInt8,
        Rgb8,

    }

    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;
    private readonly byte* _base;
    private readonly Kind _kind;
    private readonly long _offset;
    private readonly bool _zeroIsNoData;

    // zeroIsNoData marks gaps in 8-bit mosaics.
    public MappedGrid(string path, Kind kind, int width, int height, double west, double north, double pixel, bool global, long offset = 0, double scale = 1, bool zeroIsNoData = false) {

        _zeroIsNoData = zeroIsNoData;

        _kind = kind;
        _offset = offset;
        _file = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        _view = _file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

        byte* pointer = null;

        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        _base = pointer + _view.PointerOffset;

        Width = width;
        Height = height;
        West = west;
        North = north;
        Pixel = pixel;
        Global = global;
        Scale = scale;

    }

    public int Width { get; }

    public int Height { get; }

    public int Channels => _kind == Kind.Rgb8 ? 3 : 1;

    public double West { get; }

    public double North { get; }

    public double Pixel { get; }

    public bool Global { get; }

    public double Scale { get; }

    public float Value(int x, int y, int channel) {

        var i = (long)y * Width + x;

        return _kind switch {

            Kind.Int16 => (float)(((short*)(_base + _offset))[i] * Scale),
            Kind.UInt8 => _base[_offset + i] is var b && b == 0 && _zeroIsNoData ? float.NaN : b,
            _ => _base[_offset + i * 3 + channel],

        };

    }

    public void Dispose() {

        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _file.Dispose();

    }

}

// In-memory raster, used for downsampled pyramid levels. As bytes it holds whole values from 0 to 254 in a quarter of the memory, and no-data reads back as 255.
public sealed class ArrayGrid : IGrid {

    private readonly float[]? _data;
    private readonly byte[]? _bytes;

    public ArrayGrid(int width, int height, int channels, double west, double north, double pixel, bool global, bool bytes = false) {

        Width = width;
        Height = height;
        Channels = channels;
        West = west;
        North = north;
        Pixel = pixel;
        Global = global;

        _data = bytes ? null : new float[(long)width * height * channels];
        _bytes = bytes ? new byte[(long)width * height * channels] : null;

    }

    public int Width { get; }

    public int Height { get; }

    public int Channels { get; }

    public double West { get; }

    public double North { get; }

    public double Pixel { get; }

    public bool Global { get; }

    public float Value(int x, int y, int channel) => _bytes is null ? _data![((long)y * Width + x) * Channels + channel] : _bytes[((long)y * Width + x) * Channels + channel];

    public void Set(int x, int y, int channel, float value) {

        var i = ((long)y * Width + x) * Channels + channel;

        if (_bytes is null) {

            _data![i] = value;

        } else {

            _bytes[i] = float.IsNaN(value) ? byte.MaxValue : (byte)Math.Clamp(MathF.Round(value), 0, 255);

        }

    }

    // Each output pixel averages a factor x factor block, ignoring NaN (no data); classes take the most common value instead.
    public static ArrayGrid Reduce(IGrid source, int factor, bool mode, bool bytes = false) {

        var width = source.Width / factor;
        var height = source.Height / factor;
        var grid = new ArrayGrid(width, height, source.Channels, source.West, source.North, source.Pixel * factor, source.Global, bytes);

        Parallel.For(0, height, new ParallelOptions { MaxDegreeOfParallelism = Baker.Threads }, y => {

            Span<int> counts = stackalloc int[256];

            for (var x = 0; x < width; x++) {

                for (var c = 0; c < source.Channels; c++) {

                    if (mode) {

                        counts.Clear();

                        var best = 0;

                        for (var j = 0; j < factor; j++) {

                            for (var i = 0; i < factor; i++) {

                                var v = (int)source.Value(x * factor + i, y * factor + j, c) & 255;

                                if (++counts[v] > counts[best]) {

                                    best = v;

                                }

                            }

                        }

                        grid.Set(x, y, c, best);

                        continue;

                    }

                    var sum = 0.0;
                    var n = 0;

                    for (var j = 0; j < factor; j++) {

                        for (var i = 0; i < factor; i++) {

                            var v = source.Value(x * factor + i, y * factor + j, c);

                            if (!float.IsNaN(v)) {

                                sum += v;
                                n++;

                            }

                        }

                    }

                    grid.Set(x, y, c, n > 0 ? (float)(sum / n) : float.NaN);

                }

            }

        });

        return grid;

    }

}

// A GeoTIFF read through per-thread block caches; geometry may be overridden for rasters stored in projected metres.
public sealed class TiffGrid : IGrid, IDisposable {

    private readonly string _path;
    private readonly ThreadLocal<GeoTiff> _tiffs;
    private readonly double _noData;

    public TiffGrid(string path, bool global = false, double? west = null, double? north = null, double? pixel = null) {

        _path = path;
        _tiffs = new ThreadLocal<GeoTiff>(() => new GeoTiff(_path, 96), true);

        var tiff = _tiffs.Value!;

        Width = tiff.Width;
        Height = tiff.Height;
        West = west ?? tiff.West;
        North = north ?? tiff.North;
        Pixel = pixel ?? tiff.PixelWidth;
        Global = global;
        _noData = tiff.NoData;

    }

    public int Width { get; }

    public int Height { get; }

    public int Channels => 1;

    public double West { get; }

    public double North { get; }

    public double Pixel { get; }

    public bool Global { get; }

    // No-data pixels read as NaN.
    public float Value(int x, int y, int channel) {

        var v = _tiffs.Value!.Pixel(x, y);

        return v == _noData ? float.NaN : v;

    }

    public void Dispose() {

        foreach (var tiff in _tiffs.Values) {

            tiff.Dispose();

        }

        _tiffs.Dispose();

    }

}

// Progressively halved copies of a grid, so wide footprints read few pixels.
public sealed class GridPyramid {

    private readonly List<IGrid> _levels = [];

    public GridPyramid(IGrid source, int levels, bool mode, int firstFactor = 2, bool bytes = false) {

        _levels.Add(source);

        IGrid previous = source;

        for (var i = 1; i < levels; i++) {

            var factor = i == 1 ? firstFactor : 2;

            previous = ArrayGrid.Reduce(previous, factor, mode, bytes);
            _levels.Add(previous);

        }

    }

    public IGrid Base => _levels[0];

    public IGrid For(double footprint) => _levels[Index(footprint)];

    // Coarser levels fill no-data holes wider than the requested level can bridge.
    public float Filled(double latitude, double longitude, double footprint) {

        for (var i = Index(footprint); i < _levels.Count; i++) {

            var value = GridSampling.Bilinear(_levels[i], latitude, longitude);

            if (!float.IsNaN(value)) {

                return value;

            }

        }

        return float.NaN;

    }

    // The coarsest level whose pixels are no wider than the given footprint in degrees.
    private int Index(double footprint) {

        for (var i = _levels.Count - 1; i > 0; i--) {

            if (_levels[i].Pixel <= footprint) {

                return i;

            }

        }

        return 0;

    }

}
