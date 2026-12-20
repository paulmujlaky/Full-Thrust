using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;

namespace FullThrust.Game.Rendering.Weather;

[InlineArray(StormWeatherModel.CycloneCount)]
public struct CycloneVectors {

    private float4 _element;

}

[InlineArray(StormWeatherModel.ConvectiveCount)]
public struct ConvectiveVectors {

    private float4 _element;

}

[InlineArray(LightningModel.MaxBolts)]
public struct LightningVectors {

    private float4 _element;

}

[InlineArray(LightningModel.MaxBolts * LightningModel.ChannelKnots)]
public struct LightningKnotVectors {

    private float4 _element;

}

// Mirrors MapKey in Shaders/weather_grid.comp (std430).
[StructLayout(LayoutKind.Sequential)]
public struct WeatherKey {

    // x phase A seconds, y phase B seconds, z blend weight of A, w cycle length.
    public float4 Flow;

    // Noise evolution phases in [0, 1): synoptic, mesoscale, cells, steering.
    public float4 Evolve;

    // x ring layer, y first row, z rows written, w 0 for WeatherMap or 1 for StormMap.
    public float4 Build;

    // xyz unit centre in weather frame, w angular radius.
    public CycloneVectors Cyclones;

    // x strength, y hemisphere, z seed, w 1 if tropical.
    public CycloneVectors CycloneInfo;

    // xyz unit centre in weather frame, w core angular radius.
    public ConvectiveVectors CellCenters;

    // x anvil angular radius, y intensity, z maturity, w shelf strength.
    public ConvectiveVectors CellParams;

    // xyz upper-level shear unit vector in weather frame, w archetype + seed hash.
    public ConvectiveVectors CellShear;

}

// Mirrors WeatherBlock in Shaders/weather.glsl (std430).
[StructLayout(LayoutKind.Sequential)]
public struct WeatherState {

    // Written by weather_probe.comp: cover, cumuliform, depth, precipitation.
    public float4 Local;

    // Written by weather_probe.comp: nearby max precip, nearby mean cover, cloud base m, cloud top m.
    public float4 Nearby;

    // Written by weather_probe.comp: anvil canopy, storm core, shelf/scud, electrical charge.
    public float4 LocalStorm;

    // Written by weather_probe.comp: base lift m, temperature C, moisture, dust potential.
    public float4 LocalClimate;

    // xyz surface wind (render-local m/s), w gustiness.
    public float4 Wind;

    // xyz upper-tropospheric shear direction (weather frame), w shear speed (m/s).
    public float4 UpperWind;

    // x fog extinction (1/m), y scale height (m), z humidity (0..1), w dust fraction (0..1).
    public float4 Fog;

    // rgb biome fog/dust/blizzard tint, w snow fraction (0..1).
    public float4 FogTint;

    // x ground wetness, y puddle fill, z dynamic snow cover, w dust film.
    public float4 Surface;

    // Preset region in weather frame: xyz unit centre, w angular radius.
    public float4 Region;

    // Region cloud overrides: cover, depth, cumuliform, cirrus.
    public float4 RegionWeather;

    // Region storm overrides: anvil, stormCore, shelf, precipitation.
    public float4 RegionStorm;

    // x override strength, y planet radius, z archetype id, w region storm seed.
    public float4 RegionExtra;

    // x keyframe depth coord, y wrapped time seconds, z puddle scale, w active bolt count.
    public float4 Keyframe;

    public float4 ShapeDrift;
    public float4 DetailDrift;

    public float4 MoonDirection;
    public float4 MoonIlluminance;

    // Compacted flashes, then each one's channel: x brightness 0..1, y leader progress, z glow radius m, w stroke + seed fraction.
    public LightningVectors LightningState;

    // rgb HDR tint * intensity, w channel knot count.
    public LightningVectors LightningColor;

    // xyz render-local centre, w radius past which a flash lights nothing.
    public LightningVectors LightningBounds;

    // xyz render-local knot, w progress; a branch's first knot stores -(progress + 1).
    public LightningKnotVectors LightningKnots;

}
