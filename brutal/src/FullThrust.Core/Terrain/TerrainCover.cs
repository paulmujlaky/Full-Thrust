namespace FullThrust.Core.Terrain;

// Surface cover classes shared by baked land cover, material mapping and vegetation scatter. Values are stored in baked tiles: append only.
public enum TerrainCover : byte {

    None = 0,
    Ocean = 1,
    Water = 2,
    Snow = 3,
    Bare = 4,
    Sparse = 5,
    Grass = 6,
    Shrub = 7,
    Crop = 8,
    NeedleForest = 9,
    BroadleafForest = 10,
    MixedForest = 11,
    Wetland = 12,
    Mangrove = 13,
    Urban = 14,
    Tundra = 15,
    Mare = 16,
    Highland = 17,

}

public static class TerrainCovers {

    public const int Count = 18;

    public static bool IsWater(TerrainCover cover) => cover is TerrainCover.Ocean or TerrainCover.Water;

    public static bool IsForest(TerrainCover cover) => cover is TerrainCover.NeedleForest or TerrainCover.BroadleafForest or TerrainCover.MixedForest or TerrainCover.Mangrove;

    public static TerrainCover Parse(string name) {

        if (Enum.TryParse<TerrainCover>(name, true, out var cover)) {

            return cover;

        }

        throw new InvalidDataException($"Unknown terrain cover '{name}'.");

    }

}
