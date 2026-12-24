using System.Diagnostics;
using Brutal.Numerics;
using FullThrust.Assets;
using FullThrust.Core.Terrain;
using FullThrust.LandmassTool;

var sources = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FullThrust", "terrain-sources");
var output = Path.Combine(FindRoot(), "data", "landmass");
var targets = new List<string>();

for (var i = 0; i < args.Length; i++) {

    switch (args[i]) {

        case "--sources":
            sources = args[++i];
            break;

        case "--output":
            output = args[++i];
            break;

        case "--affinity" when OperatingSystem.IsWindows() || OperatingSystem.IsLinux():
            Process.GetCurrentProcess().ProcessorAffinity = (nint)Convert.ToInt64(args[++i], 16);
            break;

        default:
            targets.Add(args[i]);
            break;

    }

}

if (targets.Count > 0 && targets[0] == "profile") {

    // profile <body> <lat> <lon> <span km> <resolution m>: what each layer costs a sample, on a warm second pass.
    var system = FullThrust.Core.Bodies.CelestialSystemLoader.Parse(File.ReadAllText(Path.Combine(FindRoot(), "data", "celestial", "earth-moon.json")));
    var body = system.Bodies.First(b => string.Equals(b.Name, targets[1], StringComparison.OrdinalIgnoreCase));
    var data = body.Terrain!;
    var land = Landmass.Load(TerrainFactory.FindLandmass(data.Landmass)!);
    var terrain = new PlanetTerrain(data, body.Radius, land);
    var numbers = targets.Skip(2).Select(double.Parse).ToArray();
    var layers = new List<(string Name, ITerrainLayer Layer)>();

    foreach (var layer in data.Layers) {

        var count = layers.Count;
        var built = layers;

        layers.Add((layer.Type, TerrainLayers.Factories[layer.Type](layer, new TerrainLayerContext {

            Radius = body.Radius,
            Seed = (uint)data.Seed * 0x9E3779B9u,
            Landmass = land,
            Climate = terrain.Climate,
            Earlier = (direction, resolution) => terrain.Height(direction, resolution),

        })));

    }

    var random = new Random(5);
    var degrees = numbers[2] / 111.0;
    var directions = Enumerable.Range(0, 20000).Select(_ => Preview.Direction((numbers[0] + (random.NextDouble() - 0.5) * degrees) * Math.PI / 180, (numbers[1] + (random.NextDouble() - 0.5) * degrees) * Math.PI / 180)).ToArray();
    var ticks = new long[layers.Count + 1];

    for (var pass = 0; pass < 2; pass++) {

        Array.Clear(ticks);

        foreach (var d in directions) {

            var point = new TerrainPoint { Direction = d, Position = d * body.Radius, Resolution = numbers[3] };

            for (var i = 0; i < layers.Count; i++) {

                var start = Stopwatch.GetTimestamp();

                layers[i].Layer.Apply(ref point);
                ticks[i] += Stopwatch.GetTimestamp() - start;

            }

        }

        var whole = Stopwatch.GetTimestamp();

        foreach (var d in directions) {

            terrain.Sample(d, numbers[3]);

        }

        ticks[layers.Count] = Stopwatch.GetTimestamp() - whole;

    }

    for (var i = 0; i <= layers.Count; i++) {

        Console.WriteLine($"{(i < layers.Count ? layers[i].Name : "whole sample"),-14} {ticks[i] * 1e6 / Stopwatch.Frequency / directions.Length:F2} us");

    }

    return;

}

if (targets.Count > 0 && targets[0] == "scan") {

    // scan <body> <south> <north> <west> <east> <rows> <columns>: a character map of the ground, for placing views on it.
    var system = FullThrust.Core.Bodies.CelestialSystemLoader.Parse(File.ReadAllText(Path.Combine(FindRoot(), "data", "celestial", "earth-moon.json")));
    var body = system.Bodies.First(b => string.Equals(b.Name, targets[1], StringComparison.OrdinalIgnoreCase));
    var terrain = new PlanetTerrain(body.Terrain!, body.Radius, Landmass.Load(TerrainFactory.FindLandmass(body.Terrain!.Landmass)!));
    var numbers = targets.Skip(2).Select(double.Parse).ToArray();
    var (rows, columns) = ((int)numbers[4], (int)numbers[5]);

    Console.WriteLine("~ sea, o lake, b ground under 3.5 m, F forest, g grass or shrub, . other");

    for (var r = rows - 1; r >= 0; r--) {

        var latitude = numbers[0] + (numbers[1] - numbers[0]) * (r + 0.5) / rows;
        var line = new char[columns];

        for (var c = 0; c < columns; c++) {

            var longitude = numbers[2] + (numbers[3] - numbers[2]) * (c + 0.5) / columns;
            var sample = terrain.Sample(Preview.Direction(latitude * Math.PI / 180, longitude * Math.PI / 180), 20);

            line[c] = sample.Cover switch {

                TerrainCover.Ocean => '~',
                TerrainCover.Water => 'o',
                _ when sample.Height < 3.5 => 'b',
                TerrainCover.NeedleForest or TerrainCover.MixedForest or TerrainCover.BroadleafForest => 'F',
                TerrainCover.Grass or TerrainCover.Shrub => 'g',
                _ => '.',

            };

        }

        Console.WriteLine($"{latitude,8:F3} {new string(line)}");

    }

    Console.WriteLine($"columns from {numbers[2]:F3} to {numbers[3]:F3} east");

    return;

}

if (targets.Count > 0 && targets[0] == "preview") {

    // preview <body> <lat> <lon> <span km> [name]: the generated terrain, as the game would sample it, for checking by eye.
    var system = FullThrust.Core.Bodies.CelestialSystemLoader.Parse(File.ReadAllText(Path.Combine(FindRoot(), "data", "celestial", "earth-moon.json")));
    var body = system.Bodies.First(b => string.Equals(b.Name, targets[1], StringComparison.OrdinalIgnoreCase));
    var data = body.Terrain!;
    var land = Landmass.Load(TerrainFactory.FindLandmass(data.Landmass) ?? Path.Combine(output, data.Landmass));
    var name = targets.Count > 5 ? targets[5] : $"{targets[1]}-{targets[2]}-{targets[3]}-{targets[4]}";
    var watch = Stopwatch.StartNew();
    var terrain = new PlanetTerrain(data, body.Radius, land);

    Console.WriteLine($"Generator ready in {watch.ElapsedMilliseconds} ms, heights {terrain.MinHeight:F0} to {terrain.MaxHeight:F0} m");

    // Points across the previewed area, timed on a second pass so lake basins found on the first are not counted.
    var random = new Random(5);
    var degrees = double.Parse(targets[4]) / 111.0;
    var directions = Enumerable.Range(0, 20000).Select(_ => Preview.Direction((double.Parse(targets[2]) + (random.NextDouble() - 0.5) * degrees) * Math.PI / 180, (double.Parse(targets[3]) + (random.NextDouble() - 0.5) * degrees) * Math.PI / 180)).ToArray();

    foreach (var resolution in new[] { 1.0, 30, 400 }) {

        foreach (var d in directions) {

            terrain.Sample(d, resolution);

        }

        watch.Restart();

        foreach (var d in directions) {

            terrain.Sample(d, resolution);

        }

        Console.WriteLine($"Resolution {resolution} m: {watch.Elapsed.TotalMicroseconds / directions.Length:F2} us a sample on one thread");

    }

    var centre = terrain.Sample(Preview.Direction(double.Parse(targets[2]) * Math.PI / 180, double.Parse(targets[3]) * Math.PI / 180), 30);

    Console.WriteLine($"Centre: height {centre.Height:F0} m, moisture {centre.Moisture:F2}, {centre.Temperature:F1} C, canopy {centre.Canopy:F2}, {centre.Cover}");
    Preview.Terrain(terrain, body.Radius, double.Parse(targets[2]), double.Parse(targets[3]), double.Parse(targets[4]) * 1000, Path.Combine(FindRoot(), "captures", "landmass", $"{name}.png"));

    return;

}

if (targets.Count == 0 || targets.Contains("all")) {

    targets = ["earth", "moon"];

}

Directory.CreateDirectory(output);

foreach (var target in targets) {

    var watch = Stopwatch.StartNew();

    var landmass = target switch {

        "earth" => Builder.Earth(sources),
        "moon" => Builder.Moon(sources),
        _ => throw new ArgumentException($"Unknown target '{target}'. Use earth, moon or all."),

    };

    var path = Path.Combine(output, $"{target}.landmass");

    using (var file = File.Create(path)) {

        landmass.Write(file, [1f, 4f]);

    }

    Preview.Write(landmass, Path.Combine(output, "..", "..", "captures", "landmass", $"{target}.png"));

    Console.WriteLine($"{target}: {path}, {new FileInfo(path).Length / 1024} KiB, heights {landmass.MinHeight:F0} to {landmass.MaxHeight:F0} m, {watch.Elapsed.TotalSeconds:F0} s");

}

static string FindRoot() {

    for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent) {

        if (File.Exists(Path.Combine(directory.FullName, "FullThrust.slnx"))) {

            return directory.FullName;

        }

    }

    return Directory.GetCurrentDirectory();

}

namespace FullThrust.LandmassTool {

    // Cell means on a regular latitude-longitude grid: height, and the first two moments of the surface that counts as relief.
    public sealed class Grid {

        public Grid(int width, int height, double west) {

            Width = width;
            Height = height;
            West = west;
            Cell = 180.0 / height;
            Mean = new float[width * height];
            Relief = new float[width * height];
            ReliefSquared = new float[width * height];
            Land = new float[width * height];

        }

        public int Width { get; }

        public int Height { get; }

        public double West { get; }

        public double Cell { get; }

        public float[] Mean { get; }

        public float[] Relief { get; }

        public float[] ReliefSquared { get; }

        // Share of each cell above sea level.
        public float[] Land { get; }

        public float4 Bilinear(double latitude, double longitude) {

            var x = (longitude - West) / Cell - 0.5;
            var y = (90 - latitude) / Cell - 0.5;
            var ix = (int)Math.Floor(x);
            var iy = (int)Math.Floor(y);
            var fx = (float)(x - ix);
            var fy = (float)(y - iy);

            var a = Fetch(ix, iy);
            var b = Fetch(ix + 1, iy);
            var c = Fetch(ix, iy + 1);
            var d = Fetch(ix + 1, iy + 1);

            return (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy;

        }

        private float4 Fetch(int x, int y) {

            x = ((x % Width) + Width) % Width;
            y = Math.Clamp(y, 0, Height - 1);

            var i = y * Width + x;

            return new float4(Mean[i], Relief[i], ReliefSquared[i], Land[i]);

        }

    }

    public static class Builder {

        // ETOPO 15 arc-second tiles averaged into 2 arc-minute cells (8 x 8 pixels each).
        public static Landmass Earth(string sources) {

            var grid = new Grid(10800, 5400, -180);
            var folder = Path.Combine(sources, "etopo15s");
            var tiles = Directory.GetFiles(folder, "ETOPO_2022_v1_15s_*_surface.tif");

            if (tiles.Length == 0) {

                throw new FileNotFoundException($"No ETOPO 2022 15 arc-second tiles in {folder}. Download them from https://www.ncei.noaa.gov/products/etopo-global-relief-model.");

            }

            Console.WriteLine($"Averaging {tiles.Length} ETOPO tiles");

            Parallel.ForEach(tiles, path => {

                using var tiff = new GeoTiff(path);

                var cellsAcross = (int)Math.Round(tiff.Width * tiff.PixelWidth / grid.Cell);
                var cellsDown = (int)Math.Round(tiff.Height * tiff.PixelHeight / grid.Cell);
                var x0 = (int)Math.Round((tiff.West - grid.West) / grid.Cell);
                var y0 = (int)Math.Round((90 - tiff.North) / grid.Cell);
                var per = tiff.Width / cellsAcross;
                var sums = new double[cellsAcross * 4];

                for (var cy = 0; cy < cellsDown; cy++) {

                    Array.Clear(sums);

                    for (var py = cy * per; py < (cy + 1) * per && py < tiff.Height; py++) {

                        for (var px = 0; px < tiff.Width; px++) {

                            var h = (double)tiff.Pixel(px, py);
                            var land = Math.Max(h, 0);
                            var c = Math.Min(px / per, cellsAcross - 1) * 4;

                            sums[c] += h;
                            sums[c + 1] += land;
                            sums[c + 2] += land * land;
                            sums[c + 3] += h > 0 ? 1 : 0;

                        }

                    }

                    var count = (double)per * per;

                    for (var cx = 0; cx < cellsAcross; cx++) {

                        var i = (y0 + cy) * grid.Width + x0 + cx;

                        grid.Mean[i] = (float)(sums[cx * 4] / count);
                        grid.Relief[i] = (float)(sums[cx * 4 + 1] / count);
                        grid.ReliefSquared[i] = (float)(sums[cx * 4 + 2] / count);
                        grid.Land[i] = (float)(sums[cx * 4 + 3] / count);

                    }

                }

            });

            return Faces(grid, 2048, 6_371_000, 7_000, 14_000);

        }

        // LOLA LDEM_128 (int16 half metres, 0 to 360 east) averaged into 1/16 degree cells.
        public static Landmass Moon(string sources) {

            const int Width = 46080;
            const int Height = 23040;
            const int Per = 8;

            var path = Path.Combine(sources, "lola", "LDEM_128.IMG");

            if (!File.Exists(path)) {

                throw new FileNotFoundException($"{path} is missing. Download it from https://imbrium.mit.edu/DATA/LOLA_GDR/CYLINDRICAL/IMG/LDEM_128.IMG.");

            }

            var grid = new Grid(Width / Per, Height / Per, 0);

            Console.WriteLine("Averaging LOLA LDEM_128");

            Parallel.For(0, grid.Height, cy => {

                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var band = new byte[Width * 2 * Per];

                file.Position = (long)cy * Per * Width * 2;
                file.ReadExactly(band);

                for (var cx = 0; cx < grid.Width; cx++) {

                    double sum = 0, squared = 0;

                    for (var y = 0; y < Per; y++) {

                        for (var x = 0; x < Per; x++) {

                            var offset = (y * Width + cx * Per + x) * 2;
                            var h = (short)(band[offset] | band[offset + 1] << 8) * 0.5;

                            sum += h;
                            squared += h * h;

                        }

                    }

                    var i = cy * grid.Width + cx;

                    grid.Mean[i] = (float)(sum / (Per * Per));
                    grid.Relief[i] = grid.Mean[i];
                    grid.ReliefSquared[i] = (float)(squared / (Per * Per));
                    grid.Land[i] = 1;

                }

            });

            return Faces(grid, 512, 1_737_400, 6_000, 6_000);

        }

        // Near the shore the mean height is pulled onto a ramp through zero where half the disk is land, so smoothing never moves the coast off the real one.
        private static double Coast(double mean, double land) {

            var ramp = (2 * land - 1) * 40;
            var t = Math.Clamp((Math.Abs(land - 0.5) - 0.3) / 0.15, 0, 1);
            var weight = 1 - t * t * (3 - 2 * t);

            return mean + (ramp - mean) * weight;

        }

        // Each texel is a Gaussian-weighted disk of the grid around its direction, so faces need no seam handling of their own.
        // Heights are smoothed over sigma; relief is the spread of land heights over the wider reliefSigma, which the mountain layers are tuned to.
        private static Landmass Faces(Grid grid, int faceSize, double radius, double sigma, double reliefSigma) {

            var taps = (int)Math.Round(96 * reliefSigma * reliefSigma / (sigma * sigma));

            var side = faceSize + 2 * Landmass.Border;
            var height = new float[6 * side * side];
            var relief = new float[6 * side * side];
            var probe = new Landmass(faceSize, [height, relief]);

            var offsets = new double2[taps];
            var weights = new double[taps];
            var reliefWeights = new double[taps];
            var golden = Math.PI * (3 - Math.Sqrt(5));

            for (var k = 0; k < taps; k++) {

                var r = 2.5 * reliefSigma * Math.Sqrt((k + 0.5) / taps);

                offsets[k] = new double2(Math.Cos(k * golden), Math.Sin(k * golden)) * r;
                weights[k] = Math.Exp(-r * r / (2 * sigma * sigma));
                reliefWeights[k] = Math.Exp(-r * r / (2 * reliefSigma * reliefSigma));

            }

            Console.WriteLine($"Sampling {faceSize}x{faceSize} faces, sigma {sigma / 1000:F0} km");

            Parallel.For(0, 6 * side, row => {

                var face = row / side;
                var y = row % side;

                for (var x = 0; x < side; x++) {

                    var direction = CubeSphere.Direction(face, probe.TexelCoordinate(x), probe.TexelCoordinate(y));
                    var east = double3.Cross(double3.UnitY, direction);

                    east = east.LengthSquared() < 1e-12 ? double3.UnitX : double3.Normalize(east);

                    var north = double3.Cross(direction, east);
                    double sum = 0, landSum = 0, squaredSum = 0, landShare = 0, total = 0, reliefTotal = 0;

                    for (var k = 0; k < taps; k++) {

                        var angle = offsets[k] / radius;
                        var d = double3.Normalize(direction + east * Math.Tan(angle.X) + north * Math.Tan(angle.Y));
                        var sample = grid.Bilinear(Math.Asin(Math.Clamp(d.Y, -1, 1)) * 180 / Math.PI, Math.Atan2(-d.Z, d.X) * 180 / Math.PI);

                        sum += weights[k] * sample.X;
                        landSum += reliefWeights[k] * sample.Y;
                        squaredSum += reliefWeights[k] * sample.Z;
                        reliefTotal += reliefWeights[k];
                        landShare += weights[k] * sample.W;
                        total += weights[k];

                    }

                    var mean = landSum / reliefTotal;
                    var i = (face * side + y) * side + x;

                    height[i] = (float)Coast(sum / total, landShare / total);
                    relief[i] = (float)Math.Sqrt(Math.Max(squaredSum / reliefTotal - mean * mean, 0));

                }

            });

            return new Landmass(faceSize, [height, relief]);

        }

    }

    public static class Preview {

        // Shaded relief over a land and sea tint on an equirectangular map, for checking a landmass by eye.
        public static void Write(Landmass landmass, string path) {

            const int Width = 2048;
            const int Height = 1024;

            var rgba = new byte[Width * Height * 4];
            var light = double3.Normalize(new double3(-1, 1, 1));

            Parallel.For(0, Height, y => {

                for (var x = 0; x < Width; x++) {

                    var latitude = (0.5 - (y + 0.5) / Height) * Math.PI;
                    var longitude = ((x + 0.5) / Width - 0.5) * 2 * Math.PI;
                    var h = landmass.Sample(LandmassChannel.Height, Direction(latitude, longitude));
                    var r = landmass.Sample(LandmassChannel.Relief, Direction(latitude, longitude));
                    var east = landmass.Sample(LandmassChannel.Height, Direction(latitude, longitude + 0.002)) - h;
                    var north = landmass.Sample(LandmassChannel.Height, Direction(latitude + 0.002, longitude)) - h;
                    var normal = double3.Normalize(new double3(-east / 2000, 1, -north / 2000));
                    var shade = 0.55 + 0.45 * Math.Max(double3.Dot(normal, light), 0);
                    var tint = h < 0 ? new double3(0.1, 0.2, 0.45) * (1 + h / 12000) : double3.Lerp(new double3(0.3, 0.5, 0.25), new double3(0.75, 0.6, 0.45), Math.Clamp(r / 600, 0, 1));
                    var c = tint * shade;
                    var i = (y * Width + x) * 4;

                    rgba[i] = (byte)Math.Clamp(c.X * 255, 0, 255);
                    rgba[i + 1] = (byte)Math.Clamp(c.Y * 255, 0, 255);
                    rgba[i + 2] = (byte)Math.Clamp(c.Z * 255, 0, 255);
                    rgba[i + 3] = 255;

                }

            });

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, PngEncoder.Encode(rgba, Width, Height));

        }

        // A square of the surface centred on a place, north up: land cover colours under hillshade, water at its level.
        public static void Terrain(PlanetTerrain terrain, double radius, double latitude, double longitude, double span, string path) {

            const int Size = 768;

            var centre = Direction(latitude * Math.PI / 180, longitude * Math.PI / 180);
            var east = double3.Normalize(double3.Cross(double3.UnitY, centre));
            var north = double3.Cross(centre, east);
            var spacing = span / Size;
            var heights = new double[(Size + 1) * (Size + 1)];
            var samples = new TerrainSample[Size * Size];
            var watch = Stopwatch.StartNew();

            Parallel.For(0, Size + 1, y => {

                for (var x = 0; x <= Size; x++) {

                    var d = double3.Normalize(centre * radius + east * ((x - Size / 2.0) * spacing) + north * ((Size / 2.0 - y) * spacing));
                    var sample = terrain.Sample(d, spacing);

                    heights[y * (Size + 1) + x] = sample.Height;

                    if (x < Size && y < Size) {

                        samples[y * Size + x] = sample;

                    }

                }

            });

            var perSample = watch.Elapsed.TotalMicroseconds * Environment.ProcessorCount / ((Size + 1.0) * (Size + 1.0));
            var rgba = new byte[Size * Size * 4];
            var light = double3.Normalize(new double3(-1, 1.2, 1));
            var lowest = double.MaxValue;
            var highest = double.MinValue;

            for (var y = 0; y < Size; y++) {

                for (var x = 0; x < Size; x++) {

                    var h = heights[y * (Size + 1) + x];
                    var dx = heights[y * (Size + 1) + x + 1] - h;
                    var dy = heights[(y + 1) * (Size + 1) + x] - h;
                    var normal = double3.Normalize(new double3(-dx / spacing, 1, dy / spacing));
                    var shade = 0.35 + 0.65 * Math.Max(double3.Dot(normal, light), 0);
                    var sample = samples[y * Size + x];
                    var colour = Cover(sample.Cover, sample.Moisture, sample.Feature);

                    if (sample.Water >= 0.5f) {

                        var depth = Math.Clamp(-(h - sample.WaterLevel) / 60, 0, 1);

                        colour = double3.Lerp(new double3(0.25, 0.45, 0.5), new double3(0.03, 0.1, 0.25), depth);
                        shade = 0.85 + 0.15 * shade;

                    }

                    var c = colour * shade;
                    var i = (y * Size + x) * 4;

                    rgba[i] = (byte)Math.Clamp(c.X * 255, 0, 255);
                    rgba[i + 1] = (byte)Math.Clamp(c.Y * 255, 0, 255);
                    rgba[i + 2] = (byte)Math.Clamp(c.Z * 255, 0, 255);
                    rgba[i + 3] = 255;

                    lowest = Math.Min(lowest, h);
                    highest = Math.Max(highest, h);

                }

            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, PngEncoder.Encode(rgba, Size, Size));

            Console.WriteLine($"{path}: {span / 1000:F1} km across, heights {lowest:F0} to {highest:F0} m, about {perSample:F1} us a sample per thread");

        }

        private static double3 Cover(TerrainCover cover, float moisture, float feature) => cover switch {

            TerrainCover.Snow => new(0.92, 0.94, 0.97),
            TerrainCover.Tundra => new(0.5, 0.48, 0.4),
            TerrainCover.Bare => new(0.85, 0.7, 0.5),
            TerrainCover.Sparse => new(0.75, 0.65, 0.45),
            TerrainCover.Shrub => new(0.55, 0.55, 0.35),
            TerrainCover.Grass => new(0.45, 0.62, 0.3),
            TerrainCover.NeedleForest => new(0.15, 0.32, 0.2),
            TerrainCover.MixedForest => new(0.2, 0.4, 0.2),
            TerrainCover.BroadleafForest => new(0.15, 0.42, 0.15),
            TerrainCover.Wetland => new(0.3, 0.45, 0.35),
            TerrainCover.Mangrove => new(0.2, 0.35, 0.25),
            TerrainCover.Mare => new double3(0.28) + new double3(0.25 * feature),
            TerrainCover.Highland => new double3(0.6) + new double3(0.25 * feature),
            _ => new(0.6, 0.6, 0.6),

        };

        public static double3 Direction(double latitude, double longitude) => new(Math.Cos(latitude) * Math.Cos(longitude), Math.Sin(latitude), -Math.Cos(latitude) * Math.Sin(longitude));

    }

}
