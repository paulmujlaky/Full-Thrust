using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;

namespace FullThrust.Game.Rendering.Weather;

[InlineArray(WeatherModel.Count)]
public struct CycloneVectors {

    private float4 _element;

}

// Mirrors WeatherBlock in Shaders/weather.glsl (std430). The first two vectors come from weather_local.comp; the CPU writes the rest.
[StructLayout(LayoutKind.Sequential)]
public struct WeatherState {

    // Around the camera: cover, cumuliform share, depth and precipitation.
    public float4 Local;

    // x heaviest precipitation within about 25 km, y mean cover there, z cloud base and w cloud top in metres above the surface.
    public float4 Nearby;

    // xyz surface wind at the camera in render-local metres per second, w gustiness.
    public float4 Wind;

    // x fog extinction per metre at the surface, y its scale height in metres, z boundary-layer humidity, w ground wetness.
    public float4 Fog;

    // xyz render-local position of the current flash, w its brightness from 0 to 1.
    public float4 Lightning;

    // The preset's region in the weather frame: xyz unit centre, w angular radius.
    public float4 Region;

    // What the region holds: cover, depth, cumuliform share, cirrus.
    public float4 RegionWeather;

    // x how strongly the region overrides the climate, y the planet radius, z how strongly the usual local cumulus fill it under the climate preset, w unused.
    public float4 RegionExtra;

    // Advection cycle: x seconds into phase A, y into phase B, z weight of A, w the cycle length.
    public float4 Flow;

    // Offsets in [0, 1) that move the climate noise through itself, so systems form and decay: synoptic, mesoscale, cells, steering.
    public float4 Evolve;

    // Weather map rows updated this frame: x first, y count.
    public float4 Slice;

    // Offsets in [0, 1) of the cloud billow and wisp noise, carried downwind with the surface flow at the camera.
    public float4 ShapeDrift;
    public float4 DetailDrift;

    // xyz render-local direction to the moon, w the cosine of its angular radius.
    public float4 MoonDirection;

    // rgb moonlight at the top of the atmosphere in lux.
    public float4 MoonIlluminance;

    // xyz unit centre in the weather frame, w angular radius.
    public CycloneVectors Cyclones;

    // x strength, y hemisphere, z seed, w 1 for a tropical storm.
    public CycloneVectors CycloneInfo;

}
