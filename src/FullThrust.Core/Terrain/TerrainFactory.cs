namespace FullThrust.Core.Terrain;

public interface ITerrainFactory {

    ITerrain Create(TerrainData data, double radius);

}

// Builds each body's terrain from its data; other sources can be registered by name.
public sealed class TerrainFactory : ITerrainFactory {

    private readonly Dictionary<string, Func<TerrainData, double, ITerrain>> _providers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Landmass> _landmasses = new(StringComparer.OrdinalIgnoreCase);

    public TerrainFactory() {

        Register("planet", CreatePlanet);

    }

    public static TerrainFactory Default { get; } = new();

    public void Register(string source, Func<TerrainData, double, ITerrain> create) => _providers[source] = create;

    public ITerrain Create(TerrainData data, double radius) {

        if (!_providers.TryGetValue(data.Source, out var create)) {

            throw new InvalidDataException($"Unknown terrain source '{data.Source}'.");

        }

        return create(data, radius);

    }

    // data/landmass beside the executable or in a folder above it (the repository root in development).
    public static string? FindLandmass(string path) {

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent) {

            var candidate = Path.Combine(directory.FullName, "data", "landmass", path);

            if (File.Exists(candidate)) {

                return candidate;

            }

        }

        return null;

    }

    // A landmass is read once however many systems are built from it, as tests do.
    private ITerrain CreatePlanet(TerrainData data, double radius) {

        Landmass landmass;

        lock (_landmasses) {

            if (!_landmasses.TryGetValue(data.Landmass, out landmass!)) {

                var path = FindLandmass(data.Landmass) ?? throw new FileNotFoundException($"Landmass '{data.Landmass}' was not found in a data/landmass folder. Regenerate it with: dotnet run -c Release --project tools/FullThrust.Landmass", data.Landmass);

                landmass = Landmass.Load(path);
                _landmasses[data.Landmass] = landmass;

            }

        }

        return new PlanetTerrain(data, radius, landmass);

    }

}
