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

    private readonly TerrainWeights[] _kinds = new TerrainWeights[GroundShares.Count];
    private readonly float3[] _kindColors = new float3[GroundShares.Count];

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

        for (var k = 0; k < GroundShares.Count; k++) {

            _kinds[k] = Mix((GroundKind)k);
            _kindColors[k] = Blend(_kinds[k]);

        }

        // Woods are seen as crowns, whatever lies under them.
        if (data.CanopyAlbedo.Length >= 3) {

            _kindColors[(int)GroundKind.Forest] = new float3((float)data.CanopyAlbedo[0], (float)data.CanopyAlbedo[1], (float)data.CanopyAlbedo[2]);

        }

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

    // How much of each channel a kind of measured ground shows.
    private static TerrainWeights Mix(GroundKind kind) {

        var weights = TerrainWeights.Only(kind == GroundKind.Snow ? TerrainChannel.Snow : TerrainChannel.Lowland);

        if (kind is GroundKind.Shrub or GroundKind.Crop or GroundKind.Bare) {

            weights.Lerp(TerrainChannel.Dry, kind == GroundKind.Bare ? 1 : kind == GroundKind.Shrub ? 0.5f : 0.15f);

        }

        if (kind is GroundKind.Bare or GroundKind.Wetland or GroundKind.Tundra) {

            weights.Lerp(TerrainChannel.Highland, kind == GroundKind.Tundra ? 0.55f : 0.2f);

        }

        return weights;

    }

    private float3 Blend(in TerrainWeights weights) {

        var albedo = float3.Zero;

        for (var i = 0; i < TerrainWeights.Count; i++) {

            albedo += ChannelColor((TerrainChannel)i) * weights[i];

        }

        return albedo;

    }

    // How the ground's own colour differs from what its covers average to, kept to what the materials bear.
    public float3 Tone(float3 seen, in GroundShares region) {

        var usual = float3.Zero;

        for (var k = 0; k < GroundShares.Count; k++) {

            usual += _kindColors[k] * region[k];

        }

        var weight = new float3(0.2126f, 0.7152f, 0.0722f);
        var bright = (float3.Dot(seen, weight) + 0.004f) / (float3.Dot(usual, weight) + 0.004f);

        // The materials have colours of their own, so only part of the hue is taken over.
        float Hue(float a, float b) => MathF.Pow((a + 0.004f) / ((b + 0.004f) * bright), 0.85f);

        var hue = new float3(Hue(seen.X, usual.X), Hue(seen.Y, usual.Y), Hue(seen.Z, usual.Z));

        // Haze and snow in the pictures lean to purple, which no ground does.
        hue.Y = Math.Max(hue.Y, 0.5f * (hue.X + hue.Z));

        // Growth is darker seen whole than its leaves are, and the materials stand for leaves.
        var strength = MathF.Pow(bright, 0.6f);

        float Part(float h) => Math.Clamp(h * strength, 1 / ToneReach, ToneReach);

        return new float3(Part(hue.X), Part(hue.Y), Part(hue.Z));

    }

    // Furthest a tone departs from one.
    public const float ToneReach = 2.8f;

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

        // The shore's sand runs on under the sea, or a lagoon's mud, which goes by Highland: faces crossing the waterline otherwise blend the beach into grass along their dry side.
        if (sample.WaterLevel == 0 && sample.Water >= 0.5f) {

            weights = TerrainWeights.Only(TerrainChannel.Beach);
            weights.Lerp(TerrainChannel.Highland, sample.Shelter);

            return new float4(Blend(weights) * sample.Tone, 0.92f);

        }

        weights = new TerrainWeights();

        var known = 0f;

        for (var k = 0; k < GroundShares.Count; k++) {

            var share = sample.Shares[k];

            if (share <= 0) {

                continue;

            }

            known += share;

            for (var i = 0; i < TerrainWeights.Count; i++) {

                weights[i] += _kinds[k][i] * share;

            }

        }

        if (known < 0.01f) {

            weights = TerrainWeights.Only(_coverChannels[(int)sample.Cover] == TerrainChannel.Beach ? TerrainChannel.Lowland : _coverChannels[(int)sample.Cover]);

        }

        var temperature = sample.Temperature;

        // Above the last meadows only stones and moss are left.
        weights.Lerp(TerrainChannel.Highland, Step(2, -3, temperature) * 0.8f * (1 - weights[(int)TerrainChannel.Snow]));

        // Woods keep the winter's snow longest, in the shade under them.
        weights.Lerp(TerrainChannel.Snow, sample.Water >= 0.5f ? 0 : float.Lerp(Step(3, -1, temperature), Step(4.5f, 1.5f, temperature), sample.Canopy) * (1 - Step(0.2f, 0.36f, slope)));

        // Sand along the sea's own shore, ending where the ground climbs away from it.
        weights.Lerp(TerrainChannel.Beach, sample.WaterLevel == 0 && sample.Water < 0.5f ? sample.Sand * Step(PlanetTerrain.BeachReach, 0.5f * PlanetTerrain.BeachReach, sample.ShoreDistance) * Step(7, 4, (float)sample.Height) * Step(0.05f, 0.02f, slope) : 0);

        // Bare flats hardly above the sea are washed sand and salt rather than soil.
        weights.Lerp(TerrainChannel.Beach, sample.WaterLevel == 0 ? weights[(int)TerrainChannel.Dry] * 0.8f * Step(6, 3.5f, (float)sample.Height) * Step(-20, -5, (float)sample.Height) : 0);

        // Soil slides off slopes past some thirty degrees; grass and woods hold on longest.
        var hold = 0.05f * (weights[(int)TerrainChannel.Lowland] + sample.Canopy);
        var steep = Step(0.1f + hold, 0.24f + hold, slope);

        weights.Lerp(TerrainChannel.Rock, steep);

        // Over the soil and rock laid since, on high ground that is not too steep for it.
        weights.Lerp(TerrainChannel.Snow, Step(-5f, -10f, temperature) * (1 - Step(0.18f, 0.34f, slope)));

        return new float4(Blend(weights) * sample.Tone, 0.92f - 0.4f * weights[(int)TerrainChannel.Snow]);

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
