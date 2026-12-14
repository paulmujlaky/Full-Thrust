using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Bodies;
using FullThrust.Core.Space;
using FullThrust.Game.Rendering.Weather;

namespace FullThrust.Game.Rendering.Volumetrics;

// One cloud layer per body, turning with the planet, plus a rain shell below it near raining cloud; the weather map moves the systems.
public sealed class CloudSource : IVolumeSource, IFrameUniformsWriter {

    // Beyond this many radii the planet is a few pixels across at any zoom, and its clouds no longer show.
    private const double MaxDistanceRadii = 2500;

    // Rain shafts fade out as the camera climbs between these heights, too faint to matter above them.
    private const double RainFadeStart = 12000;
    private const double RainCeiling = 30000;

    private readonly CelestialSystem _system;
    private readonly FloatingOrigin _origin;
    private readonly WeatherSystem _weather;

    private double3 _camera;
    private double _time;

    private readonly VolumePrimitive[] _layers;
    private int _count;

    private VolumePrimitive _nearest;
    private double _nearestDistance = double.MaxValue;
    private double _heightAbove;

    public CloudSource(CelestialSystem system, FloatingOrigin origin, WeatherSystem weather) {

        _system = system;
        _origin = origin;
        _weather = weather;
        _layers = new VolumePrimitive[system.Count * 3];

    }

    public bool Visible { get; set; } = true;

    public float CoverageScale { get; set; } = 1.0f;

    public int MarchSteps { get; set; } = 112;

    public int SunSteps { get; set; } = 5;

    // Shadows on the ground come from the layer of the body nearest the camera.
    public void Fill(ref FrameUniforms uniforms, bool enabled) {

        if (!enabled || !Visible || _nearestDistance == double.MaxValue) {

            uniforms.CloudShell = default;

            return;

        }

        uniforms.CloudShell = _nearest.Params0;
        uniforms.CloudWeather = _nearest.Params1;
        uniforms.CloudRotation = _nearest.Axis;

    }

    public bool HasLayer => _nearestDistance != double.MaxValue;

    // Camera height above the top of the nearest layer.
    public double HeightAbove => _heightAbove;

    // The layer of the body nearest the camera, as of the last Update.
    public VolumePrimitive Nearest => _nearest;

    // Runs before frame uniforms are written, so shadows and the march agree on where the layer is this frame.
    public void Update(double3 camera, double universalTime) {

        _camera = camera;
        _time = universalTime;
        _count = 0;
        _nearestDistance = double.MaxValue;

        foreach (var body in _system.Bodies) {

            if (body.Clouds is not { } clouds) {

                continue;

            }

            var center = _system.StateAt(body.Index, _time).Position;
            var distance = (_camera - center).Length() / body.Radius;

            if (distance > MaxDistanceRadii) {

                continue;

            }

            var primitive = Describe(body, clouds, center);
            var altitude = (_camera - center).Length() - body.Radius;

            _layers[_count++] = primitive;

            if (clouds.CirrusAltitude > clouds.BaseAltitude + clouds.Thickness && primitive.Params1.Y > 0) {

                var cirrus = primitive;
                cirrus.Kind = new int4((int)VolumeKind.Cirrus, 3, 0, 0);
                cirrus.Params0.W = (float)(body.Radius + clouds.CirrusAltitude);
                cirrus.Params1.X = cirrus.Params0.W + 650;
                cirrus.Params2.X = 0;
                cirrus.Position.W = cirrus.Params1.X;
                cirrus.Medium.W = 0.00055f;
                cirrus.Emission.W = 0.62f;
                _layers[_count++] = cirrus;

            }

            if (altitude < RainCeiling && _weather.Body == body && Math.Max(_weather.Nearby.X, _weather.Local.W) > 0.01f && primitive.Params1.Y > 0) {

                // Drops scatter almost without colour and fairly evenly; the shell runs from below the lowest ground to just inside the cloud base.
                var fade = 1 - Math.Clamp((altitude - RainFadeStart) / (RainCeiling - RainFadeStart), 0, 1);
                var rain = primitive;
                rain.Kind = new int4((int)VolumeKind.Rain, 40, 0, 0);
                rain.Params0.W = (float)(body.Radius - 400);
                rain.Params1.X = (float)(body.Radius + clouds.BaseAltitude + 250);
                rain.Position.W = rain.Params1.X;
                rain.Medium = new float4(0.9f, 0.92f, 0.95f, (float)(0.0016 * fade * fade * (3 - 2 * fade)));
                rain.Emission.W = 0.35f;
                _layers[_count++] = rain;

            }

            if (distance < _nearestDistance) {

                _nearest = primitive;
                _nearestDistance = distance;
                _heightAbove = altitude - clouds.BaseAltitude - clouds.Thickness;

            }

        }

    }

    public void Collect(VolumeList volumes) {

        for (var i = 0; i < _count; i++) {

            volumes.Add(_layers[i]);

        }

    }

    private VolumePrimitive Describe(CelestialBody body, CloudData clouds, double3 center) {

        var inner = (float)(body.Radius + clouds.BaseAltitude);
        var outer = (float)(body.Radius + clouds.BaseAltitude + clouds.Thickness);

        // World to weather frame: the body's own rotation and the configured offset, so the map turns with the ground below it.
        var turn = body.RotationAt(_time) * doubleQuat.CreateFromAxisAngle(double3.UnitY, clouds.WeatherLongitudeDeg * Math.PI / 180);
        var rotation = new doubleQuat(-turn.X, -turn.Y, -turn.Z, turn.W);

        return new VolumePrimitive {

            Kind = new int4((int)VolumeKind.CloudLayer, MarchSteps, SunSteps, 0),
            Position = new float4(_origin.ToLocal(center), outer),
            Axis = new float4((float)rotation.X, (float)rotation.Y, (float)rotation.Z, (float)rotation.W),
            Medium = new float4(1, 1, 1, (float)clouds.Extinction),
            Emission = new float4(0, 0, 0, 0.8f),
            Params0 = new float4(_origin.ToLocal(center), inner),
            Params1 = new float4(outer, (float)Math.Clamp(clouds.Coverage * CoverageScale, 0, 1), (float)(1 / clouds.WeatherScale), 0),

            // x: room above the nominal top for a base lifted over high or dry ground (the cloud floor map).
            Params2 = new float4(body.Terrain is not null ? (float)CloudFloorMap.MaxLift : 0, 0, (float)(1 / clouds.ShapeScale), (float)(1 / clouds.DetailScale)),

        };

    }

}
