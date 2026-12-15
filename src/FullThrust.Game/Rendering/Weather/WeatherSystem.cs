using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Bodies;
using FullThrust.Core.Space;
using FullThrust.Core.Terrain;

namespace FullThrust.Game.Rendering.Weather;

public sealed class WeatherSystem {

    private const double LightningMinReach = 1200;
    private const double LightningMaxReach = 14000;

    private readonly CelestialSystem _system;
    private readonly FloatingOrigin _origin;

    private WeatherPreset _preset;
    private WeatherBiome? _forcedBiome;
    private StormArchetype? _forcedStorm;
    private WeatherRegime _regime;

    private double3 _regionCentre;
    private bool _regionPlaced;
    private double _lastTime = double.NaN;
    private double _flashSlot = double.NaN;
    private ulong _manualSeed = 1;

    public WeatherSystem(CelestialSystem system, FloatingOrigin origin, WeatherSettings settings) {

        _system = system;
        _origin = origin;
        Settings = settings;
        Model = new StormWeatherModel(settings.Seed);
        Lightning = new LightningModel();

        _preset = settings.Preset;
        _forcedBiome = settings.ForcedBiome;
        _forcedStorm = settings.ForcedStorm;
        _regime = WeatherRegime.For(_preset);

        HoursOffset = settings.HoursOffset;

    }

    public WeatherSettings Settings { get; }

    public StormWeatherModel Model { get; }

    public LightningModel Lightning { get; }

    public CelestialBody? Body { get; private set; }

    public double Time { get; private set; }

    public double HoursOffset { get; set; }

    public WeatherPreset Preset {

        get => _preset;

        set {

            if (_preset == value) {

                return;

            }

            _preset = value;
            _regime = WeatherRegime.For(value);
            ResetTransientSurface();
            MapDirty = true;

        }

    }

    public WeatherBiome? ForcedBiome {

        get => _forcedBiome;

        set {

            if (_forcedBiome == value) {

                return;

            }

            _forcedBiome = value;
            ResetTransientSurface();
            MapDirty = true;

        }

    }

    public StormArchetype? ForcedStorm {

        get => _forcedStorm;

        set {

            if (_forcedStorm == value) {

                return;

            }

            _forcedStorm = value;
            MapDirty = true;

        }

    }

    public WeatherRegime Regime => _regime;

    // Debug/UI override multipliers and toggles.
    public bool AutoLightning { get; set; } = true;
    public float LightningRateScale { get; set; } = 1.0f;
    public float WetnessOverride { get; set; } = -1.0f;
    public float PuddleOverride { get; set; } = -1.0f;
    public float WindScale { get; set; } = 1.0f;
    public float FogScale { get; set; } = 1.0f;
    public float StormIntensityScale { get; set; } = 1.0f;
    public float PuddleScale { get; set; } = 1.0f;

    public bool MapDirty { get; internal set; }

    // GPU-readback state from weather_probe.comp.
    public float4 Local { get; internal set; }
    public float4 Nearby { get; internal set; }
    public float4 LocalStorm { get; internal set; }
    public float4 LocalClimate { get; internal set; }

    // Derived local telemetry.
    public WeatherBiome CurrentBiome { get; private set; } = WeatherBiome.TemperateContinental;
    public float TemperatureC { get; private set; } = 15.0f;
    public float Humidity { get; private set; } = 0.55f;
    public float FogExtinction { get; private set; }
    public float FogHeight { get; private set; } = 300.0f;
    public float3 FogTint { get; private set; } = new(0.88f, 0.91f, 0.95f);

    public float DustFraction { get; private set; }
    public float SnowFraction { get; private set; }

    public float Wetness { get; private set; }
    public float PuddleFill { get; private set; }
    public float DynamicSnowCover { get; private set; }
    public float DustFilm { get; private set; }

    public float3 Wind { get; private set; }
    public float Gustiness { get; private set; }
    public float3 UpperShear { get; private set; } = new(1, 0, 0);
    public float UpperShearSpeed { get; private set; } = 24.0f;

    public double Altitude { get; private set; }
    public float RainRate => Local.W * (1.0f - SnowFraction) * (1.0f - DustFraction);
    public float SnowRate => Local.W * SnowFraction;
    public float DustRate => Math.Max(DustFraction * Math.Clamp(Wind.Length() / 16.0f, 0.0f, 1.0f), Local.W * DustFraction);
    public float PrecipitationRate => Local.W;

    public float Visibility => FogExtinction > 1e-6f ? 3.912f / FogExtinction : float.PositiveInfinity;

    public doubleQuat WeatherFrame { get; private set; } = doubleQuat.Identity;
    public double3 RegionCentre => _regionCentre;
    public double RegionStrength => (_preset == WeatherPreset.Auto && _forcedStorm is null) || !_regionPlaced ? 0 : 1;

    public float3 MoonDirection { get; private set; } = float3.UnitY;
    public float3 MoonIlluminance { get; private set; }

    public double3 LastCameraWorld { get; private set; }
    public double LastUniversalTime { get; private set; }

    public void CenterRegionOnCamera() {

        if (Body is null) {

            return;

        }

        var centre = _system.StateAt(Body.Index, LastUniversalTime).Position;
        var local = WeatherFrame * (LastCameraWorld - centre);

        if (local.LengthSquared() > 1e-6) {

            _regionCentre = double3.Normalize(local);
            _regionPlaced = true;
            MapDirty = true;

        }

    }

    public void TriggerLightning(LightningKind? preferredKind = null) {

        if (Body is not { Clouds: not null } body) {

            return;

        }

        var centre = _system.StateAt(body.Index, LastUniversalTime).Position;
        var relative = LastCameraWorld - centre;
        var local = WeatherFrame * relative;

        if (local.LengthSquared() < 1e-6) {

            return;

        }

        var up = double3.Normalize(local);

        SpawnBolt(centre, body, up, _manualSeed++ * 7919ul + (ulong)(Time * 1000), preferredKind);

    }

    public void Update(double3 camera, double universalTime, double3 sunIlluminance) {

        LastCameraWorld = camera;
        LastUniversalTime = universalTime;

        Time = universalTime + HoursOffset * 3600;
        Model.Update(Time);
        Lightning.Prune(Time);

        UpdateMoon(camera, universalTime, sunIlluminance);

        Body = NearestCloudyBody(camera, universalTime);

        if (Body is not { Clouds: { } clouds } body) {

            Wind = default;
            FogExtinction = 0;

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
        var altitude = relative.Length() - body.Radius;

        Altitude = altitude;

        if (!_regionPlaced) {

            _regionCentre = up;
            _regionPlaced = true;

        }

        var region = RegionWeight(up);
        var dt = double.IsNaN(_lastTime) ? 0.0 : Math.Clamp(Time - _lastTime, 0.0, 30.0);

        _lastTime = Time;

        UpdateBiomeAndClimate(body, up, latitude, altitude, region);
        UpdateWind(turn, up, latitude, longitude, region);
        UpdateSurfaceAndFog(region, dt);
        UpdateLightning(centre, body, up, altitude, region);

    }

    // Converts a body-fixed point on Body into current render-local space so lightning stays locked to rotating ground and clouds.
    public float3 BoltPointToLocal(LightningBolt bolt, double3 bodyPoint) {

        var body = _system.Bodies[bolt.BodyIndex];
        var centre = _system.StateAt(body.Index, LastUniversalTime).Position;
        var world = centre + body.RotationAt(LastUniversalTime) * bodyPoint;

        return _origin.ToLocal(world);

    }

    public void AddLightningLights(PointLights lights) {

        var bolts = Lightning.ActiveBolts;

        for (var i = 0; i < bolts.Count; i++) {

            var bolt = bolts[i];
            var flash = bolt.EvaluateFlash(Time);

            if (flash <= 0.02f) {

                continue;

            }

            var originLocal = BoltPointToLocal(bolt, bolt.GlowOriginBody);
            var intensity = bolt.CoreColor * (flash * 2.8e9f);

            lights.Add(originLocal, 380.0f, intensity);

            if (bolt.Kind == LightningKind.CloudToGround && flash > 0.15f) {

                var impactLocal = BoltPointToLocal(bolt, bolt.GroundImpactBody);

                lights.Add(impactLocal, 120.0f, bolt.CoreColor * (flash * 6.5e8f));

            }

        }

    }

    public void FillLightningState(ref WeatherState state) {

        var bolts = Lightning.ActiveBolts;
        var count = 0;

        for (var i = 0; i < LightningModel.MaxBolts; i++) {

            if (i < bolts.Count) {

                var bolt = bolts[i];
                var flash = bolt.EvaluateFlash(Time);
                var pos = BoltPointToLocal(bolt, bolt.GlowOriginBody);
                var radius = bolt.Kind == LightningKind.AnvilCrawler ? 7500.0f : bolt.Kind == LightningKind.Intracloud ? 5500.0f : 4200.0f;

                state.LightningPos[i] = new float4(pos, flash);
                state.LightningColor[i] = new float4(bolt.CoronaColor * (flash * 140000.0f), radius);

                if (flash > 0.01f) {

                    count++;

                }

            } else {

                state.LightningPos[i] = default;
                state.LightningColor[i] = default;

            }

        }

        state.Keyframe.W = count;

    }

    public float4 ActiveRegionWeather() {

        var r = _regime;
        var intensity = Math.Clamp(StormIntensityScale, 0.25f, 2.0f);

        if (_forcedStorm is { } storm && _preset == WeatherPreset.Auto) {

            return storm switch {

                StormArchetype.ToweringCumulus => new float4(0.62f, 0.65f, 0.94f, 0.4f),
                StormArchetype.Multicell => new float4(0.86f, 0.92f, 0.88f, 0.78f),
                StormArchetype.Supercell => new float4(0.84f, 1.0f, 0.96f, 0.92f),
                StormArchetype.SquallLine => new float4(0.92f, 0.92f, 0.8f, 0.84f),
                StormArchetype.TropicalCyclone => new float4(0.98f, 1.0f, 0.84f, 0.95f),
                StormArchetype.BlizzardFront => new float4(0.96f, 0.58f, 0.25f, 0.55f),
                StormArchetype.DustHaboob => new float4(0.36f, 0.35f, 0.45f, 0.25f),
                _ => new float4(0.35f, 0.25f, 0.8f, 0.2f),

            };

        }

        return new float4((float)r.Cover, (float)Math.Clamp(r.Depth * intensity, 0, 1), (float)r.Cumuliform, (float)r.Cirrus);

    }

    public float4 ActiveRegionStorm() {

        var r = _regime;
        var intensity = Math.Clamp(StormIntensityScale, 0.25f, 2.0f);

        if (_forcedStorm is { } storm && _preset == WeatherPreset.Auto) {

            return storm switch {

                StormArchetype.ToweringCumulus => new float4(0.25f, 0.58f, 0.12f, 0.42f) * intensity,
                StormArchetype.Multicell => new float4(0.82f, 0.86f, 0.62f, 0.88f) * intensity,
                StormArchetype.Supercell => new float4(1.0f, 1.0f, 0.95f, 1.0f) * intensity,
                StormArchetype.SquallLine => new float4(0.8f, 0.88f, 1.0f, 0.95f) * intensity,
                StormArchetype.TropicalCyclone => new float4(0.95f, 0.95f, 0.7f, 1.0f) * intensity,
                StormArchetype.BlizzardFront => new float4(0.2f, 0.45f, 0.3f, 0.92f) * intensity,
                StormArchetype.DustHaboob => new float4(0.1f, 0.25f, 0.65f, 0.82f) * intensity,
                _ => default,

            };

        }

        return new float4(
            (float)Math.Clamp(r.Anvil * intensity, 0, 1),
            (float)Math.Clamp(r.StormCore * intensity, 0, 1),
            (float)Math.Clamp(r.ShelfCloud * intensity, 0, 1),
            (float)Math.Clamp(r.Precipitation * intensity, 0, 1));

    }

    public StormArchetype ActiveArchetype() {

        if (_forcedStorm is { } forced) {

            return forced;

        }

        if (_preset != WeatherPreset.Auto) {

            return _regime.Archetype;

        }

        if (LocalStorm.Y > 0.72f && LocalStorm.X > 0.65f) {

            return StormArchetype.Supercell;

        }

        if (LocalStorm.Z > 0.65f) {

            return StormArchetype.SquallLine;

        }

        if (SnowFraction > 0.65f && Local.W > 0.35f) {

            return StormArchetype.BlizzardFront;

        }

        if (DustFraction > 0.55f && Wind.Length() > 11.0f) {

            return StormArchetype.DustHaboob;

        }

        if (LocalStorm.Y > 0.4f) {

            return StormArchetype.Multicell;

        }

        if (Local.Z > 0.5f && Local.Y > 0.65f) {

            return StormArchetype.ToweringCumulus;

        }

        return StormArchetype.None;

    }

    private void ResetTransientSurface() {

        // Changing presets or forcing a biome should immediately clear leftover snow/puddles from the previous regime.
        Wetness = (float)_regime.Wetness;
        PuddleFill = (float)_regime.Puddles;
        DynamicSnowCover = (float)(_regime.SnowBias * 0.65);
        DustFilm = (float)(_regime.DustDensity * 0.85);

    }

    private void UpdateBiomeAndClimate(CelestialBody body, double3 weatherUp, double latitudeRad, double altitude, double region) {

        var latDeg = latitudeRad * 180 / Math.PI;
        var hasProbe = LocalClimate.X != 0 || LocalClimate.Y != 0 || LocalClimate.Z != 0;
        var moisture = hasProbe ? (double)LocalClimate.Z : 0.5;
        var surfaceTemp = hasProbe ? (double)LocalClimate.Y : Climate.SeaLevelTemperature(weatherUp);
        var dustPot = hasProbe ? (double)LocalClimate.W : 0.0;
        var landShare = 1.0;
        var groundElevation = Math.Max(altitude, 0.0);

        if (body.Terrain is PlanetTerrain terrain) {

            var offsetRad = (body.Clouds?.WeatherLongitudeDeg ?? 0) * Math.PI / 180;
            var bodyDir = doubleQuat.CreateFromAxisAngle(double3.UnitY, offsetRad) * weatherUp;
            var height = terrain.Landmass.Sample(LandmassChannel.Height, bodyDir);

            groundElevation = Math.Max(height, 0);
            landShare = height > 0 ? 1.0 : 0.0;
            moisture = terrain.Climate is not null ? terrain.Climate.Moisture(bodyDir) : 0.5;
            surfaceTemp = Climate.Temperature(bodyDir, groundElevation);
            dustPot = BiomeClassifier.DustPotential(latDeg, surfaceTemp, moisture, landShare);

        }

        var cameraTemp = surfaceTemp - 0.0065 * Math.Max(altitude - groundElevation, 0.0);

        CurrentBiome = _forcedBiome ?? BiomeClassifier.Classify(latDeg, groundElevation, surfaceTemp, moisture, landShare);

        var profile = BiomeClimateProfile.For(CurrentBiome);

        if (_forcedBiome is not null) {

            dustPot = profile.DustPropensity;

            if (_forcedBiome == WeatherBiome.PolarTundra) {

                cameraTemp = -14.0;
                surfaceTemp = -14.0;

            } else if (_forcedBiome == WeatherBiome.AlpineHighland) {

                cameraTemp = -6.0;
                surfaceTemp = -4.0;

            } else if (_forcedBiome == WeatherBiome.AridDesert) {

                cameraTemp = 34.0;
                surfaceTemp = 36.0;

            } else if (_forcedBiome == WeatherBiome.EquatorialRainforest) {

                cameraTemp = 28.0;
                surfaceTemp = 28.0;

            }

        }

        TemperatureC = (float)cameraTemp;

        // Snow only occurs below ~1.5 C at the ground surface, unless explicitly forced by a Blizzard preset.
        var tempSnow = 1.0 - SmoothStep(-2.5, 1.5, surfaceTemp);
        var biomeSnow = tempSnow * Math.Max(0.4, profile.SnowTendency);
        var presetSnow = _regime.SnowBias * region;

        SnowFraction = (float)Math.Clamp(Math.Max(biomeSnow, presetSnow), 0.0, 1.0);

        var windSpeed = Wind.Length();
        var biomeDust = dustPot * SmoothStep(8.0, 18.0, windSpeed) * (1.0 - Math.Clamp(Wetness, 0.0, 1.0));
        var presetDust = _regime.DustDensity * region;

        DustFraction = (float)Math.Clamp(Math.Max(biomeDust, presetDust) * (1.0 - SnowFraction), 0.0, 1.0);

        var climateHumidity = double.Lerp(profile.HumidityFloor, profile.HumidityCeiling, Math.Clamp(Local.X * 0.7 + Local.W * 0.5, 0.0, 1.0));

        Humidity = (float)Math.Clamp(double.Lerp(climateHumidity, _regime.Humidity, region), 0.08, 0.99);

    }

    private void UpdateWind(doubleQuat turn, double3 weatherUp, double latitude, double longitude, double region) {

        var profile = BiomeClimateProfile.For(CurrentBiome);
        var flow = Model.WindAt(latitude, longitude) * profile.WindScale;
        var east = new double3(-Math.Sin(longitude), 0, -Math.Cos(longitude));
        var north = double3.Cross(weatherUp, east);
        var speed = flow.Length();

        if (region > 0 && _regime.WindSpeed > 0 && speed > 1e-3) {

            flow *= double.Lerp(1.0, _regime.WindSpeed / speed, region);

        }

        flow *= Math.Clamp(WindScale, 0.0f, 3.0f);

        // Storm downdrafts add turbulent gustiness near intense convective cells.
        var stormBoost = 1.0 + 0.45 * LocalStorm.Y + 0.35 * LocalStorm.Z;

        flow *= stormBoost;

        var world = turn * (east * flow.X + north * flow.Y);

        Wind = new float3((float)world.X, (float)world.Y, (float)world.Z);
        Gustiness = (float)Math.Clamp(flow.Length() / 22.0 + LocalStorm.Y * 0.45 + LocalStorm.Z * 0.35, 0.0, 1.0);

        var shear2 = StormWeatherModel.UpperShear(latitude);
        var shearWeather = east * shear2.X + north * shear2.Y;

        UpperShear = new float3((float)shearWeather.X, (float)shearWeather.Y, (float)shearWeather.Z);
        UpperShearSpeed = (float)(18.0 + 18.0 * Math.Exp(-Math.Pow((Math.Abs(latitude) * 180 / Math.PI - 40.0) / 16.0, 2.0)));

    }

    private void UpdateSurfaceAndFog(double region, double dt) {

        var profile = BiomeClimateProfile.For(CurrentBiome);
        var precip = Math.Max(Local.W, Nearby.X * 0.45f);
        var liquidRain = precip * (1.0f - SnowFraction) * (1.0f - DustFraction);

        // Wetness rises quickly in liquid rain and dries slowly depending on biome warmth & aridity.
        var drySeconds = CurrentBiome == WeatherBiome.AridDesert ? 900.0 : 5400.0;
        var targetWet = Math.Max(_regime.Wetness * region * (1.0 - SnowFraction) * (1.0 - DustFraction), Math.Min(liquidRain * 1.65, 1.0));
        var decayedWet = Wetness * Math.Exp(-dt / drySeconds);

        Wetness = WetnessOverride >= 0.0f
            ? Math.Clamp(WetnessOverride, 0.0f, 1.0f)
            : (float)Math.Clamp(Math.Max(targetWet, decayedWet), 0.0, 1.0);

        // Puddles fill more slowly than surface dampening and persist in flat hollows after heavy rain.
        var targetPuddle = Math.Max(_regime.Puddles * region * (1.0 - SnowFraction) * (1.0 - DustFraction), Math.Clamp((liquidRain - 0.12) * 1.35 * profile.PuddleRetention, 0.0, 1.0));
        var puddleFillRate = dt > 0 ? 1.0 - Math.Exp(-dt / 45.0) : 1.0;
        var puddleDrain = Math.Exp(-dt / (drySeconds * 0.7));

        if (PuddleOverride >= 0.0f) {

            PuddleFill = Math.Clamp(PuddleOverride, 0.0f, 1.0f);

        } else if (targetPuddle > PuddleFill) {

            PuddleFill = (float)Math.Clamp(double.Lerp(PuddleFill, targetPuddle, puddleFillRate), 0.0, 1.0);

        } else {

            PuddleFill = (float)Math.Clamp(Math.Max(targetPuddle, PuddleFill * puddleDrain), 0.0, 1.0);

        }

        var targetSnow = Math.Clamp(SnowRate * 1.1 + _regime.SnowBias * region * 0.65, 0.0, 1.0);

        // Warm air melts transient snow quickly; freezing air retains it slowly.
        var meltSeconds = SnowFraction > 0.2f ? 1800.0 : 4.0;

        DynamicSnowCover = targetSnow > DynamicSnowCover
            ? (float)Math.Clamp(double.Lerp(DynamicSnowCover, targetSnow, dt > 0 ? 1.0 - Math.Exp(-dt / 12.0) : 1.0), 0.0, 1.0)
            : (float)Math.Clamp(Math.Max(targetSnow, DynamicSnowCover * Math.Exp(-dt / meltSeconds)), 0.0, 1.0);

        DustFilm = (float)Math.Clamp(DustFraction * 0.85, 0.0, 1.0);

        // Biome-specific atmospheric fog: coastal advection mist, blizzard whiteout, desert dust storm, or rain haze.
        var fogDensity = _regime.FogDensity * region;
        var fogHeight = Math.Max(_regime.FogHeight, 120.0);

        if (CurrentBiome is WeatherBiome.CoastalShelf or WeatherBiome.TemperateMaritime && Humidity > 0.84f && Wind.Length() < 8.5f) {

            var coastalMist = profile.FogPropensity * SmoothStep(0.84, 0.97, Humidity) * 0.0014;

            if (coastalMist > fogDensity) {

                fogDensity = coastalMist;
                fogHeight = 160.0;

            }

        }

        if (SnowRate > 0.1f) {

            var blizzardFog = 0.0018 * SnowRate * (0.6 + 0.4 * Gustiness);

            if (blizzardFog > fogDensity) {

                fogDensity = blizzardFog;
                fogHeight = 460.0;

            }

        } else if (DustFraction > 0.1f) {

            var dustFog = 0.0016 * DustFraction * (0.55 + 0.45 * Gustiness);

            if (dustFog > fogDensity) {

                fogDensity = dustFog;
                fogHeight = 520.0;

            }

        } else if (liquidRain > 0.1f) {

            var rainFog = 0.00015 * liquidRain;

            if (rainFog > fogDensity) {

                fogDensity = rainFog;
                fogHeight = 1400.0;

            }

        }

        FogExtinction = (float)(fogDensity * Math.Clamp(FogScale, 0.0f, 3.0f));
        FogHeight = (float)fogHeight;

        var rainTint = new float3(0.82f, 0.86f, 0.92f);
        var snowTint = new float3(0.92f, 0.95f, 1.0f);
        var dustTint = new float3(0.86f, 0.67f, 0.46f);

        var tint = float3.Lerp(rainTint, snowTint, SnowFraction);

        FogTint = float3.Lerp(tint, dustTint, DustFraction);

    }

    private void UpdateLightning(double3 centre, CelestialBody body, double3 up, double altitude, double region) {

        if (!AutoLightning || altitude > 65000) {

            return;

        }

        var profile = BiomeClimateProfile.For(CurrentBiome);
        var presetRate = _regime.LightningRate * region;
        var convective = Math.Clamp((LocalStorm.W - 0.15) * 1.4, 0.0, 1.0) * Math.Clamp(LocalStorm.Y + LocalStorm.X * 0.5, 0.0, 1.0);
        var stormRate = convective * 18.0 * profile.LightningScale * StormIntensityScale;
        var rate = Math.Max(presetRate, stormRate) * Math.Clamp(LightningRateScale, 0.0f, 5.0f);

        var slot = Math.Floor(Time * 10);

        if (rate <= 0 || slot == _flashSlot) {

            return;

        }

        _flashSlot = slot;

        var roll = Hash(slot, 1);

        if (roll >= rate / 600.0) {

            return;

        }

        var seed = (ulong)(long)slot * 0x9E3779B97F4A7C15ul ^ (ulong)Settings.Seed * 0xD1B54A32D192ED03ul;

        SpawnBolt(centre, body, up, seed, null);

    }

    private void SpawnBolt(double3 centre, CelestialBody body, double3 up, ulong seed, LightningKind? forcedKind) {

        var angle = LightningBolt.HashUnit(seed, 2) * Math.Tau;
        var reach = LightningMinReach + (LightningMaxReach - LightningMinReach) * Math.Sqrt(LightningBolt.HashUnit(seed, 3));
        var refAxis = Math.Abs(up.Y) < 0.9 ? double3.UnitY : double3.UnitX;
        var east = double3.Normalize(double3.Cross(refAxis, up));
        var north = double3.Cross(up, east);
        var offset = (east * Math.Cos(angle) + north * Math.Sin(angle)) * reach;
        var spotDir = double3.Normalize(up * body.Radius + offset);
        var toWorld = doubleQuat.Conjugate(WeatherFrame);

        var kindRoll = LightningBolt.HashUnit(seed, 4);
        var kind = forcedKind ?? (kindRoll < 0.55
            ? LightningKind.CloudToGround
            : kindRoll < 0.85
                ? LightningKind.Intracloud
                : LightningKind.AnvilCrawler);

        var baseAlt = Math.Max(Nearby.Z, 1100.0);
        var topAlt = Math.Max(Nearby.W, baseAlt + 4500.0);
        var startHeight = kind == LightningKind.AnvilCrawler
            ? Math.Clamp(topAlt * 0.76, 6500.0, 10500.0)
            : baseAlt + 1200.0 + 2600.0 * LightningBolt.HashUnit(seed, 5);

        var offsetRad = (body.Clouds?.WeatherLongitudeDeg ?? 0) * Math.PI / 180;
        var weatherToBody = doubleQuat.CreateFromAxisAngle(double3.UnitY, offsetRad);
        double3 endLocal;

        if (kind == LightningKind.CloudToGround) {

            var groundAlt = 0.0;

            if (body.Terrain is PlanetTerrain terrain) {

                var bodyDir = weatherToBody * spotDir;

                groundAlt = Math.Max(terrain.GroundHeight(bodyDir), 0.0);

            }

            var driftAngle = LightningBolt.HashUnit(seed, 6) * Math.Tau;
            var drift = (east * Math.Cos(driftAngle) + north * Math.Sin(driftAngle)) * (250.0 + 650.0 * LightningBolt.HashUnit(seed, 7));
            var hitDir = double3.Normalize(spotDir * body.Radius + drift);

            endLocal = hitDir * (body.Radius + groundAlt);

        } else {

            var arcAngle = LightningBolt.HashUnit(seed, 6) * Math.Tau;
            var arcSpan = kind == LightningKind.AnvilCrawler ? 3600.0 + 4800.0 * LightningBolt.HashUnit(seed, 7) : 1800.0 + 3200.0 * LightningBolt.HashUnit(seed, 7);
            var endDir = double3.Normalize(spotDir * body.Radius + (east * Math.Cos(arcAngle) + north * Math.Sin(arcAngle)) * arcSpan);
            var endHeight = startHeight + (LightningBolt.HashUnit(seed, 8) - 0.45) * 1800.0;

            endLocal = endDir * (body.Radius + Math.Max(endHeight, baseAlt + 400.0));

        }

        // Store bolt geometry in body-fixed coordinates so it remains strictly pinned to the planet's surface and storm cell as the planet rotates.
        var startBody = weatherToBody * (spotDir * (body.Radius + startHeight));
        var endBody = weatherToBody * endLocal;
        var bodyUp = double3.Normalize(weatherToBody * spotDir);

        Lightning.Spawn(Time, seed, kind, startBody, endBody, bodyUp, body.Index);

    }

    private double RegionWeight(double3 up) {

        if (RegionStrength <= 0) {

            return 0;

        }

        var angle = Math.Acos(Math.Clamp(double3.Dot(up, _regionCentre), -1, 1));
        var t = Math.Clamp((angle - Settings.RegionRadius) / (Settings.RegionRadius * 0.8), 0, 1);

        return 1 - t * t * (3 - 2 * t);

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

    private static double SmoothStep(double edge0, double edge1, double x) {

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);

        return t * t * (3.0 - 2.0 * t);

    }

}
