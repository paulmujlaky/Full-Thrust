using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Bodies;
using FullThrust.Core.Space;

namespace FullThrust.Game.Rendering.Weather;

// What the weather is doing around the camera, readable by any system: cover, cloud type, rain, wind, fog, wetness and lightning.
public sealed class WeatherSystem {

    // Flashes stay within this many metres of the camera, so the ones that happen are ones it sees.
    private const double LightningReach = 18000;

    private const double FlashSeconds = 0.55;

    private readonly CelestialSystem _system;
    private readonly FloatingOrigin _origin;
    private readonly WeatherRegime _regime;

    private double3 _regionCentre;
    private bool _regionPlaced;

    private double _flashStart = double.NegativeInfinity;
    private double3 _flashPosition;
    private double _flashSlot = double.NaN;
    private double _lastTime;

    public WeatherSystem(CelestialSystem system, FloatingOrigin origin, WeatherSettings settings) {

        _system = system;
        _origin = origin;
        Settings = settings;
        Model = new WeatherModel(settings.Seed);
        _regime = WeatherRegime.For(settings.Preset);

    }

    public WeatherSettings Settings { get; }

    public WeatherModel Model { get; }

    // The body whose weather the camera is in, or null above every cloudy world.
    public CelestialBody? Body { get; private set; }

    // Seconds of weather history: universal time plus the settings' offset.
    public double Time { get; private set; }

    // From the map round the camera: cover, cumuliform share, depth and rain rate, each 0 to 1.
    public float4 Local { get; internal set; }

    // Heaviest rain within about 25 km, mean cover there, cloud base and top above sea level in metres.
    public float4 Nearby { get; internal set; }

    // Surface wind at the camera, render-local metres per second.
    public float3 Wind { get; private set; }

    // Gusts grow with the wind and with convection overhead, 0 to 1.
    public float Gustiness { get; private set; }

    public float FogExtinction { get; private set; }

    public float FogHeight { get; private set; } = 100;

    public float Humidity { get; private set; }

    // Visibility in metres at the surface through fog and rain (Koschmieder, 2 % contrast).
    public float Visibility => FogExtinction > 0 ? 3.912f / FogExtinction : float.PositiveInfinity;

    public float Wetness { get; private set; }

    public float RainRate => Local.W;

    // Camera height above sea level of Body, in metres.
    public double Altitude { get; private set; }

    public float3 LightningPosition { get; private set; }

    // 0 to 1 while a flash flickers.
    public float LightningFlash { get; private set; }

    // World to weather frame of Body: its rotation, then the configured longitude offset.
    public doubleQuat WeatherFrame { get; private set; } = doubleQuat.Identity;

    // The preset's region centre as a unit vector of the weather frame.
    public double3 RegionCentre => _regionCentre;

    public double RegionStrength => Settings.Preset == WeatherPreset.Climate || !_regionPlaced ? 0 : 1;

    // Under the climate preset the place's usual cumulus fill the region round a low camera; from orbit the composite alone is right.
    public double ClimateRegion => Settings.Preset == WeatherPreset.Climate && _regionPlaced ? 1 - Math.Clamp((Altitude - 20_000) / 40_000, 0, 1) : 0;

    public WeatherRegime Regime => _regime;

    public float3 MoonDirection { get; private set; } = float3.UnitY;

    public float3 MoonIlluminance { get; private set; }

    public void Update(double3 camera, double universalTime, double3 sunIlluminance) {

        Time = universalTime + Settings.HoursOffset * 3600;
        Model.Update(Time);

        UpdateMoon(camera, universalTime, sunIlluminance);

        Body = NearestCloudyBody(camera, universalTime);

        if (Body is not { Clouds: { } clouds } body) {

            Wind = default;
            FogExtinction = 0;
            LightningFlash = 0;

            return;

        }

        var centre = _system.StateAt(body.Index, universalTime).Position;
        var turn = body.RotationAt(universalTime) * doubleQuat.CreateFromAxisAngle(double3.UnitY, clouds.WeatherLongitudeDeg * Math.PI / 180);

        WeatherFrame = doubleQuat.Conjugate(turn);

        var relative = camera - centre;
        var local = WeatherFrame * relative;
        var up = double3.Normalize(local);
        var latitude = Math.Asin(Math.Clamp(up.Y, -1, 1));
        var longitude = Math.Atan2(-up.Z, up.X);

        // The region is where the camera starts, so a preset holds over the site being looked at.
        if (!_regionPlaced) {

            _regionCentre = up;
            _regionPlaced = true;

        }

        var region = RegionWeight(up);
        var altitude = relative.Length() - body.Radius;

        Altitude = altitude;

        UpdateWind(turn, latitude, longitude, region);

        // Fog lies in the boundary layer of the region; it thins as the camera climbs out of it, and the shader takes the height from there.
        FogExtinction = (float)(_regime.Fog * region);
        FogHeight = (float)Math.Max(_regime.FogHeight, 1);
        Humidity = (float)(_regime.Humidity * region);

        var rain = Math.Max(Local.W, Nearby.X * 0.5);

        // Ground soaks quickly in rain and dries over hours.
        var targetWet = Math.Max(_regime.Wetness * region, Math.Min(rain * 1.5, 1));

        Wetness = (float)Math.Max(targetWet, Wetness * Math.Exp(-Math.Max(Time - _lastTime, 0) / 7200));
        _lastTime = Time;

        if (rain > 0.05 && FogExtinction < 0.0003f) {

            // Rain fills the air with drops that cut the view to a few kilometres in a downpour.
            FogExtinction = (float)(0.00025 * rain);
            FogHeight = 1500;

        }

        UpdateLightning(centre, body, up, altitude);

    }

    // A flash lights the ground and the cloud round it as a point source high in the storm (a return stroke peaks near a billion candela).
    public void AddLightning(PointLights lights) {

        if (LightningFlash <= 0) {

            return;

        }

        lights.Add(LightningPosition, 300, new float3(0.82f, 0.86f, 1.0f) * (LightningFlash * 2.5e9f));

    }

    private double RegionWeight(double3 up) {

        if (RegionStrength <= 0) {

            return 0;

        }

        var angle = Math.Acos(Math.Clamp(double3.Dot(up, _regionCentre), -1, 1));
        var t = Math.Clamp((angle - Settings.RegionRadius) / (Settings.RegionRadius * 0.8), 0, 1);

        return 1 - t * t * (3 - 2 * t);

    }

    private void UpdateWind(doubleQuat turn, double latitude, double longitude, double region) {

        var flow = Model.Wind(latitude, longitude);
        var east = new double3(-Math.Sin(longitude), 0, -Math.Cos(longitude));
        var north = double3.Cross(WeatherModel.Direction(latitude, longitude), east);
        var speed = flow.Length();

        // A preset sets the surface wind it is known by, keeping the flow's direction.
        if (region > 0 && speed > 1e-3) {

            flow *= double.Lerp(1, _regime.Wind / speed, region);
            speed = flow.Length();

        }

        var world = turn * (east * flow.X + north * flow.Y);

        Wind = new float3((float)world.X, (float)world.Y, (float)world.Z);
        Gustiness = (float)Math.Clamp(speed / 20 + Local.Z * Local.X * 0.5, 0, 1);

    }

    // Strikes come from deep, raining cloud: as often as the regime says over a storm preset, from the map's convection elsewhere.
    private void UpdateLightning(double3 centre, CelestialBody body, double3 up, double altitude) {

        var rate = _regime.Lightning * RegionWeight(up);
        var convective = Math.Clamp((Local.Z - 0.75) * 4, 0, 1) * Math.Clamp(Nearby.X * 1.5, 0, 1);

        rate = Math.Max(rate, convective * 8);

        // One chance a tenth of a second, decided by a hash so replays strike alike.
        var slot = Math.Floor(Time * 10);

        if (rate > 0 && slot != _flashSlot && altitude < 60000) {

            _flashSlot = slot;

            var roll = Hash(slot, 1);

            if (roll < rate / 600 && Time - _flashStart > FlashSeconds) {

                var angle = Hash(slot, 2) * 2 * Math.PI;
                var reach = 2500 + LightningReach * Math.Sqrt(Hash(slot, 3));
                var east = double3.Normalize(double3.Cross(double3.UnitY, up));
                var north = double3.Cross(up, east);
                var offset = (east * Math.Cos(angle) + north * Math.Sin(angle)) * reach;
                var height = Nearby.Z + 600 + 2500 * Hash(slot, 4);
                var local = double3.Normalize(up * body.Radius + offset) * (body.Radius + height);

                _flashStart = Time;
                _flashPosition = centre + doubleQuat.Conjugate(WeatherFrame) * local;

            }

        }

        var age = Time - _flashStart;

        if (age < 0 || age > FlashSeconds) {

            LightningFlash = 0;

            return;

        }

        // A leader then return strokes down the same channel, each a bright spike decaying within tens of milliseconds.
        var flash = 0.0;

        for (var stroke = 0; stroke < 3; stroke++) {

            var at = stroke * (0.08 + 0.07 * Hash(_flashStart, stroke + 10));
            var since = age - at;

            if (since >= 0) {

                flash = Math.Max(flash, Math.Exp(-since / 0.035) * (1 - 0.25 * stroke));

            }

        }

        LightningFlash = (float)flash;
        LightningPosition = _origin.ToLocal(_flashPosition);

    }

    // Moonlight for the night sky: a Lambert sphere of geometric albedo 0.12 at its phase.
    private void UpdateMoon(double3 camera, double universalTime, double3 sunIlluminance) {

        var sun = _system.Sun.DirectionAt(universalTime);
        var dominant = _system.DominantBodyAt(camera, universalTime);
        CelestialBody? moon = null;
        var nearest = double.MaxValue;

        foreach (var body in _system.Bodies) {

            if (body.Index == dominant.Index || body.Atmosphere is not null) {

                continue;

            }

            var distance = (_system.StateAt(body.Index, universalTime).Position - camera).Length();

            if (distance < nearest && body.Radius / distance > 1e-3) {

                nearest = distance;
                moon = body;

            }

        }

        if (moon is null) {

            MoonIlluminance = default;

            return;

        }

        var toMoon = (_system.StateAt(moon.Index, universalTime).Position - camera) / nearest;
        var phase = Math.Acos(Math.Clamp(double3.Dot(-toMoon, sun), -1, 1));
        var lambert = (Math.Sin(phase) + (Math.PI - phase) * Math.Cos(phase)) / Math.PI;
        var scale = 0.12 * (moon.Radius / nearest) * (moon.Radius / nearest) * lambert;

        MoonDirection = new float3((float)toMoon.X, (float)toMoon.Y, (float)toMoon.Z);
        MoonIlluminance = new float3((float)(sunIlluminance.X * scale), (float)(sunIlluminance.Y * scale), (float)(sunIlluminance.Z * scale));

    }

    private CelestialBody? NearestCloudyBody(double3 camera, double universalTime) {

        CelestialBody? best = null;
        var nearest = double.MaxValue;

        foreach (var body in _system.Bodies) {

            if (body.Clouds is null) {

                continue;

            }

            var distance = (_system.StateAt(body.Index, universalTime).Position - camera).Length() / body.Radius;

            if (distance < nearest) {

                nearest = distance;
                best = body;

            }

        }

        return best;

    }

    private double Hash(double slot, int salt) {

        var h = (ulong)(long)slot * 0x9E3779B97F4A7C15ul ^ (ulong)Settings.Seed * 0xC2B2AE3D27D4EB4Ful ^ (ulong)salt * 0x165667B19E3779F9ul;

        h ^= h >> 31;
        h *= 0xBF58476D1CE4E5B9ul;
        h ^= h >> 27;

        return (h >> 11) / (double)(1ul << 53);

    }

}
