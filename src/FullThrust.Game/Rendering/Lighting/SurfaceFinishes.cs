using System.IO.Enumeration;
using System.Text.Json;
using Brutal.Numerics;

namespace FullThrust.Game.Rendering.Lighting;

public sealed class SurfaceFinishData {

    // Model file relative to the models folder, and material name; * and ? match as in file names.
    public string Model { get; set; } = "*";

    public string Material { get; set; } = "*";

    // Lacquer over the base, 0 to 1, and the lacquer's own roughness.
    public float? ClearCoat { get; set; }

    public float? ClearCoatRoughness { get; set; }

    // Brushed metal, -1 to 1: positive stretches highlights along the surface tangent, negative across it.
    public float? Anisotropy { get; set; }

    public float? Soot { get; set; }

    public float? Weathering { get; set; }

    public float? Frost { get; set; }

    // How readily ice takes on paint that covers a bare tank, 0 to 1. Bare metal always ices.
    public float? Ice { get; set; }

    // For concrete and plaster on large structures: hides how often the texture repeats, which no regular pattern bears.
    public bool? Laid { get; set; }

    // Hexagonal tiles painted across the material's texture, so that heat can mark them one by one.
    public float? Tiles { get; set; }

}

public sealed class SurfaceFinishesData {

    public List<SurfaceFinishData> Finishes { get; set; } = [];

}

// Layers authored over a model's own materials and matched by name, so parts gain them without being rebuilt; later matches override earlier ones field by field.
public sealed class SurfaceFinishes {

    private static readonly JsonSerializerOptions Options = new() {

        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,

    };

    private readonly List<SurfaceFinishData> _finishes;

    private SurfaceFinishes(List<SurfaceFinishData> finishes) {

        _finishes = finishes;

    }

    public static SurfaceFinishes Load(string file) {

        var data = File.Exists(file) ? JsonSerializer.Deserialize<SurfaceFinishesData>(File.ReadAllText(file), Options) : null;

        return new SurfaceFinishes(data?.Finishes ?? []);

    }

    // `models` are the files that its hull is put together from.
    // Layers: x clear coat, y its roughness, z anisotropy, w soot. Wear: x weathering, y frost, z tiles, w ice.
    public (float4 Layers, float4 Wear, bool Laid) For(string[] models, string material) {

        var clearCoat = 0.0f;
        var clearCoatRoughness = 0.08f;
        var anisotropy = 0.0f;
        var soot = 0.0f;
        var weathering = 0.0f;
        var frost = 0.0f;
        var tiles = 0.0f;
        var ice = 0.0f;
        var laid = false;

        foreach (var finish in _finishes) {

            if (!models.Any(m => FileSystemName.MatchesSimpleExpression(finish.Model, m)) || !FileSystemName.MatchesSimpleExpression(finish.Material, material)) {

                continue;

            }

            clearCoat = finish.ClearCoat ?? clearCoat;
            clearCoatRoughness = finish.ClearCoatRoughness ?? clearCoatRoughness;
            anisotropy = finish.Anisotropy ?? anisotropy;
            soot = finish.Soot ?? soot;
            weathering = finish.Weathering ?? weathering;
            frost = finish.Frost ?? frost;
            tiles = finish.Tiles ?? tiles;
            ice = finish.Ice ?? ice;
            laid = finish.Laid ?? laid;

        }

        return (new float4(Math.Clamp(clearCoat, 0, 1), Math.Clamp(clearCoatRoughness, 0, 1), Math.Clamp(anisotropy, -1, 1), Math.Clamp(soot, 0, 1)), new float4(Math.Clamp(weathering, 0, 1), Math.Clamp(frost, 0, 1), Math.Max(tiles, 0), Math.Clamp(ice, 0, 1)), laid);

    }

}
