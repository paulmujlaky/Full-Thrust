using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Bodies;
using FullThrust.Core.Space;
using FullThrust.Game.Rendering.Weather;

namespace FullThrust.Game.Rendering.Volumetrics;

public sealed class CloudSource : IVolumeSource, IFrameUniformsWriter {

    private const double MaxDistanceRadii = 2500;
    private const double PrecipFadeStart = 13000;
    private const double PrecipCeiling = 32000;

    // Deep cumulonimbus towers and glaciated anvils reach the tropopause (~13 km); shallow clouds skip empty air above their column top.
    private const double StormShellThickness = 12400;
    private const double ShelfDropBelowBase = 320;

    // Weather seconds a frame may take before Hurried: well past a slow frame's own length, so only time warp counts.
    private const double StripStep = 0.25;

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
    private CelestialBody? _nearestBody;

    // The layer's drift round its body's axis (CloudDrifted in volumetric.glsl) and the weather time it was found at, for reprojecting cloud history.
    private double _driftAngle = double.NaN;
    private double _weatherTime = double.NaN;
    private float _driftStep;
    private float _weatherStep;

    public CloudSource(CelestialSystem system, FloatingOrigin origin, WeatherSystem weather) {

        _system = system;
        _origin = origin;
        _weather = weather;
        _layers = new VolumePrimitive[system.Count * 3];

    }

    public bool Visible { get; set; } = true;

    public float CoverageScale { get; set; } = 1.0f;

    public int MarchSteps { get; set; } = 112;

    // Fixed by the preset: shed while the GPU was slow, they lit and darkened every cloud on screen at once whenever a moving eye crossed the limit.
    public int SunSteps { get; set; } = 5;

    public void Fill(ref FrameUniforms uniforms, bool enabled) {

        if (!enabled || !Visible || _nearestDistance == double.MaxValue) {

            uniforms.CloudShell = default;

            return;

        }

        uniforms.CloudShell = _nearest.Params0;
        uniforms.CloudWeather = _nearest.Params1;
        uniforms.CloudRotation = _nearest.Axis;
        uniforms.VolumeBody.Z = _driftStep;
        uniforms.VolumeBody.W = _weatherStep;

        FillGroundMap(ref uniforms);

    }

    // Mirrors ground_map.glsl.
    private void FillGroundMap(ref FrameUniforms uniforms) {

        const double Steady = 2000;

        // Past the horizon by as far as low sunlight crosses the clouds before it reaches the ground.
        const double Beyond = 600_000;

        double radius = _nearest.Params0.W;

        var eye = _camera - _system.StateAt(_nearestBody!.Index, _time).Position;
        var distance = eye.Length();
        var up = eye / distance;
        var east = double3.Normalize(double3.Cross(Math.Abs(up.Y) < 0.99 ? double3.UnitY : double3.UnitX, up));
        var spacing = Math.Max(Steady, 0.5 * (distance - radius));
        var below = Math.Min(radius / distance, 1);
        var reach = Math.Min(radius * Math.Sqrt(1 - below * below) + Beyond, radius);

        uniforms.GroundMapUp = new float4(SpaceMath.ToFloat(up), (float)spacing);
        uniforms.GroundMapEast = new float4(SpaceMath.ToFloat(east), (float)Math.Log(1 + reach / spacing));
        uniforms.GroundMapNorth = new float4(SpaceMath.ToFloat(double3.Cross(up, east)), 0);

    }

    public bool HasLayer => _nearestDistance != double.MaxValue;

    public double HeightAbove => _heightAbove;

    public VolumePrimitive Nearest => _nearest;

    // Whether the weather moved on too far since last frame for maps of it to be refreshed a strip at a time.
    public bool Hurried { get; private set; } = true;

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
            var effectiveThickness = Math.Max(clouds.Thickness, StormShellThickness);

            _layers[_count++] = primitive;

            var cirrusAlt = Math.Max(clouds.CirrusAltitude, clouds.BaseAltitude + effectiveThickness * 0.86);

            if (clouds.CirrusAltitude > 0 && primitive.Params1.Y > 0) {

                var cirrus = primitive;

                cirrus.Kind = new int4((int)VolumeKind.Cirrus, 4, 0, 0);
                cirrus.Params0.W = (float)(body.Radius + cirrusAlt);
                cirrus.Params1.X = cirrus.Params0.W + 850;
                cirrus.Params2.X = 0;
                cirrus.Position.W = cirrus.Params1.X;
                cirrus.Medium.W = 0.00062f;
                cirrus.Emission.W = 0.65f;
                _layers[_count++] = cirrus;

            }

            var hasPrecip = Math.Max(Math.Max(_weather.Nearby.X, _weather.Local.W), _weather.DustRate) > 0.01f;
            var hiddenUnderOvercast = altitude > _weather.Nearby.Z + 2200.0 && _weather.Nearby.Y > 0.72f;

            if (altitude < PrecipCeiling && !hiddenUnderOvercast && _weather.Body == body && hasPrecip && primitive.Params1.Y > 0) {

                var fade = 1 - Math.Clamp((altitude - PrecipFadeStart) / (PrecipCeiling - PrecipFadeStart), 0, 1);
                var smoothFade = fade * fade * (3 - 2 * fade);
                var snow = _weather.SnowFraction;
                var dust = _weather.DustFraction;

                var rainColor = new float3(0.84f, 0.88f, 0.94f);
                var snowColor = new float3(0.96f, 0.98f, 1.0f);
                var dustColor = new float3(0.86f, 0.65f, 0.42f);
                var mediumColor = float3.Lerp(float3.Lerp(rainColor, snowColor, snow), dustColor, dust);
                var baseExtinction = float.Lerp(float.Lerp(0.0018f, 0.0024f, snow), 0.0028f, dust);

                var precip = primitive;

                precip.Kind = new int4((int)VolumeKind.Rain, 24, 0, 0);
                precip.Params0.W = (float)(body.Radius - 400);
                precip.Params1.X = (float)(body.Radius + clouds.BaseAltitude + 300);
                precip.Position.W = precip.Params1.X;
                precip.Medium = new float4(mediumColor, (float)(baseExtinction * smoothFade));
                precip.Emission.W = float.Lerp(0.38f, 0.55f, dust);
                _layers[_count++] = precip;

            }

            if (distance < _nearestDistance) {

                _nearestBody = body;
                _nearest = primitive;
                _nearestDistance = distance;
                _heightAbove = altitude - clouds.BaseAltitude - effectiveThickness;

            }

        }

        UpdateDrift();

    }

    // Radians the nearest layer turned with its wind since last frame, and the weather seconds that passed: the resolve and TAA carry cloud history along with the drift, and forget it faster the more the weather moved on. A jump (a new body, time set by hand) drops both rather than reprojecting across it.
    private void UpdateDrift() {

        if (_nearestBody?.Clouds is not { } clouds || _nearestDistance == double.MaxValue) {

            _driftAngle = double.NaN;
            _driftStep = 0;
            _weatherStep = 0;
            Hurried = true;

            return;

        }

        var time = _weather.Time;
        var angle = DriftAngle(clouds, _nearestBody.Radius);
        var step = angle - _driftAngle;
        var elapsed = time - _weatherTime;

        _driftStep = double.IsFinite(step) && Math.Abs(step) < 0.02 ? (float)step : 0;
        _weatherStep = double.IsFinite(elapsed) && elapsed >= 0 && elapsed < 3600 ? (float)elapsed : 0;
        Hurried = !(elapsed >= 0 && elapsed < StripStep);
        _driftAngle = angle;
        _weatherTime = time;

    }

    // Mirrors WeatherRenderer.WriteDrift.
    private double DriftAngle(CloudData clouds, double radius) => clouds.WindSpeed * 1.6 * _weather.Time / radius;

    public void Collect(VolumeList volumes) {

        for (var i = 0; i < _count; i++) {

            volumes.Add(_layers[i]);

        }

    }

    private VolumePrimitive Describe(CelestialBody body, CloudData clouds, double3 center) {

        var thickness = Math.Max(clouds.Thickness, StormShellThickness);
        var inner = (float)(body.Radius + Math.Max(clouds.BaseAltitude - ShelfDropBelowBase, 250));
        var outer = (float)(body.Radius + clouds.BaseAltitude + thickness);

        var turn = body.RotationAt(_time) * doubleQuat.CreateFromAxisAngle(double3.UnitY, clouds.WeatherLongitudeDeg * Math.PI / 180);
        var rotation = new doubleQuat(-turn.X, -turn.Y, -turn.Z, turn.W);
        var drifted = doubleQuat.CreateFromAxisAngle(double3.UnitY, -DriftAngle(clouds, body.Radius)) * rotation;

        return new VolumePrimitive {

            Kind = new int4((int)VolumeKind.CloudLayer, MarchSteps, SunSteps, 0),
            Position = new float4(_origin.ToLocal(center), outer),
            Axis = new float4((float)rotation.X, (float)rotation.Y, (float)rotation.Z, (float)rotation.W),
            Medium = new float4(1, 1, 1, (float)clouds.Extinction),
            Emission = new float4(0, 0, 0, 0.8f),
            Params0 = new float4(_origin.ToLocal(center), inner),
            Params1 = new float4(outer, (float)Math.Clamp(clouds.Coverage * CoverageScale, 0, 1), (float)(1 / clouds.WeatherScale), 0),

            // x: lift headroom over terrain, y: nominal base offset above inner shell radius (for low shelf clouds).
            Params2 = new float4(body.Terrain is not null ? (float)SurfaceClimateMap.MaxLift : 0, (float)ShelfDropBelowBase, (float)(1 / clouds.ShapeScale), (float)(1 / clouds.DetailScale)),

            // Render-local axes to the frame that drifts with the layer.
            Params3 = new float4((float)drifted.X, (float)drifted.Y, (float)drifted.Z, (float)drifted.W),

        };

    }

}
