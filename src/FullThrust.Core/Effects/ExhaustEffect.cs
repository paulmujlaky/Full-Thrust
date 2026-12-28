using System.Text.Json;
using System.Text.Json.Serialization;
using Brutal.Numerics;

namespace FullThrust.Core.Effects;

public enum ExhaustLayerScope {

    Engine,
    Cluster,
    Impingement,

}

public enum ExhaustLayerKind {

    Core,
    Diamonds,
    Sheath,
    Soot,
    VacuumFan,
    Transient,

}

// Piecewise-linear response curve for Waterfall-style controllers: sorted [input, value] pairs.
public sealed class FloatCurve {

    private float[] _keys = [0.0f, 1.0f];
    private float[] _values = [1.0f, 1.0f];

    public FloatCurve() { }

    public FloatCurve(params (float Key, float Value)[] points) {

        SetPoints(points);

    }

    public int Count => _keys.Length;

    public float Evaluate(float x) {

        var count = _keys.Length;

        if (count == 0) {

            return 1.0f;

        }

        if (x <= _keys[0]) {

            return _values[0];

        }

        var last = count - 1;

        if (x >= _keys[last]) {

            return _values[last];

        }

        for (var i = 0; i < last; i++) {

            var k0 = _keys[i];
            var k1 = _keys[i + 1];

            if (x <= k1) {

                var span = k1 - k0;
                var t = span > 1e-6f ? (x - k0) / span : 0.0f;

                return _values[i] + (_values[i + 1] - _values[i]) * t;

            }

        }

        return _values[last];

    }

    public void SetPoints(ReadOnlySpan<(float Key, float Value)> points) {

        if (points.Length == 0) {

            _keys = [0.0f];
            _values = [1.0f];

            return;

        }

        _keys = new float[points.Length];
        _values = new float[points.Length];

        for (var i = 0; i < points.Length; i++) {

            _keys[i] = points[i].Key;
            _values[i] = points[i].Value;

        }

    }

    public static FloatCurve Parse(double[][]? raw, float fallback = 1.0f) {

        var curve = new FloatCurve();

        if (raw is null || raw.Length == 0) {

            curve.SetPoints([(0.0f, fallback)]);

            return curve;

        }

        var points = new (float Key, float Value)[raw.Length];

        for (var i = 0; i < raw.Length; i++) {

            if (raw[i].Length != 2) {

                throw new InvalidDataException("Each curve point must have two numbers: [input, value].");

            }

            points[i] = ((float)raw[i][0], (float)raw[i][1]);

        }

        Array.Sort(points, static (a, b) => a.Key.CompareTo(b.Key));
        curve.SetPoints(points);

        return curve;

    }

}

// One composable Waterfall-style plume layer evaluated volumetrically inside an engine or cluster raymarch.
public sealed class ExhaustLayerData {

    public string Name { get; set; } = "";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ExhaustLayerScope Scope { get; set; } = ExhaustLayerScope.Cluster;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ExhaustLayerKind Kind { get; set; } = ExhaustLayerKind.Core;

    // Linear RGB colours along the jet: bright hot core, radial outer edge, and cooler tail.
    public double[] InnerColor { get; set; } = [1.0, 0.85, 0.72];

    public double[] OuterColor { get; set; } = [1.0, 0.52, 0.22];

    public double[] TailColor { get; set; } = [0.9, 0.30, 0.08];

    // Scattered soot / particle albedo (used when Extinction > 0).
    public double[] Albedo { get; set; } = [0.28, 0.26, 0.24];

    // Relative emission brightness against a nominal reference plume.
    public double Intensity { get; set; } = 1.0;

    // Optical extinction per metre at unit radius (0 for optically thin plasma like Methalox/Hydrolox, > 0 for RP-1 soot).
    public double Extinction { get; set; }

    // Geometry multipliers relative to the engine or cluster's physical scale.
    public double LengthScale { get; set; } = 1.0;

    public double RadiusScale { get; set; } = 1.0;

    public double SpreadScale { get; set; } = 1.0;

    // Axial fade exponent, radial sharpness exponent, and shell hollowness (0 solid core .. 1 outer shear/barrel shell).
    public double AxialFalloff { get; set; } = 1.4;

    public double RadialPower { get; set; } = 2.0;

    public double Hollowness { get; set; }

    // Shock-diamond sharpness and maximum visible diamond cells (used by Diamonds and Core layers).
    public double DiamondSharpness { get; set; } = 2.4;

    public double DiamondCount { get; set; } = 6.0;

    // Turbulent eddy modulation along the flow.
    public double NoiseAmplitude { get; set; } = 0.25;

    public double NoiseFrequency { get; set; } = 1.0;

    public double ScrollSpeed { get; set; } = 14.0;

    // Fraction of the layer's length where mixing turbulence ramps in.
    public double TurbulenceStart { get; set; } = 0.12;

    // Fraction of the layer's length over which it comes up to its brightness, as behind a film-cooled nozzle.
    public double Onset { get; set; }

    // Waterfall-style controller curves: [input, multiplier].
    public double[][]? ThrottleIntensity { get; set; }

    public double[][]? ThrottleLength { get; set; }

    // Keyed by normalized atmospheric thinning: 0 at sea level to 1 in deep vacuum.
    public double[][]? AtmosphereIntensity { get; set; }

    public double[][]? AtmosphereSpread { get; set; }

    public double[][]? AtmosphereLength { get; set; }

    // Keyed by vehicle freestream Mach number (0..8).
    public double[][]? MachStretch { get; set; }

    // Keyed by ignition transient progress (0..1) for startup flashes/flares.
    public double[][]? IgnitionEnvelope { get; set; }

    // The same for the way it dies after cutoff, from 0 to 1 over the shutdown.
    public double[][]? ShutdownEnvelope { get; set; }

}

public sealed class ExhaustLayerDefinition {

    public required string Name { get; init; }

    public required ExhaustLayerScope Scope { get; init; }

    public required ExhaustLayerKind Kind { get; init; }

    public required float3 InnerColor { get; init; }

    public required float3 OuterColor { get; init; }

    public required float3 TailColor { get; init; }

    public required float3 Albedo { get; init; }

    public required float Intensity { get; init; }

    public required float Extinction { get; init; }

    public required float LengthScale { get; init; }

    public required float RadiusScale { get; init; }

    public required float SpreadScale { get; init; }

    public required float AxialFalloff { get; init; }

    public required float RadialPower { get; init; }

    public required float Hollowness { get; init; }

    public required float DiamondSharpness { get; init; }

    public required float DiamondCount { get; init; }

    public required float NoiseAmplitude { get; init; }

    public required float NoiseFrequency { get; init; }

    public required float ScrollSpeed { get; init; }

    public required float TurbulenceStart { get; init; }

    public required float Onset { get; init; }

    public required FloatCurve ThrottleIntensity { get; init; }

    public required FloatCurve ThrottleLength { get; init; }

    public required FloatCurve AtmosphereIntensity { get; init; }

    public required FloatCurve AtmosphereSpread { get; init; }

    public required FloatCurve AtmosphereLength { get; init; }

    public required FloatCurve MachStretch { get; init; }

    public required FloatCurve IgnitionEnvelope { get; init; }

    public bool HasIgnitionEnvelope { get; init; }

    public required FloatCurve ShutdownEnvelope { get; init; }

    public bool HasShutdownEnvelope { get; init; }

}

// What shows inside a burning nozzle: linear RGB, 1 being as bright as a plume at its brightest.
public sealed class NozzleGlowData {

    // Fire seen through the throat, and the gas in the bell.
    public double[] Throat { get; set; } = [1.0, 0.8, 0.6];

    public double[] Gas { get; set; } = [0.4, 0.3, 0.2];

}

public readonly record struct NozzleGlow(float3 Throat, float3 Gas);

public sealed class ExhaustEffectData {

    public string Id { get; set; } = "";

    public string Description { get; set; } = "";

    // Dynamic point-light tint and relative power cast onto the rocket, pad, and launch smoke.
    public double[] LightColor { get; set; } = [1.0, 0.72, 0.45];

    public double LightPower { get; set; } = 1.0;

    // How much dark exhaust soot tints ground steam/smoke (0 clean methalox/hydrolox .. 1 heavy RP-1).
    public double SmokeSoot { get; set; }

    // How much white smoke it leaves standing in the air behind it, 0 to 1.
    public double SmokeTrail { get; set; }

    // Visible length of a lone engine's plume in its exit radii, at sea level and in vacuum; it grows with the number lit.
    public double LengthSeaLevel { get; set; } = 42.0;

    public double LengthVacuum { get; set; } = 72.0;

    // Duration in seconds of startup transient effects (TEA-TEB flash, ignition flare).
    public double IgnitionDuration { get; set; } = 1.2;

    // Seconds that what is left in the chamber goes on burning after cutoff.
    public double ShutdownDuration { get; set; } = 1.0;

    public NozzleGlowData Nozzle { get; set; } = new();

    // How much of its gas shows in the sun high up, next to a sooty exhaust's.
    public double FanIce { get; set; } = 1;

    // Whether spare fuel makes it burn orange.
    public bool Sooty { get; set; }

    public List<ExhaustLayerData> Layers { get; set; } = [];

}

public sealed class ExhaustEffectDefinition {

    public required string Id { get; init; }

    public required string Description { get; init; }

    public required float3 LightColor { get; init; }

    public required float LightPower { get; init; }

    public required float SmokeSoot { get; init; }

    public required float SmokeTrail { get; init; }

    public required float LengthSeaLevel { get; init; }

    public required float LengthVacuum { get; init; }

    public required float IgnitionDuration { get; init; }

    public required float ShutdownDuration { get; init; }

    public required NozzleGlow Nozzle { get; init; }

    public bool Sooty { get; init; }

    public required float FanIce { get; init; }

    public required ExhaustLayerDefinition[] Layers { get; init; }

}

public sealed class ExhaustEffectCatalog {

    private static readonly JsonSerializerOptions Options = new() {

        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,

    };

    private readonly Dictionary<string, ExhaustEffectDefinition> _effects = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ExhaustEffectDefinition> _ordered = [];

    public IReadOnlyList<ExhaustEffectDefinition> Effects => _ordered;

    public static ExhaustEffectCatalog Parse(string json) {

        var catalog = new ExhaustEffectCatalog();
        var raw = JsonSerializer.Deserialize<List<ExhaustEffectData>>(json, Options) ?? [];

        foreach (var item in raw) {

            if (string.IsNullOrWhiteSpace(item.Id)) {

                throw new InvalidDataException("An exhaust effect template has no id.");

            }

            if (item.Layers.Count == 0) {

                throw new InvalidDataException($"Exhaust effect '{item.Id}' must define at least one layer.");

            }

            var layers = new ExhaustLayerDefinition[item.Layers.Count];

            for (var i = 0; i < item.Layers.Count; i++) {

                var layer = item.Layers[i];

                if (string.IsNullOrWhiteSpace(layer.Name)) {

                    throw new InvalidDataException($"Exhaust effect '{item.Id}' has a layer with no name.");

                }

                layers[i] = new ExhaustLayerDefinition {

                    Name = layer.Name,
                    Scope = layer.Scope,
                    Kind = layer.Kind,
                    InnerColor = Color(layer.InnerColor, $"{item.Id}.{layer.Name}.innerColor"),
                    OuterColor = Color(layer.OuterColor, $"{item.Id}.{layer.Name}.outerColor"),
                    TailColor = Color(layer.TailColor, $"{item.Id}.{layer.Name}.tailColor"),
                    Albedo = Color(layer.Albedo, $"{item.Id}.{layer.Name}.albedo"),
                    Intensity = (float)layer.Intensity,
                    Extinction = (float)Math.Max(layer.Extinction, 0.0),
                    LengthScale = (float)Math.Max(layer.LengthScale, 0.05),
                    RadiusScale = (float)Math.Max(layer.RadiusScale, 0.05),
                    SpreadScale = (float)Math.Max(layer.SpreadScale, 0.0),
                    AxialFalloff = (float)Math.Max(layer.AxialFalloff, 0.1),
                    RadialPower = (float)Math.Max(layer.RadialPower, 0.5),
                    Hollowness = (float)Math.Clamp(layer.Hollowness, 0.0, 1.0),
                    DiamondSharpness = (float)Math.Max(layer.DiamondSharpness, 0.1),
                    DiamondCount = (float)Math.Max(layer.DiamondCount, 0.0),
                    NoiseAmplitude = (float)Math.Clamp(layer.NoiseAmplitude, 0.0, 2.0),
                    NoiseFrequency = (float)Math.Max(layer.NoiseFrequency, 0.05),
                    ScrollSpeed = (float)layer.ScrollSpeed,
                    TurbulenceStart = (float)Math.Clamp(layer.TurbulenceStart, 0.0, 1.0),
                    Onset = (float)Math.Clamp(layer.Onset, 0.0, 1.0),
                    ThrottleIntensity = FloatCurve.Parse(layer.ThrottleIntensity, 1.0f),
                    ThrottleLength = FloatCurve.Parse(layer.ThrottleLength, 1.0f),
                    AtmosphereIntensity = FloatCurve.Parse(layer.AtmosphereIntensity, 1.0f),
                    AtmosphereSpread = FloatCurve.Parse(layer.AtmosphereSpread, 1.0f),
                    AtmosphereLength = FloatCurve.Parse(layer.AtmosphereLength, 1.0f),
                    MachStretch = FloatCurve.Parse(layer.MachStretch, 1.0f),
                    IgnitionEnvelope = FloatCurve.Parse(layer.IgnitionEnvelope, 1.0f),
                    HasIgnitionEnvelope = layer.IgnitionEnvelope is { Length: > 0 },
                    ShutdownEnvelope = FloatCurve.Parse(layer.ShutdownEnvelope, 1.0f),
                    HasShutdownEnvelope = layer.ShutdownEnvelope is { Length: > 0 },

                };

            }

            var effect = new ExhaustEffectDefinition {

                Id = item.Id,
                Description = item.Description,
                LightColor = Color(item.LightColor, $"{item.Id}.lightColor"),
                LightPower = (float)Math.Max(item.LightPower, 0.0),
                SmokeSoot = (float)Math.Clamp(item.SmokeSoot, 0.0, 1.0),
                SmokeTrail = (float)Math.Clamp(item.SmokeTrail, 0.0, 1.0),
                LengthSeaLevel = (float)Math.Max(item.LengthSeaLevel, 2.0),
                LengthVacuum = (float)Math.Max(item.LengthVacuum, 2.0),
                IgnitionDuration = (float)Math.Max(item.IgnitionDuration, 0.1),
                ShutdownDuration = (float)Math.Max(item.ShutdownDuration, 0.1),
                Nozzle = new NozzleGlow(Color(item.Nozzle.Throat, $"{item.Id}.nozzle.throat"), Color(item.Nozzle.Gas, $"{item.Id}.nozzle.gas")),
                Sooty = item.Sooty,
                FanIce = (float)Math.Max(item.FanIce, 0.0),
                Layers = layers,

            };

            if (!catalog._effects.TryAdd(effect.Id, effect)) {

                throw new InvalidDataException($"Exhaust effect '{effect.Id}' is defined twice.");

            }

            catalog._ordered.Add(effect);

        }

        return catalog;

    }

    public static ExhaustEffectCatalog LoadFile(string path) => Parse(File.ReadAllText(path));

    public ExhaustEffectDefinition Find(string id) => _effects.TryGetValue(id, out var effect)
        ? effect
        : throw new InvalidDataException($"No exhaust effect '{id}'; known: {string.Join(", ", _effects.Keys)}.");

    public ExhaustEffectDefinition? TryFind(string id) => _effects.TryGetValue(id, out var effect) ? effect : null;

    private static float3 Color(double[] values, string name) {

        return values is [var r, var g, var b]
            ? new float3((float)r, (float)g, (float)b)
            : throw new InvalidDataException($"Exhaust effect '{name}' needs three RGB components.");

    }

}
