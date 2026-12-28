using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Bodies;
using FullThrust.Core.Space;
using FullThrust.Core.Terrain;
using FullThrust.Game.Rendering.Clouds;

namespace FullThrust.Game.Rendering.Weather;

// The weather round the eye as the CPU knows it: what the probe read from the simulation a frame or two ago, and what follows from it for wind, rain, fog, wet ground, lightning and the drift of clouds.
public sealed class WeatherSystem {

    // The fog is that of the ground below; between these altitudes it fades out.
    private const double FogFadeStart = 15000;
    private const double FogFadeEnd = 60000;

    // Metres a second the air slides over itself from one sheet to the next, and the height of a sheet over a radian.
    private const double Shear = 4.5;
    private const double SheetHeight = 520;

    // From here up, flashes show as glows in the tops of storms all round the horizon rather than as channels overhead.
    private const double AloftStart = 9000;
    private const double AloftEnd = 30000;

    private const double NearFlash = 45000;
    private const double DistantFlash = 0.8;

    // Three flashes in four stay within the cloud.
    private const double GroundShare = 0.27;

    private const double StrongestCyclone = 78;

    // Seconds in which the bands of a hurricane go round it once, as in Shaders/weather_storms.comp.
    private const double BandTurn = 11 * 3600;

    // Metres the noise of the clouds slides up and down, and how many a second that of single clouds and of their billows does.
    private const double Evolution = 60000;
    private const double CloudSlide = 1.0;
    private const double BillowSlide = 1.5;

    // Frames in which the ground still takes on the weather it finds: a probe is a few frames old by the time it is read.
    private const int SettlingFrames = 8;

    // Metres, and metres a second on top, that the eye can only have come by jumping.
    private const double JumpDistance = 50000;
    private const double JumpSpeed = 15000;

    private readonly CelestialSystem _system;
    private readonly FloatingOrigin _origin;
    private readonly WeatherSettings _settings;

    private readonly List<LightningFlash> _flashes = new(FlashVectors.Count);

    private double3 _centre;
    private doubleQuat _turn = doubleQuat.Identity;
    private double3 _up = double3.UnitY;

    private double _lastTime = double.NaN;
    private double _slot = double.NaN;
    private double _evolved;
    private double3 _steering;

    private double3 _eye;
    private int _settling;

    public WeatherSystem(CelestialSystem system, FloatingOrigin origin, WeatherSettings settings) {

        _system = system;
        _origin = origin;
        _settings = settings;

    }

    public int Seed => _settings.Seed;

    // Seconds the weather runs ahead of the game's clock.
    public double Offset => _settings.HoursOffset * 3600;

    public CelestialBody? Body { get; private set; }

    // Weather time, and how much of it passed since the last frame.
    public double Time { get; private set; }
    public double Elapsed { get; private set; }

    public double Altitude { get; private set; }

    // The air from the ground up, for what flies through it. Clouds come and go within a kilometre, so their mean round the eye counts for more than what stands overhead.
    public AirColumn Column {

        get {

            if (Body is null) {

                return default;

            }

            // As TropopauseHeight in Shaders/clouds.glsl.
            var tropopause = double.Lerp(15800, 8800, AirPhysics.SmoothStep(0.2, 0.92, Math.Abs(_up.Y)));

            return new AirColumn(Probe.Air.X, Humidity, Probe.Nearby.W, Probe.Overhead.Z, Probe.Overhead.W, 0.3 * Probe.Overhead.X + 0.7 * Probe.Nearby.Y, tropopause);

        }

    }

    // Written by WeatherRenderer once the GPU has them; the storms are where they stood at StormTime.
    public WeatherProbe Probe { get; set; }
    public TropicalStorm[] Storms { get; } = new TropicalStorm[WeatherSimulation.StormCount];
    public double StormTime { get; set; }
    public bool StormsKnown { get; set; }

    // The air where the eye is. Wind is in render-local axes in m/s; rain and snow run from 0 to 1.
    public float3 Wind { get; private set; }
    public float Gustiness { get; private set; }
    public double Temperature { get; private set; } = 15;
    public double Humidity { get; private set; } = 0.6;
    public float Rain { get; private set; }
    public float Snow { get; private set; }
    public float SnowShare { get; private set; }

    public float Wetness { get; private set; }
    public float Puddles { get; private set; }
    public float SnowCover { get; private set; }
    public float Dust { get; private set; }

    public float FogExtinction { get; private set; }
    public float FogHeight { get; private set; } = 300;
    public float3 FogTint { get; private set; } = new(1, 1, 1);

    public double Visibility => AirPhysics.Visibility(FogExtinction);

    public float3 MoonDirection { get; private set; } = float3.UnitY;
    public float3 MoonIlluminance { get; private set; }

    public CloudWake Wake { get; } = new();

    // The turn from the body to the noise clouds are cut from, and in render-local axes the small turn that takes a cloud back to where it was last frame.
    public doubleQuat CloudDrift { get; private set; } = doubleQuat.Identity;
    public float3 CloudMotion { get; private set; }

    // How many metres higher the shapes of clouds stood last frame, between single clouds and the billows on them.
    public float CloudSinking { get; private set; }

    public IReadOnlyList<LightningFlash> Flashes => _flashes;

    // 0 beneath the storms, 1 high above them.
    public float Aloft => (float)AirPhysics.SmoothStep(AloftStart, AloftEnd, Altitude);

    // The point of the turning body under the eye, from its centre.
    public double3 Nadir => _up * (Body?.Radius ?? 1);

    public double3 Centre => _centre;
    public doubleQuat Turn => _turn;

    public float3 ToLocal(double3 bodyPoint) => _origin.ToLocal(_centre + _turn * bodyPoint);

    public double3 ToBody(double3 world) => doubleQuat.Conjugate(_turn) * (world - _centre);

    public void Update(double3 camera, double universalTime, double3 sunIlluminance) {

        Time = universalTime + Offset;
        Elapsed = double.IsNaN(_lastTime) ? 0 : Time - _lastTime;
        _lastTime = Time;

        UpdateMoon(camera, universalTime, sunIlluminance);

        var body = NearestCloudyBody(camera, universalTime);

        if (body != Body) {

            Body = body;
            Probe = default;
            StormsKnown = false;
            Array.Clear(Storms);
            Wake.Clear();
            _flashes.Clear();
            _settling = SettlingFrames;

        }

        if (body is null) {

            Wind = default;
            FogExtinction = 0;

            return;

        }

        _centre = _system.StateAt(body.Index, universalTime).Position;
        _turn = body.RotationAt(universalTime);

        var relative = ToBody(camera);

        _up = double3.Normalize(relative);
        Altitude = relative.Length() - body.Radius;

        // Time set by hand starts the ground and the drift afresh.
        var seconds = Elapsed is >= 0 and < 86400 ? Elapsed : 0;

        if (seconds != Elapsed || (relative - _eye).Length() > JumpDistance + JumpSpeed * seconds) {

            _settling = SettlingFrames;

        }

        _eye = relative;

        UpdateDrift(body, seconds);
        UpdateAir(body);
        UpdateGround(Math.Min(seconds, 600));
        UpdateFog();
        UpdateLightning(body, seconds);

        Wake.Drift(_steering, seconds, Time);

    }

    // A hurricane at the present, from where the simulation last had it. Were its bands not turned on between two steps, they would jump by tens of kilometres at each.
    public (double3 Centre, double Intensity, float4 Shape) StormAt(int index) {

        var storm = Storms[index];
        var centre = new double3(storm.Centre.X, storm.Centre.Y, storm.Centre.Z);

        if (storm.Centre.W <= 0 || Body is null) {

            return (double3.UnitY, 0, default);

        }

        var motion = new double3(storm.Motion.X, storm.Motion.Y, storm.Motion.Z);
        var ahead = Math.Clamp(Time - StormTime, -WeatherSimulation.StepSeconds * 2, WeatherSimulation.StepSeconds * 2);
        var shape = storm.Shape;

        shape.W += (float)(Math.Tau * ahead / BandTurn * (centre.Y >= 0 ? 1 : -1));

        return (double3.Normalize(centre + motion * (ahead / Body.Radius)), storm.Centre.W, shape);

    }

    // Metres each use of the noise has slid along the vertical, back and forth over a bounded stretch, so that clouds grow and die where they float.
    public float4 CloudEvolution() {

        return new float4((float)Slide(_evolved, CloudSlide), (float)Slide(_evolved, BillowSlide), (float)Slide(_evolved, 1.0), (float)Slide(_evolved, 3.6));

    }

    private static double Slide(double seconds, double speed) {

        var x = seconds * speed / Evolution % 2;

        return Evolution * (x < 1 ? x : 2 - x);

    }

    public void AddLightningLights(PointLights lights) {

        // From high up the glow within the cloud carries the flash; a bare light would mirror off the sea as a disc.
        if (Altitude > AloftEnd) {

            return;

        }

        foreach (var flash in _flashes) {

            var light = flash.Brightness(Time) * (1 - Aloft);

            if (light <= 0.02f) {

                continue;

            }

            var knot = flash.Knots[flash.ReachesGround ? 1 : 3];

            lights.Add(ToLocal(knot.Position), 380, new float3(0.9f, 0.95f, 1.0f) * (light * 2.8e9f), default, true);

        }

    }

    public void Fill(ref WeatherState state) {

        state.Wind = new float4(Wind, Gustiness);
        state.Fog = new float4(FogExtinction, FogHeight, (float)Humidity, Dust);
        state.FogTint = new float4(FogTint, SnowShare);
        state.Surface = new float4(Wetness, Puddles, SnowCover, Dust);
        state.MoonDirection = new float4(MoonDirection, 0);
        state.MoonIlluminance = new float4(MoonIlluminance, 0);

        var flashes = FillFlashes(ref state);
        var nodes = Body is null ? 0 : Wake.Fill(ref state.Wake, ToLocal, Time);

        state.Clock = new float4((float)(Time % 3600), flashes, nodes, (float)Math.Abs(Elapsed));

    }

    private int FillFlashes(ref WeatherState state) {

        const float Spread = 1700;

        var count = 0;
        var strength = (float)(NearFlash * Math.Pow(DistantFlash / NearFlash, Aloft));

        foreach (var flash in _flashes) {

            var light = flash.Brightness(Time);

            if (light <= 0.01f) {

                continue;

            }

            var first = count * LightningFlash.MaxKnots;
            var centre = float3.Zero;

            for (var k = 0; k < flash.Knots.Length; k++) {

                var knot = flash.Knots[k];
                var local = ToLocal(knot.Position);

                state.FlashKnots[first + k] = new float4(local, knot.StartsFork ? -(knot.Progress + 1) : knot.Progress);
                centre += local / flash.Knots.Length;

            }

            var reach = 0f;

            for (var k = 0; k < flash.Knots.Length; k++) {

                reach = MathF.Max(reach, (ToLocal(flash.Knots[k].Position) - centre).Length());

            }

            var tint = flash.ReachesGround ? new float3(0.62f, 0.7f, 1.0f) : new float3(0.7f, 0.64f, 1.0f);

            state.FlashState[count] = new float4(light, flash.Leader(Time), Spread, flash.Stroke(Time) + flash.Seed);
            state.FlashColor[count] = new float4(tint * (light * strength), flash.Knots.Length);
            state.FlashBounds[count] = new float4(centre, reach + 9 * Spread);

            count++;

        }

        return count;

    }

    // Metres a second the air moves over the body, at a point from its middle: each height has a wind of its own, sliding over the one below.
    public double3 WindAt(double3 place, double altitude) {

        var (low, high) = (Vector(Probe.LowWind), Vector(Probe.HighWind));
        var aside = double3.NormalizeOrZero(double3.Cross(place, high - low));
        var slide = Shear * (Math.Sin(altitude / SheetHeight) + 0.6 * Math.Sin(altitude / SheetHeight * 2.3 + 1)) * AirPhysics.SmoothStep(100, 1500, altitude);
        var wind = double3.Lerp(low, high, AirPhysics.SmoothStep(1000, 11000, altitude)) * double.Lerp(AirPhysics.SurfaceWindShare(Probe.Air.Z), 1, AirPhysics.SmoothStep(0, 700, altitude));

        return wind + aside * slide;

    }

    // Clouds ride the wind of the air they float in, eased so that they never lurch.
    private void UpdateDrift(CelestialBody body, double seconds) {

        var target = Vector(Probe.LowWind) * 0.75 + Vector(Probe.HighWind) * 0.25;

        var before = _evolved;

        _steering += (target - _steering) * (1 - Math.Exp(-seconds / 120));
        _evolved += seconds;

        CloudSinking = (float)(0.5 * (Slide(_evolved, CloudSlide) - Slide(before, CloudSlide) + Slide(_evolved, BillowSlide) - Slide(before, BillowSlide)));

        var spin = double3.Cross(_up, _steering) / body.Radius;
        var angle = spin.Length() * seconds;

        if (angle < 1e-15) {

            CloudMotion = default;

            return;

        }

        CloudDrift = doubleQuat.Normalize(CloudDrift * doubleQuat.CreateFromAxisAngle(double3.Normalize(spin), -angle));
        CloudMotion = SpaceMath.ToFloat(_turn * spin * -seconds);

    }

    private void UpdateAir(CelestialBody body) {

        var probe = Probe;
        var land = (double)probe.Air.Z;
        var wind = Vector(probe.LowWind) * AirPhysics.SurfaceWindShare(land);
        var storminess = 0.0;

        for (var i = 0; i < Storms.Length; i++) {

            var (centre, intensity, shape) = StormAt(i);
            var offset = _up - centre;
            var distance = offset.Length() * body.Radius;

            if (intensity <= 0 || distance > 2 * shape.Z) {

                continue;

            }

            var speed = AirPhysics.CycloneWind(distance, shape.X, StrongestCyclone * intensity) * AirPhysics.SurfaceWindShare(land);
            var round = double3.Cross(centre, offset);

            wind += round.LengthSquared() > 1e-20 ? double3.Normalize(round) * (Math.Sign(centre.Y) * speed) : default;
            storminess = Math.Max(storminess, speed / StrongestCyclone);

        }

        // Storms pour cold air that bursts outward along the ground.
        wind *= 1 + 0.5 * probe.Nearby.Z;

        Wind = SpaceMath.ToFloat(_turn * wind);
        Gustiness = (float)Math.Clamp(wind.Length() / 28 + 0.4 * probe.Nearby.Z + storminess, 0, 1);

        Temperature = probe.Air.X - 0.0065 * Math.Clamp(Altitude - probe.Nearby.W, 0, 11000);
        Humidity = Math.Clamp(Math.Max(probe.Air.Y, 0.97 * probe.Overhead.Y), 0.05, 1);
        SnowShare = (float)AirPhysics.SnowShare(probe.Air.X, Humidity);

        // Rain thins through the lowest cloud, where it forms.
        var falling = 1 - AirPhysics.SmoothStep(probe.Overhead.Z - 300, probe.Overhead.Z + 900, Altitude);

        Rain = (float)(probe.Overhead.Y * falling * (1 - SnowShare));
        Snow = (float)(probe.Overhead.Y * falling * SnowShare);

        var parched = land * (1 - AirPhysics.SmoothStep(0.06, 0.2, probe.Air.W)) * (1 - Wetness);

        Dust = (float)(parched * AirPhysics.SmoothStep(9, 20, wind.Length()));

    }

    // Rain wets the ground within a minute and fills puddles in several; sun and wind dry it over the better part of an hour.
    private void UpdateGround(double seconds) {

        var settling = _settling > 0;

        if (settling && StormsKnown) {

            _settling--;

        }

        var rain = Probe.Overhead.Y * (1 - SnowShare);
        var snow = Probe.Overhead.Y * SnowShare;
        var drying = 0.4 + 1.2 * (1 - Humidity) + Math.Max(Temperature, 0) / 30;

        Wetness = Ease(Wetness, Math.Min(rain * 4, 1), 40, 2400 / drying);
        Puddles = Ease(Puddles, Math.Clamp((rain - 0.2) * 1.5, 0, 1), 240, 1500 / drying);
        SnowCover = Ease(SnowCover, Math.Min(snow * 2, 1), 900, Temperature < 0 ? 86400 : 1800);

        float Ease(double now, double target, double rise, double fall) {

            // The first probes of a place find the ground as the weather has already left it.
            if (settling) {

                return (float)target;

            }

            return (float)(now + (target - now) * (1 - Math.Exp(-seconds / (target > now ? rise : fall))));

        }

    }

    private void UpdateFog() {

        var probe = Probe;
        var rate = AirPhysics.RainRate(probe.Overhead.Y);
        var rain = AirPhysics.RainExtinction(rate * (1 - SnowShare));
        var snow = AirPhysics.SnowExtinction(rate * SnowShare * 0.35);
        var calm = 1 - AirPhysics.SmoothStep(3, 9, Wind.Length());

        // Still air soaked to saturation condenses where it lies.
        var mist = 0.004 * calm * AirPhysics.SmoothStep(0.95, 1, probe.Air.Y) * (1 - probe.Overhead.Y);
        var dust = 0.0018 * Dust * (0.5 + 0.5 * Gustiness);
        var total = rain + snow + mist + dust;

        if (total < 1e-6) {

            FogExtinction = 0;

            return;

        }

        FogExtinction = (float)(total * (1 - AirPhysics.SmoothStep(FogFadeStart, FogFadeEnd, Altitude)));
        FogHeight = (float)((rain * 1500 + snow * 700 + mist * 90 + dust * 600) / total);
        FogTint = float3.Lerp(new float3(0.97f, 0.99f, 1.0f), new float3(0.86f, 0.67f, 0.46f), (float)(dust / total));

    }

    private void UpdateLightning(CelestialBody body, double seconds) {

        _flashes.RemoveAll(f => Time < f.Time || Time > f.Time + f.Duration);

        var slot = Math.Floor(Time * 10);

        // Under time warp flashes would be over before they were drawn.
        if (slot == _slot || seconds is <= 0 or > 1) {

            _slot = slot;

            return;

        }

        _slot = slot;

        for (var i = 0; i < StormSpots.Count; i++) {

            var storm = Probe.Storms[i];
            var random = new Random(HashCode.Combine(_settings.Seed, (long)slot, i));

            // A common thunderstorm flashes every twenty seconds or so, a great one several times as often.
            var perMinute = 2 + 14 * storm.W * storm.W;

            if (storm.W <= 0.05f || random.NextDouble() > perMinute / 600 || _flashes.Count == FlashVectors.Count) {

                continue;

            }

            _flashes.Add(Strike(body, Vector(storm), random));

        }

    }

    private LightningFlash Strike(CelestialBody body, double3 storm, Random random) {

        var east = double3.Normalize(double3.Cross(Math.Abs(storm.Y) < 0.9 ? double3.UnitY : double3.UnitX, storm));
        var north = double3.Cross(storm, east);
        var ground = random.NextDouble() < GroundShare;

        // Charge gathers where the cloud is 10 to 20 degrees below freezing.
        var source = Beside(3500) * (body.Radius + 5500 + 1800 * random.NextDouble());

        var end = ground
            ? Beside(5000) * (body.Radius + Math.Max(body.Terrain?.GroundHeight(storm) ?? 0, 0))
            : Beside(14000) * (body.Radius + 6500 + 4000 * random.NextDouble());

        return new LightningFlash(Time, (ulong)random.NextInt64(), source, end, storm, ground);

        double3 Beside(double reach) {

            var angle = random.NextDouble() * Math.Tau;
            var distance = reach * Math.Sqrt(random.NextDouble()) / body.Radius;

            return double3.Normalize(storm + (east * Math.Cos(angle) + north * Math.Sin(angle)) * distance);

        }

    }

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

        // A ball of dust 12 % bright, lit from the side the phase shows.
        var toMoon = (_system.StateAt(moon.Index, universalTime).Position - camera) / nearest;
        var phase = Math.Acos(Math.Clamp(double3.Dot(-toMoon, sun), -1, 1));
        var lambert = (Math.Sin(phase) + (Math.PI - phase) * Math.Cos(phase)) / Math.PI;
        var scale = 0.12 * (moon.Radius / nearest) * (moon.Radius / nearest) * lambert;

        MoonDirection = SpaceMath.ToFloat(toMoon);
        MoonIlluminance = SpaceMath.ToFloat(sunIlluminance * scale);

    }

    private CelestialBody? NearestCloudyBody(double3 camera, double universalTime) {

        CelestialBody? best = null;
        var nearest = double.MaxValue;

        foreach (var body in _system.Bodies) {

            var distance = (_system.StateAt(body.Index, universalTime).Position - camera).Length() / body.Radius;

            if (body.HasWeather && distance < nearest) {

                nearest = distance;
                best = body;

            }

        }

        return best;

    }

    private static double3 Vector(float4 v) => new(v.X, v.Y, v.Z);

}
