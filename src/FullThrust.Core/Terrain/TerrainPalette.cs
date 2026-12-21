using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// Surface albedo and roughness from terrain samples, driven by the colours in the body's terrain data.
public sealed class TerrainPalette {

    private readonly bool _cratered;

    public float3 DeepWater { get; }

    public float3 ShallowWater { get; }

    private readonly float3 _beach;
    private readonly float3 _lowland;
    private readonly float3 _dry;
    private readonly float3 _highland;
    private readonly float3 _rock;
    private readonly float3 _snow;
    private readonly float3 _mare;
    private readonly float3 _ejecta;

    private readonly TerrainChannel[] _coverChannels = new TerrainChannel[TerrainCovers.Count];

    public TerrainPalette(TerrainData data) {

        _cratered = string.Equals(data.Type, "cratered", StringComparison.OrdinalIgnoreCase);

        DeepWater = Color(data, "deepWater", new float3(0.006f, 0.02f, 0.045f));
        ShallowWater = Color(data, "shallowWater", new float3(0.02f, 0.07f, 0.09f));

        _beach = Color(data, "beach", new float3(0.55f, 0.5f, 0.38f));
        _lowland = Color(data, "lowland", new float3(0.07f, 0.12f, 0.035f));
        _dry = Color(data, "dry", new float3(0.32f, 0.26f, 0.15f));
        _highland = Color(data, "highland", new float3(0.2f, 0.17f, 0.12f));
        _rock = Color(data, "rock", new float3(0.22f, 0.2f, 0.18f));
        _snow = Color(data, "snow", new float3(0.85f, 0.87f, 0.9f));
        _mare = Color(data, "mare", new float3(0.1f));
        _ejecta = Color(data, "ejecta", new float3(0.48f, 0.47f, 0.45f));

        for (var i = 0; i < TerrainCovers.Count; i++) {

            _coverChannels[i] = DefaultChannel((TerrainCover)i);

        }

        foreach (var (cover, channel) in data.CoverMaterials) {

            if (!Enum.TryParse<TerrainChannel>(channel, true, out var parsed)) {

                throw new InvalidDataException($"Unknown terrain channel '{channel}' for cover '{cover}'.");

            }

            _coverChannels[(int)TerrainCovers.Parse(cover)] = parsed;

        }

    }

    // Detail channel each land cover class is drawn with.
    public TerrainChannel CoverChannel(TerrainCover cover) => _coverChannels[(int)cover];

    public float3 ChannelColor(TerrainChannel channel) => channel switch {

        TerrainChannel.Lowland => _lowland,
        TerrainChannel.Dry => _dry,
        TerrainChannel.Highland => _highland,
        TerrainChannel.Beach => _beach,
        TerrainChannel.Rock => _rock,
        TerrainChannel.Snow => _snow,
        TerrainChannel.Mare => _mare,
        _ => _ejecta,

    };

    public float4 Surface(in TerrainSample sample, double3 direction, float slope) => Surface(sample, direction, slope, out _);

    // Ground albedo and roughness plus each channel's share of it; slope is 1 - cos(tilt). Every share is a smooth function of the sample, so no class border steps.
    public float4 Surface(in TerrainSample sample, double3 direction, float slope, out TerrainWeights weights) {

        if (_cratered) {

            var mare = sample.Moisture;
            var ejecta = sample.Feature * 0.55f;
            var rough = Step(0.12f, 0.35f, slope) * 0.5f;

            weights = TerrainWeights.Only(TerrainChannel.Highland);
            weights.Lerp(TerrainChannel.Mare, mare);
            weights.Lerp(TerrainChannel.Ejecta, ejecta);
            weights.Lerp(TerrainChannel.Rock, rough);

            var regolith = float3.Lerp(float3.Lerp(float3.Lerp(_highland, _mare, mare), _ejecta, ejecta), _rock, rough);

            return new float4(regolith, 0.95f);

        }

        // The shore's sand runs on under the sea: faces crossing the waterline otherwise blend the beach into grass along their dry side.
        if (sample.WaterLevel == 0 && sample.Water >= 0.5f) {

            weights = TerrainWeights.Only(TerrainChannel.Beach);

            return new float4(_beach, 0.92f);

        }

        var height = (float)sample.Height;
        var temperature = sample.Temperature;
        var wet = sample.Moisture - 0.006f * MathF.Max(temperature - 10, 0);
        var channel = _coverChannels[(int)sample.Cover];

        // The cover's channel, eased towards dry ground as rain fails and towards highland as it grows cold.
        var dry = Step(0.3f, 0.12f, wet);
        var highland = Step(3, -1, temperature) * (1 - dry * 0.5f);
        // Sand along the sea's own shore, ending where the ground climbs away from it: low ground inland is no beach.
        var beach = sample.WaterLevel == 0 && sample.Water < 0.5f ? Step(PlanetTerrain.BeachReach, 0.4f * PlanetTerrain.BeachReach, sample.ShoreDistance) * Step(4, 2, height) : 0;
        var steep = Math.Clamp(Step(0.09f, 0.34f, slope) + sample.Feature * 0.22f * Step(0.05f, 0.15f, slope), 0, 1);
        // A broad snowline and only the steepest slopes shed here: the shader breaks both up by slope, aspect and drift per pixel.
        var snow = Step(-1f, -7f, temperature) * (1 - Step(0.22f, 0.44f, slope));

        weights = TerrainWeights.Only(channel == TerrainChannel.Beach ? TerrainChannel.Lowland : channel);
        weights.Lerp(TerrainChannel.Dry, dry * (channel == TerrainChannel.Lowland ? 1 : 0.5f));
        weights.Lerp(TerrainChannel.Highland, highland);
        weights.Lerp(TerrainChannel.Beach, beach);
        weights.Lerp(TerrainChannel.Rock, steep);
        weights.Lerp(TerrainChannel.Snow, snow);

        var albedo = float3.Zero;

        for (var i = 0; i < TerrainWeights.Count; i++) {

            albedo += ChannelColor((TerrainChannel)i) * weights[i];

        }

        return new float4(albedo, 0.92f - 0.4f * snow);

    }

    private static TerrainChannel DefaultChannel(TerrainCover cover) => cover switch {

        TerrainCover.Ocean or TerrainCover.Water => TerrainChannel.Beach,
        TerrainCover.Snow => TerrainChannel.Snow,
        TerrainCover.Bare or TerrainCover.Sparse => TerrainChannel.Dry,
        TerrainCover.Urban or TerrainCover.Tundra or TerrainCover.Highland => TerrainChannel.Highland,
        TerrainCover.Mare => TerrainChannel.Mare,
        _ => TerrainChannel.Lowland,

    };

    private static float Step(float edge0, float edge1, float x) {

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);

        return t * t * (3 - 2 * t);

    }

    private static float3 Color(TerrainData data, string name, float3 fallback) {

        return data.Colors.TryGetValue(name, out var c) && c.Length >= 3 ? new float3((float)c[0], (float)c[1], (float)c[2]) : fallback;

    }

}
