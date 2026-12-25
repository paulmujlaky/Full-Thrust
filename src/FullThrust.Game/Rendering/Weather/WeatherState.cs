using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;

namespace FullThrust.Game.Rendering.Weather;

[InlineArray(Count)]
public struct StormSpots {

    public const int Count = 4;

    private float4 _element;

}

[InlineArray(Count)]
public struct WakeVectors {

    public const int Count = 96;

    private float4 _element;

}

[InlineArray(Count)]
public struct FlashVectors {

    public const int Count = 8;

    private float4 _element;

}

[InlineArray(FlashVectors.Count * LightningFlash.MaxKnots)]
public struct FlashKnotVectors {

    private float4 _element;

}

// What Shaders/weather_probe.comp finds round the eye; read back when its frame comes round again.
[StructLayout(LayoutKind.Sequential)]
public struct WeatherProbe {

    // Over the eye: x share of sky under cloud, y rain 0..1, z height of the cloud base in metres, w of the highest cloud.
    public float4 Overhead;

    // Within 25 km: x heaviest rain, y mean cloud, z strongest storm; w height of the ground.
    public float4 Nearby;

    // x temperature at the ground in Celsius, y relative humidity, z land share, w moisture of the climate.
    public float4 Air;

    // Winds on the turning body in m/s.
    public float4 LowWind;
    public float4 HighWind;

    // Where storms in view stand: xyz unit direction on the body, w strength.
    public StormSpots Storms;

}

// Mirrors WeatherBlock in Shaders/weather.glsl (std430).
[StructLayout(LayoutKind.Sequential)]
public struct WeatherState {

    public WeatherProbe Probe;

    // xyz wind at the ground in render-local axes, w gustiness 0..1.
    public float4 Wind;

    // x fog extinction per metre, y scale height, z humidity, w share of dust.
    public float4 Fog;

    // rgb tint of the fog, w share of precipitation that falls as snow.
    public float4 FogTint;

    // x wetness of the ground, y how full its puddles are, z fresh snow, w dust.
    public float4 Surface;

    // x seconds, wrapped; y flashes alight; z nodes of the wake; w weather seconds since the last frame.
    public float4 Clock;

    public float4 MoonDirection;
    public float4 MoonIlluminance;

    // xyz render-local centre, w radius, negative when a new path starts.
    public WakeVectors Wake;

    // The ice left along it: x radius, y extinction per metre in the middle, 0 for none, z metres along the way, w of the first 1 if any path has ice.
    public WakeVectors Trail;

    // x brightness, y how far the leader has grown, z metres the glow spreads, w stroke and seed.
    public FlashVectors FlashState;

    // rgb light, w knots of the channel.
    public FlashVectors FlashColor;

    // xyz render-local centre, w radius past which the flash lights nothing.
    public FlashVectors FlashBounds;

    // xyz render-local, w progress; a fork's first knot holds -(progress + 1).
    public FlashKnotVectors FlashKnots;

}
