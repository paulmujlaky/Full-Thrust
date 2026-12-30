namespace FullThrust.Core.Terrain;

public interface ITerrainFactory {

    ITerrain Create(TerrainData data, double radius);

}

// Builds each body's terrain from its data; other sources can be registered by name.
public sealed class TerrainFactory : ITerrainFactory {

    private readonly Dictionary<string, Func<TerrainData, double, ITerrain>> _providers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Landmass> _landmasses = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ReliefField> _reliefs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TerrainPaving> _pavings = new(StringComparer.OrdinalIgnoreCase);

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

    public static string? FindLandmass(string path) => Find(Path.Combine("landmass", path));

    // In data beside the executable or the working folder, or in a folder above either (the repository root in development).
    private static string? Find(string path) {

        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() }) {

            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent) {

                var candidate = Path.Combine(directory.FullName, "data", path);

                if (File.Exists(candidate)) {

                    return candidate;

                }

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

        return new PlanetTerrain(data, radius, landmass, Patches(data), data.Relief.Length > 0 ? Relief(data.Relief, radius) : null, data.Paving.Length > 0 ? Paving(data.Paving, radius) : null);

    }

    private TerrainPaving Paving(string name, double radius) {

        lock (_landmasses) {

            if (!_pavings.TryGetValue(name, out var paving)) {

                var path = Find(Path.Combine("terrain", name)) ?? throw new FileNotFoundException($"The map of paving '{name}' was not found in a data/terrain folder. Fetch it with: sh tools/fetch-mods.sh");

                _pavings[name] = paving = TerrainPaving.Load(path, radius);

            }

            return paving;

        }

    }

    // The world's pack, then any others whose names start like it, which hold single regions finer.
    private ReliefField Relief(string name, double radius) {

        lock (_landmasses) {

            if (_reliefs.TryGetValue(name, out var field)) {

                return field;

            }

            var main = Find(Path.Combine("terrain", name + ".relief")) ?? throw new FileNotFoundException($"The measured ground '{name}.relief' was not found in a data/terrain folder. Fetch it with: sh tools/fetch-terrain.sh");
            var regions = Directory.GetFiles(Path.GetDirectoryName(main)!, name + "-*.relief").Order(StringComparer.Ordinal);

            return _reliefs[name] = new ReliefField([ReliefPack.Open(main), .. regions.Select(ReliefPack.Open)], radius);

        }

    }

    public static TerrainPatch[] Patches(TerrainData data) => data.Patches.Select(p => TerrainPatch.Load(FindLandmass(p.File) ?? throw new FileNotFoundException($"Terrain patch '{p.File}' was not found in a data/landmass folder. Regenerate it with: dotnet run -c Release --project tools/FullThrust.Landmass moon", p.File), p.Blend, p.Detail)).ToArray();

}
