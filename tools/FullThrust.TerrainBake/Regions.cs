using System.Diagnostics;
using Brutal.Numerics;
using FullThrust.Core.Terrain;

namespace FullThrust.TerrainBake;

// Places baked finer than the world. Each lies over those before it, so the order is part of the data.
public sealed class Regions(string sources, string output) {

    private const double Radius = 6_371_000;

    // Metres between texels: 76 at level 10, 38 at 11 and 9.5 at 13, the last from the 10 m survey of the United States.
    public static readonly ReliefRegion[] All = [

        // Under the ways to orbit.
        At("Great Lakes", 9, 45.0, -84.5, 420),
        Along("Florida", 10, 25.4, -80.9, 30.4, -82.0, 150),
        Along("East Coast", 10, 30.5, -81.3, 41.2, -72.8, 65),
        Along("California", 10, 32.7, -117.0, 38.3, -122.8, 90),
        At("Bahamas", 10, 25.2, -77.4, 130),

        // Ranges.
        Along("Western Alps", 11, 44.3, 7.0, 46.1, 7.6, 65),
        Along("Eastern Alps", 11, 46.4, 8.2, 47.0, 13.0, 70),
        Along("Karakoram", 11, 35.6, 75.6, 30.8, 79.6, 75),
        Along("Himalaya", 11, 30.2, 80.4, 27.8, 88.4, 70),
        Along("Colorado Rockies", 11, 40.4, -105.9, 37.6, -107.2, 60),
        At("Tetons", 11, 43.9, -110.4, 60),
        Along("Canadian Rockies", 11, 48.6, -113.7, 52.4, -117.1, 45),
        Along("Sierra Nevada", 11, 36.3, -118.4, 38.4, -119.8, 45),
        Along("Cascades", 11, 43.5, -121.9, 48.7, -121.4, 32),
        Along("Patagonia", 11, -47.0, -73.2, -51.0, -73.0, 48),
        At("Aconcagua", 11, -32.8, -70.0, 60),
        At("Cordillera Blanca", 11, -9.2, -77.6, 55),
        At("Cusco", 11, -13.3, -72.2, 60),
        At("Denali", 11, 62.9, -151.0, 65),
        At("Saint Elias", 11, 60.5, -140.4, 60),
        Along("Southern Alps", 11, -45.0, 167.8, -43.3, 170.6, 48),
        Along("Caucasus", 11, 43.3, 42.4, 42.7, 44.8, 45),
        At("Pyrenees", 11, 42.7, 0.4, 65),
        At("Japanese Alps", 11, 35.8, 138.2, 65),
        At("Tian Shan", 11, 42.2, 80.1, 60),
        At("High Atlas", 11, 31.1, -7.9, 45),

        // Landmarks.
        Along("Norwegian Fjords", 11, 60.7, 6.4, 62.3, 7.3, 65),
        At("Lofoten", 11, 68.2, 14.4, 55),
        At("Iceland", 11, 64.1, -18.6, 85),
        At("Highlands", 11, 57.0, -5.3, 65),
        At("Hawaii", 11, 19.7, -155.5, 70),
        At("Kilimanjaro", 11, -3.1, 37.4, 35),
        At("Drakensberg", 11, -29.2, 29.4, 40),
        At("Grand Canyon", 11, 36.3, -112.3, 75),
        Along("Canyonlands", 11, 38.4, -109.8, 36.9, -110.3, 55),
        At("Death Valley", 11, 36.4, -117.0, 55),

        // Where the missions start and land.
        At("Cape Canaveral", 11, 28.5, -80.65, 60),
        At("Vandenberg", 11, 34.7, -120.4, 55),
        At("Van Horn", 11, 31.4, -104.8, 55),
        At("Edwards", 11, 34.95, -117.85, 45),
        At("Zaragoza", 11, 41.66, -1.04, 35),
        At("Moron", 11, 37.18, -5.61, 35),
        new("Cape Canaveral Pads", 13, 28.44, -80.565, 28.66, -80.66, 8_000, 3_500),
        new("Vandenberg Pads", 13, 34.635, -120.605, 34.635, -120.605, 7_000, 3_500),
        new("Launch Site One", 13, 31.435, -104.76, 31.435, -104.76, 7_000, 3_500),
        At("Starbase", 11, 25.97, -97.22, 45),
        new("Starbase Pads", 13, 25.996, -97.155, 25.955, -97.245, 5_000, 2_500),

    ];

    private static ReliefRegion At(string name, int level, double latitude, double longitude, double kilometres) => Along(name, level, latitude, longitude, latitude, longitude, kilometres);

    private static ReliefRegion Along(string name, int level, double latitude, double longitude, double toLatitude, double toLongitude, double kilometres) => new(name, level, latitude, longitude, toLatitude, toLongitude, kilometres * 1000, Math.Clamp(kilometres * 180, 9_000, 25_000));

    private string PathOf(int index) => Path.Combine(output, $"earth-{index:00}-{All[index].Name.ToLowerInvariant().Replace(' ', '-')}.relief");

    public void Bake(string[] names) {

        var sea = new SeaFloor(Path.Combine(sources, "etopo-60s.tif"));

        for (var i = 0; i < All.Length; i++) {

            var region = All[i];
            var wanted = names.Any(n => region.Name.Contains(n, StringComparison.OrdinalIgnoreCase));

            if (wanted || names.Length == 0 && !File.Exists(PathOf(i))) {

                Bake(i, sea);

            }

        }

    }

    private void Bake(int index, SeaFloor sea) {

        var clock = Stopwatch.StartNew();
        var region = All[index];
        var from = TerrainSites.Direction(region.Latitude * Math.PI / 180, region.Longitude * Math.PI / 180);
        var to = TerrainSites.Direction(region.ToLatitude * Math.PI / 180, region.ToLongitude * Math.PI / 180);
        var folder = Path.Combine(sources, "fine");

        Directory.CreateDirectory(folder);

        // Over the world and the regions before this one, which it fades into.
        using var under = new ReliefField([ReliefPack.Open(Path.Combine(output, "earth.relief")), .. Enumerable.Range(0, index).Where(i => File.Exists(PathOf(i))).Select(i => ReliefPack.Open(PathOf(i)))], Radius);

        var surveyed = region.Level > 11;
        var first = surveyed ? 12 : ReliefWorld;
        var nodes = new List<TerrainNode>();

        for (var face = 0; face < 6; face++) {

            Collect(new TerrainNode(face, 0, 0, 0), region, from, to, first, nodes);

        }

        Fetch(nodes, region, folder, surveyed, out var degrees, out var threes);

        using var pack = new ReliefPackWriter(PathOf(index), ReliefWorld, [region]);

        for (var level = first; level <= region.Level; level++) {

            var height = surveyed ? 10812 : OverviewFor(level);
            var scale = 3600 / height;

            var land = new DegreeHeights(degrees, surveyed ? 2 : 64 * Math.Max(scale, 1), t => {

                using var cog = Cog.Open(HeightPath(folder, t, surveyed));
                var image = Web.Pick(cog, height);
                var values = cog.Heights(image);

                return surveyed ? Trim(values, image.Width) : new DegreeHeights.Tile(image.Width, image.Height, values, (scale - 1) / 2.0 / scale);

            });

            using var covers = new Covers(threes, surveyed ? 36000 : Math.Max(OverviewFor(level) * 5 / 2, 2250), 3000, t => Cog.Open(CoverPath(folder, t)));
            var makers = new ThreadLocal<Worker>(() => new Worker(new TileMaker(land, sea, covers)));

            Parallel.ForEach(nodes.Where(n => n.Level == level), new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, node => {

                var worker = makers.Value!;

                worker.Maker.Make(node);

                if (Blend(node, worker.Maker.Tile, region, from, to, under)) {

                    pack.Add(node, ReliefTile.Pack(worker.Maker.Tile, World.StepFor(worker.Maker.Tile, node.Level)));

                }

            });

        }

        pack.Finish();
        Directory.Delete(folder, true);
        Console.WriteLine($"{region.Name}: {pack.Count} tiles, {new FileInfo(PathOf(index)).Length / 1e6:F0} MB in {clock.Elapsed.TotalSeconds:F0} s");

    }

    private const int ReliefWorld = World.Finest;

    // Rows of a degree's overview whose pixels are no wider than a level's texels.
    private static int OverviewFor(int level) => Math.Max(3600 >> Math.Max(11 - level, 0), 450);

    private sealed record Worker(TileMaker Maker);

    private static void Collect(in TerrainNode node, in ReliefRegion region, double3 from, double3 to, int first, List<TerrainNode> nodes) {

        var centre = CubeSphere.Center(node);
        var ab = to - from;
        var t = Math.Clamp(double3.Dot(centre - from, ab) / Math.Max(double3.Dot(ab, ab), 1e-30), 0, 1);
        var reach = CubeSphere.EdgeLength(node, Radius) * 0.8;

        // A face's own middle lies too far off for its corners to be judged by it.
        if (node.Level > 2 && (centre - (from + ab * t)).Length() * Radius > region.Radius + region.Blend + reach) {

            return;

        }

        if (node.Level >= first) {

            nodes.Add(node);

        }

        if (node.Level < region.Level) {

            for (var i = 0; i < 4; i++) {

                Collect(node.Child(i), region, from, to, first, nodes);

            }

        }

    }

    // Eases the tile into the coarser ground at the region's edge; false where nothing of the region is left.
    private static bool Blend(in TerrainNode node, ReliefTile tile, in ReliefRegion region, double3 from, double3 to, ReliefField under) {

        var any = false;
        var step = node.Size / ReliefTile.Interior;

        for (var y = 0; y < ReliefTile.Side; y++) {

            for (var x = 0; x < ReliefTile.Side; x++) {

                var d = CubeSphere.Direction(node.Face, node.U0 + (x - ReliefTile.Border + 0.5) * step, node.V0 + (y - ReliefTile.Border + 0.5) * step);
                var share = ReliefField.Share(region, from, to, Radius, d);

                any |= share > 0;

                if (share >= 1) {

                    continue;

                }

                var i = y * ReliefTile.Side + x;

                under.Sample(d, CubeSphere.EdgeLength(node, Radius) / ReliefTile.Interior, true, out var point);

                var texel = CubeSphere.EdgeLength(node, Radius) / ReliefTile.Interior;
                var shore = double.Lerp(Math.Clamp(point.Shore / texel, -ReliefTile.ShoreReach, ReliefTile.ShoreReach), tile.Shores[i] / (double)ReliefTile.ShoreSteps, share);
                var water = shore < 0;
                var sea = point.Sea >= 0.5;
                var was = (TerrainCover)tile.Covers[i];
                var there = point.Shore < 0 ? sea ? point.SeaBed : point.LakeLevel : point.Land;

                if (TerrainCovers.IsWater(was) != water) {

                    // Drawn over from the other side of the shore, whose height and cover then hold alone.
                    tile.Heights[i] = (float)(water ? sea ? Math.Min(point.SeaBed, -1.5) : point.LakeLevel : point.Land);
                    tile.Covers[i] = (byte)(water ? sea ? TerrainCover.Ocean : TerrainCover.Water : Most(point.Shares));

                } else {

                    tile.Heights[i] = (float)double.Lerp(point.Shore < 0 == water ? there : tile.Heights[i], tile.Heights[i], share);

                    if (!water && share < 0.5) {

                        tile.Covers[i] = (byte)Most(point.Shares);

                    }

                }

                tile.Shores[i] = (sbyte)Math.Clamp(Math.Round(shore * ReliefTile.ShoreSteps), -127, 127);

            }

        }

        return any;

    }

    private static TerrainCover Most(in GroundShares shares) {

        var best = 0;

        for (var k = 1; k < GroundShares.Count; k++) {

            best = shares[k] > shares[best] ? k : best;

        }

        return (GroundKind)best switch {

            GroundKind.Forest => TerrainCover.MixedForest,
            GroundKind.Shrub => TerrainCover.Shrub,
            GroundKind.Crop => TerrainCover.Crop,
            GroundKind.Bare => TerrainCover.Bare,
            GroundKind.Snow => TerrainCover.Snow,
            GroundKind.Wetland => TerrainCover.Wetland,
            GroundKind.Tundra => TerrainCover.Tundra,
            _ => TerrainCover.Grass,

        };

    }

    private static string HeightPath(string folder, (int Latitude, int Longitude) t, bool surveyed) => Path.Combine(folder, (surveyed ? "survey-" : "heights-") + Catalogue.Corner(t.Latitude, t.Longitude, false));

    private static string CoverPath(string folder, (int, int) t) => Path.Combine(folder, "cover-" + Catalogue.Corner(t.Item1, t.Item2, false));

    private void Fetch(List<TerrainNode> nodes, in ReliefRegion region, string folder, bool surveyed, out List<(int, int)> degrees, out List<(int, int)> threes) {

        var found = new HashSet<(int, int)>();
        var wide = new HashSet<(int, int)>();
        var coarse = nodes[0].Level + (surveyed ? 0 : 1);

        foreach (var node in nodes.Where(n => n.Level == coarse)) {

            for (var k = 0; k < 25; k++) {

                var d = CubeSphere.Direction(node.Face, node.U0 + (k % 5 / 4.0 * 1.2 - 0.1) * node.Size, node.V0 + (k / 5 / 4.0 * 1.2 - 0.1) * node.Size);
                var latitude = (int)Math.Floor(Math.Asin(d.Y) * 180 / Math.PI);
                var longitude = (int)Math.Floor(Math.Atan2(-d.Z, d.X) * 180 / Math.PI);

                found.Add((latitude, longitude));
                wide.Add(((int)Math.Floor(latitude / 3.0) * 3, (int)Math.Floor(longitude / 3.0) * 3));

            }

        }

        degrees = Catalogue.HeightTiles(sources).Where(found.Contains).ToList();
        threes = Catalogue.CoverTiles(sources).Where(wide.Contains).ToList();

        var rows = OverviewFor(region.Level);
        var guess = 3 * rows * rows;

        World.Each(region.Name + " heights", degrees.Where(t => !File.Exists(HeightPath(folder, t, surveyed))).ToList(), surveyed ? 1 : 12, t => {

            var survey = $"https://prd-tnm.s3.amazonaws.com/StagedProducts/Elevation/13/TIFF/current/n{t.Item1 + 1:00}w{-t.Item2:000}/USGS_13_n{t.Item1 + 1:00}w{-t.Item2:000}.tif";
            var fine = Catalogue.Heights(t.Item1, t.Item2, true);

            // A few countries are left out of the finest set, which leaves their coarser one.
            World.Save(HeightPath(folder, t, surveyed), (surveyed ? Web.Get(survey) : Web.Overview(fine, rows, guess)) ?? Web.Get(Catalogue.Heights(t.Item1, t.Item2, false)) ?? throw new FileNotFoundException(fine));

        });

        World.Each(region.Name + " covers", threes.Where(t => !File.Exists(CoverPath(folder, t))).ToList(), 8, t => World.Save(CoverPath(folder, t), (surveyed ? Web.Get(Catalogue.Cover(t.Item1, t.Item2)) : Web.Overview(Catalogue.Cover(t.Item1, t.Item2), 9000, 4_000_000))!));

    }

    // The survey's tiles reach six pixels into their neighbours all round, and mark the sea with a huge negative number.
    private static DegreeHeights.Tile Trim(float[] values, int width) {

        const int Side = 10800;

        var trimmed = new float[Side * Side];
        var edge = (width - Side) / 2;

        for (var y = 0; y < Side; y++) {

            for (var x = 0; x < Side; x++) {

                var value = values[(y + edge) * width + x + edge];

                trimmed[y * Side + x] = value < -500 ? float.NaN : value;

            }

        }

        return new DegreeHeights.Tile(Side, Side, trimmed, 0.5);

    }

}
