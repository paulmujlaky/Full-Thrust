using FullThrust.TerrainBake;

// dotnet run -c Release --project tools/FullThrust.TerrainBake -- [fetch | prepare | earth | moon | all | inspect <tif>... | terraces (source | <pack>) [<image prefix>]] [--sources <dir>] [--output <dir>] [--threads <n>] [--affinity <hex mask>] [--level <preview depth>]
var sources = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FullThrust", "terrain-sources");
var output = Path.Combine(FindRepository(), "data", "terrain");
var commands = new List<string>();
var cape = new Region("cape", 28.6083, -80.6041, 35000, 12);
int? level = null;

for (var i = 0; i < args.Length; i++) {

    switch (args[i]) {

        case "--sources":
            sources = args[++i];
            break;

        case "--output":
            output = args[++i];
            break;

        case "--level":
            level = int.Parse(args[++i]);
            break;

        case "--affinity":
            // Pins the bake to chosen cores, e.g. FFFF0000 for the E-cores of a machine whose P-cores are unstable under load.
            System.Diagnostics.Process.GetCurrentProcess().ProcessorAffinity = (nint)Convert.ToInt64(args[++i], 16);
            break;

        case "--threads":
            Baker.Threads = int.Parse(args[++i]);
            break;

        default:
            commands.Add(args[i]);
            break;

    }

}

if (commands is ["inspect", .. var files]) {

    foreach (var file in files) {

        using var tiff = new GeoTiff(file);

        Console.WriteLine(tiff.Describe());

    }

    return;

}

if (commands is ["map", var mapPack, var mapType, var mapPrefix, .. var view]) {

    var numbers = view.Select(double.Parse).ToArray();

    MapPreview.Render(mapPack, mapType, mapPrefix, numbers.Length > 0 ? numbers[0] : 0, numbers.Length > 1 ? numbers[1] : 0, numbers.Length > 2 ? numbers[2] : 360, 1024);

    return;

}

if (commands is ["terraces", var terracesPack, .. var terracesImages]) {

    if (terracesPack == "source") {

        using var earth = new EarthSource(sources, cape, true);

        Terraces.Source(earth, terracesImages.FirstOrDefault());

    } else {

        Terraces.Pack(terracesPack, terracesImages.FirstOrDefault());

    }

    return;

}

if (commands is ["stats", var packPath]) {

    using var pack = new FullThrust.Core.Terrain.TerrainTilePack(packPath, false);
    var record = new byte[FullThrust.Core.Terrain.TerrainTilePack.ScratchBytes * 2];

    foreach (var group in Enumerable.Range(0, pack.Count).GroupBy(i => pack.Node(i).Level)) {

        long height = 0, cover = 0, albedo = 0;

        foreach (var i in group) {

            pack.ReadRecord(i, record, out var h, out var c, out var a);
            height += h;
            cover += c;
            albedo += a;

        }

        var n = group.Count();

        Console.WriteLine($"level {group.Key}: {n} tiles, mean height {height / n} B, cover {cover / n} B, albedo {albedo / n} B");

    }

    return;

}

if (commands.Count == 0) {

    commands.Add("all");

}

var all = commands.Contains("all");

if (all || commands.Contains("fetch")) {

    await Fetch(sources);

}

if (all || commands.Contains("prepare") || commands.Contains("earth")) {

    EarthSource.Prepare(sources);

}

if (all || commands.Contains("earth")) {

    using var earth = new EarthSource(sources, cape);

    new Baker(earth, level, level is null).Bake(Path.Combine(output, "earth.ftt"));

}

if (all || commands.Contains("moon")) {

    using var moon = new MoonSource(sources);

    new Baker(moon, level, level is null).Bake(Path.Combine(output, "moon.ftt"));

}

// Downloads every source file not already in the cache; partial downloads are discarded.
static async Task Fetch(string sources) {

    var downloads = new List<(string Url, string Path)>();

    foreach (var (north, west) in SourceFiles.EtopoTiles()) {

        var name = SourceFiles.Etopo(north, west);

        downloads.Add((SourceFiles.EtopoUrl + name, Path.Combine(sources, "etopo15s", name)));

    }

    foreach (var tile in SourceFiles.BlueMarbleTiles) {

        downloads.Add((SourceFiles.BlueMarbleUrl + SourceFiles.BlueMarble(tile), Path.Combine(sources, "bmng", SourceFiles.BlueMarble(tile))));

    }

    downloads.Add((SourceFiles.LandCoverUrl, Path.Combine(sources, "lc100", "PROBAV_LC100_2019_Discrete-Classification-map.tif")));
    downloads.Add((SourceFiles.ElevationUrl, Path.Combine(sources, "regional", "USGS_13_n29w081.tif")));
    downloads.Add((SourceFiles.WorldCoverUrl, Path.Combine(sources, "regional", "ESA_WorldCover_10m_2021_v200_N27W081_Map.tif")));
    downloads.Add((SourceFiles.LolaUrl, Path.Combine(sources, "lola", "LDEM_128.IMG")));
    downloads.Add((SourceFiles.ClementineUrl, Path.Combine(sources, "clementine", "Lunar_Clementine_UVVIS_750nm_Global_Mosaic_118m_v2.tif")));

    using var http = new HttpClient { Timeout = TimeSpan.FromHours(2) };

    http.DefaultRequestHeaders.UserAgent.ParseAdd("FullThrust-TerrainBake/1.0");

    await Parallel.ForEachAsync(downloads, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (download, token) => {

        if (File.Exists(download.Path)) {

            return;

        }

        Directory.CreateDirectory(Path.GetDirectoryName(download.Path)!);
        Console.WriteLine($"Downloading {download.Url}");

        var partial = download.Path + ".partial";

        using (var response = await http.GetAsync(download.Url, HttpCompletionOption.ResponseHeadersRead, token)) {

            response.EnsureSuccessStatusCode();

            await using var file = File.Create(partial);

            await response.Content.CopyToAsync(file, token);

        }

        File.Move(partial, download.Path, true);

    });

}

static string FindRepository() {

    for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent) {

        if (File.Exists(Path.Combine(directory.FullName, "FullThrust.slnx"))) {

            return directory.FullName;

        }

    }

    return Directory.GetCurrentDirectory();

}
