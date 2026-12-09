namespace FullThrust.Core.Terrain;

public interface ITerrainFactory {

    ITerrain Create(TerrainData data, double radius);

}

// Baked packs are large and machine-local, so they are found in data/terrain folders rather than copied with the build.
public sealed class TerrainFactory : ITerrainFactory {

    public const string RootVariable = "FULLTHRUST_TERRAIN";

    private readonly Dictionary<string, Func<TerrainData, double, ITerrain>> _providers = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyList<string> _roots;

    public TerrainFactory(IReadOnlyList<string> roots) {

        _roots = roots;

        Register("procedural", (data, radius) => new ProceduralTerrain(data, radius));
        Register("baked", CreateBaked);

    }

    public static TerrainFactory Default { get; } = new(DefaultRoots());

    public IReadOnlyList<string> Roots => _roots;

    public void Register(string source, Func<TerrainData, double, ITerrain> create) => _providers[source] = create;

    public ITerrain Create(TerrainData data, double radius) {

        if (!_providers.TryGetValue(data.Source, out var create)) {

            throw new InvalidDataException($"Unknown terrain source '{data.Source}'.");

        }

        return create(data, radius);

    }

    public string? Find(string path) {

        foreach (var root in _roots) {

            var candidate = Path.Combine(root, path);

            if (File.Exists(candidate)) {

                return candidate;

            }

        }

        return null;

    }

    private ITerrain CreateBaked(TerrainData data, double radius) {

        var path = Find(data.Path) ?? throw new FileNotFoundException(
            $"Baked terrain '{data.Path}' was not found in {string.Join(", ", _roots)}. Bake it with: dotnet run -c Release --project tools/FullThrust.TerrainBake -- all", data.Path);

        var pack = new TerrainTilePack(path);

        ITerrainDetail detail = string.Equals(data.Type, "cratered", StringComparison.OrdinalIgnoreCase)
            ? new CrateredDetail(radius, data.Seed, data.LargestCrater, data.SmallestCrater, data.CraterDensity)
            : new ContinentalDetail(radius, data.Seed, data.DetailGain);

        return new BakedTerrain(data, radius, pack, detail);

    }

    // The FULLTHRUST_TERRAIN folder, then data/terrain beside the executable and in each folder above it (the repository root in development).
    private static List<string> DefaultRoots() {

        var roots = new List<string>();

        if (Environment.GetEnvironmentVariable(RootVariable) is { Length: > 0 } variable) {

            roots.Add(variable);

        }

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent) {

            roots.Add(Path.Combine(directory.FullName, "data", "terrain"));

        }

        return roots;

    }

}
