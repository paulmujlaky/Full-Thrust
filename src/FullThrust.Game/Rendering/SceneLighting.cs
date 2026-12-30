using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Rendering;
using FullThrust.Core.Space;
using FullThrust.Game.Rendering.Lighting;

namespace FullThrust.Game.Rendering;

// Physical light levels for the frame: lux for the sun, with a hemisphere ambient standing in for sky and planetshine.
public sealed class SceneLighting {

    // Rough clear-sky irradiance on a horizontal surface with the sun high, as a fraction of direct sun.
    private const double SkyFraction = 0.18;

    private const double PlanetAlbedo = 0.3;

    // Starlight and airglow on the dark side; auto exposure brings it up to a readable level.
    public const double MinimumAmbientLux = 0.5;

    private static readonly double3 SkyTint = new(0.45, 0.62, 1.0);

    private static readonly double3 NightTint = new(0.6, 0.7, 1.0);

    // Fraction of sunlight refracted through a planet's limb into its umbra, reddened on the way; what lights a moon in totality.
    private static readonly float3 UmbraGlow = new(1.2e-3f, 3e-4f, 6e-5f);

    // Each re-pick of the anchor shifts shadow texels once, so it happens only this far from the last.
    private const double ShadowAnchorReach = 20000;

    // Geometric albedo: what a body returns at full phase against a white disc of its size. Rock like the Moon's, or cloud and sea.
    private const double AirlessAlbedo = 0.12;
    private const double AtmosphereAlbedo = 0.37;

    // Moonlight is sunlight reddened a little by the regolith.
    private static readonly float3 RegolithTint = new(1.0f, 0.94f, 0.86f);

    // Starlight, airglow and the skyglow of distant towns on a moonless night, in lux.
    private static readonly float3 NightSkyLight = new(0.0028f, 0.0030f, 0.0032f);

    // The shadow maps follow the moon once the sun is this far below the horizon, the moon above it and bright enough to cast shadows.
    private static readonly double MoonKeySunHeight = Math.Sin(-4 * Math.PI / 180);
    private static readonly double MoonKeyMoonHeight = Math.Sin(2 * Math.PI / 180);
    private const double MoonKeyMinimumLux = 0.004;

    private int _anchorBody = -1;
    private double3 _anchor;

    private readonly float4[] _occluders = new float4[OccluderVectors.MaxOccluders];
    private readonly float4[] _occluderGlow = new float4[OccluderVectors.MaxOccluders];

    public float Ev100 { get; set; } = 15.0f;

    // Degrees of azimuth from north and elevation above the camera's local horizon; for inspecting lighting.
    public float2? SunAzimuthElevation { get; set; }

    // Towards the sun, in place of where it stands at this time.
    public double3? SunOverride { get; set; }

    // In a lit hall, in place of all the sky's: what a lamp as good as the sun gives from which side, and the light off the ceiling and the floor.
    public (float3 Direction, float3 Key, float3 Above, float3 Below)? Indoors { get; set; }

    // xyz centre relative to the camera, w radius, for the bodies nearest the camera.
    public ReadOnlySpan<float4> Occluders => _occluders;

    // Sunlight each occluder leaks into its umbra: reddened through an atmosphere, none without.
    public ReadOnlySpan<float4> OccluderGlow => _occluderGlow;

    public float3 SunDirection { get; private set; } = float3.UnitY;

    public float3 SunIlluminance { get; private set; }

    public float SunCosAngularRadius { get; private set; } = 1;

    public float3 AmbientUp { get; private set; } = float3.UnitY;

    public float3 SkyIrradiance { get; private set; }

    public float3 GroundIrradiance { get; private set; }

    // A point fixed to the ground below, relative to the camera; shadow maps snap their texels to it so shadows do not crawl as the body turns.
    public float3 ShadowAnchor { get; private set; }

    // The body below, which kept shadow maps stand on.
    public GroundFrame Ground { get; private set; }

    // The brightest moon or planet in the sky: direction from the camera, light above the atmosphere for its phase, and angular radius.
    public float3 MoonDirection { get; private set; } = float3.UnitY;

    public float3 MoonIlluminance { get; private set; }

    public float MoonAngularRadius { get; private set; }

    // Whether the shadow maps follow the moon rather than the sun.
    public bool MoonIsKey { get; private set; }

    public float3 KeyDirection => MoonIsKey ? MoonDirection : SunDirection;

    public float KeyAngularRadius => MoonIsKey ? MoonAngularRadius : MathF.Acos(SunCosAngularRadius);

    // Starlight, airglow and skyglow in lux, the same the whole night side over: on a surface facing up, and facing down.
    public float3 NightSkyUp { get; private set; }

    public float3 NightSkyDown { get; private set; }

    public float CameraAltitude { get; private set; }

    public float Exposure => 1.0f / (1.2f * MathF.Pow(2.0f, Ev100));

    public PointLights SiteLights { get; } = new();

    public void Update(CelestialSystem system, double universalTime, double3 camera) {

        var sun = system.Sun;
        var direction = SunOverride ?? sun.DirectionAt(universalTime);

        var body = system.DominantBodyAt(camera, universalTime);
        var offset = camera - system.StateAt(body.Index, universalTime).Position;

        Ground = new GroundFrame(body.Index, body.RotationAt(universalTime), camera - offset, camera);

        UpdateOccluders(system, universalTime, camera);
        UpdateShadowAnchor(body, universalTime, offset);

        var distance = Math.Max(offset.Length(), body.Radius);
        var up = offset / Math.Max(offset.Length(), 1e-9);

        if (SunAzimuthElevation is { } azel) {

            direction = LocalDirection(up, azel);

        }

        SunDirection = SpaceMath.ToFloat(double3.Normalize(direction));
        SunIlluminance = sun.Color * (float)sun.Illuminance;
        SunCosAngularRadius = (float)Math.Cos(sun.AngularRadius);

        var sunHeight = double3.Dot(up, direction);

        AmbientUp = SpaceMath.ToFloat(up);

        var sky = double3.Zero;

        if (body.AtmosphereModel is { } atmosphere) {

            var altitude = distance - body.Radius;
            var density = altitude < atmosphere.Height ? body.SampleAtmosphere(altitude).Pressure / atmosphere.SurfacePressure : 0;
            var day = SmoothStep(-0.12, 0.25, sunHeight);

            sky = SkyTint * (sun.Illuminance * SkyFraction * density * day);

        }

        // Light reflected off the day side of the body below, falling off with its apparent size.
        var view = body.Radius / distance;
        var planetshine = PlanetAlbedo * sun.Illuminance * Math.Max(0, sunHeight * 0.5 + 0.25) * view * view;
        var ground = new double3(planetshine) + sky * PlanetAlbedo;
        var floor = NightTint * MinimumAmbientLux;

        SkyIrradiance = SpaceMath.ToFloat(sky + floor);
        GroundIrradiance = SpaceMath.ToFloat(ground + floor * 0.5);

        UpdateMoon(system, universalTime, camera, body, up, double3.Normalize(direction));

        var moonHeight = double3.Dot(up, SpaceMath.ToDouble(MoonDirection));

        CameraAltitude = (float)Math.Max(distance - body.Radius, 0);

        // Shaders light the moonlit air and ground at each point by where the moon stands there; what is left is the same the whole night side over.
        var night = body.AtmosphereModel is not null ? NightSkyLight : float3.Zero;

        NightSkyUp = night;
        NightSkyDown = night * (float)PlanetAlbedo;
        MoonIsKey = sunHeight < MoonKeySunHeight && moonHeight > MoonKeyMoonHeight && MoonIlluminance.Y > MoonKeyMinimumLux;

        if (Indoors is { } hall) {

            (SunDirection, SunIlluminance, SkyIrradiance, GroundIrradiance) = (float3.Normalize(hall.Direction), hall.Key, hall.Above, hall.Below);
            (MoonIlluminance, MoonIsKey, NightSkyUp, NightSkyDown, AmbientUp) = (float3.Zero, false, float3.Zero, float3.Zero, float3.UnitY);

        }

    }

    // The brightest body the sun lights in this sky, other than the one below: the Moon from Earth, the Earth from the Moon. Its phase follows the lunar law (Allen 1973).
    private void UpdateMoon(CelestialSystem system, double universalTime, double3 camera, CelestialBody below, double3 up, double3 sunDirection) {

        var brightest = 0.0;

        MoonIlluminance = float3.Zero;

        foreach (var body in system.Bodies) {

            if (body.Index == below.Index) {

                continue;

            }

            var offset = system.StateAt(body.Index, universalTime).Position - camera;
            var distance = offset.Length();

            if (distance <= body.Radius * 1.01) {

                continue;

            }

            var toBody = offset / distance;
            var ratio = body.Radius / distance;
            var lux = ReflectedLux(system.Sun.Illuminance, body.HasAtmosphere ? AtmosphereAlbedo : AirlessAlbedo, ratio, sunDirection, toBody);

            if (lux <= brightest) {

                continue;

            }

            brightest = lux;
            MoonDirection = SpaceMath.ToFloat(toBody);
            MoonAngularRadius = (float)Math.Asin(ratio);
            MoonIlluminance = system.Sun.Color * (body.HasAtmosphere ? float3.One : RegolithTint) * (float)lux;

        }

    }

    // Sunlight a sphere of this geometric albedo and angular size sends towards the viewer at its phase.
    private static double ReflectedLux(double sunLux, double albedo, double ratio, double3 sunDirection, double3 toBody) {

        var phase = Math.Acos(Math.Clamp(double3.Dot(sunDirection, -toBody), -1, 1)) * 180 / Math.PI;

        return sunLux * albedo * ratio * ratio * Math.Pow(10, -0.4 * (0.026 * phase + 4e-9 * Math.Pow(phase, 4)));

    }

    // A direction from degrees of azimuth from north and elevation above the horizon whose zenith is up.
    private static double3 LocalDirection(double3 up, float2 azimuthElevation) {

        var east = double3.Normalize(double3.Cross(double3.UnitY, up));
        var north = double3.Cross(up, east);
        var azimuth = azimuthElevation.X * Math.PI / 180;
        var elevation = azimuthElevation.Y * Math.PI / 180;

        return (east * Math.Sin(azimuth) + north * Math.Cos(azimuth)) * Math.Cos(elevation) + up * Math.Sin(elevation);

    }

    public void Fill(ref LightingUniforms uniforms) {

        uniforms.MoonDirection = new float4(MoonDirection, MathF.Cos(MoonAngularRadius));
        uniforms.MoonIlluminance = new float4(MoonIlluminance, MoonIsKey ? 1 : 0);
        uniforms.NightSkyUp = new float4(NightSkyUp, 0);
        uniforms.NightSkyDown = new float4(NightSkyDown, 0);

    }

    // Keeps a point on the ground below the camera that turns with the body, re-picked only once the camera has moved well away from it.
    private void UpdateShadowAnchor(CelestialBody body, double universalTime, double3 offset) {

        var rotation = body.RotationAt(universalTime);
        var local = doubleQuat.Conjugate(rotation) * offset;
        var nadir = local / Math.Max(local.Length(), 1e-9) * body.Radius;

        if (body.Index != _anchorBody || (nadir - _anchor).Length() > ShadowAnchorReach) {

            _anchorBody = body.Index;
            _anchor = nadir;

        }

        ShadowAnchor = SpaceMath.ToFloat(rotation * _anchor - offset);

    }

    // The two bodies nearest the camera, which are the ones whose shadows can reach anything in view.
    private void UpdateOccluders(CelestialSystem system, double universalTime, double3 camera) {

        Array.Clear(_occluders);
        Array.Clear(_occluderGlow);

        Span<double> distances = stackalloc double[OccluderVectors.MaxOccluders];

        distances.Fill(double.MaxValue);

        foreach (var body in system.Bodies) {

            var offset = system.StateAt(body.Index, universalTime).Position - camera;
            var distance = offset.Length();
            var slot = distance < distances[0] ? 0 : distance < distances[1] ? 1 : -1;

            if (slot < 0) {

                continue;

            }

            if (slot == 0) {

                distances[1] = distances[0];
                _occluders[1] = _occluders[0];
                _occluderGlow[1] = _occluderGlow[0];

            }

            distances[slot] = distance;
            _occluders[slot] = new float4(SpaceMath.ToFloat(offset), (float)body.Radius);
            _occluderGlow[slot] = body.Atmosphere?.Scattering is not null ? new float4(UmbraGlow, 0) : float4.Zero;

        }

    }

    private static double SmoothStep(double edge0, double edge1, double x) {

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);

        return t * t * (3 - 2 * t);

    }

}
