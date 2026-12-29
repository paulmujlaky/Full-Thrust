using Brutal.Numerics;
using FullThrust.Core.Effects;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Flight.Exhaust;

// Fuel left in engines as they stop: thrown out of the bells alight, then burning out on its own wherever the air takes it.
public sealed partial class ExhaustSystem {

    // How bright it is next to what a pad throws back.
    private const float AftFire = 1.8f;

    // Seconds for which a stopping engine spills fuel, and seconds each pocket of it burns.
    private const double SpillSeconds = 0.45;
    private const double ShortestFire = 1.2;
    private const double LongestFire = 2.2;

    private const int FewestFlames = 8;
    private const int MostFlames = 22;
    private const int FlameRoom = 32;

    // Share of its speed next to the air that a pocket loses a second at sea level, and hull radii a second at which its heat lifts it.
    private const double FireDrag = 3;
    private const double FireRise = 4.8;

    // Seconds until its heat lifts it in full, so that it is still pushed well clear of the bells.
    private const double LiftSeconds = 0.5;

    // Hull radii from the bells over which fire left behind thins out of sight.
    private const double FireSight = 14;

    // Seconds in one frame past which the time between was skipped.
    private const double SkippedStep = 0.25;

    // Offset from the vessel's centre of mass in world axes, and moving relative to it.
    private struct Flame {

        public Vessel Vessel;
        public int Stage;

        public double3 Position;
        public double3 Velocity;

        // The way it goes round the hull when it is thrown straight at the middle.
        public double3 Stray;

        public double Radius;
        public double Age;
        public double Life;
        public float Heat;
        public float Seed;

        // Render-local place last frame.
        public float3 Last;
        public bool Drawn;

    }

    // How a vessel moved since last frame; the middle is its centre of mass in its own frame, which jumps as stages part.
    private readonly record struct Carrier(double3 Velocity, double3 Acceleration, double3 Middle);

    private readonly List<Flame> _flames = [];
    private readonly Random _fireRandom = new(3);

    private Dictionary<Vessel, Carrier> _carriers = [];
    private Dictionary<Vessel, Carrier> _carried = [];

    private void BurnAftFires(double deltaTime, double universalTime) {

        if (deltaTime > SkippedStep) {

            _flames.Clear();
            _carriers.Clear();

        }

        if (_step > 0) {

            FollowCarriers();
            MoveFlames(universalTime);
            SpillFuel();

        }

        if (!Debug.ShowImpingementLayer || _flames.Count == 0) {

            return;

        }

        foreach (var vessel in _simulation.Vessels) {

            for (var s = 0; s < vessel.Stages.Length; s++) {

                if (vessel.Stages[s]) {

                    EmitFlames(vessel, s);

                }

            }

        }

    }

    private void FollowCarriers() {

        (_carriers, _carried) = (_carried, _carriers);
        _carriers.Clear();

        foreach (var vessel in _simulation.Vessels) {

            var middle = doubleQuat.Conjugate(vessel.Rotation) * (vessel.CenterOfMass - vessel.Position);
            var pulled = vessel.Environment.Gravity;

            if (_carried.TryGetValue(vessel, out var before)) {

                // Fixed steps and frames do not line up, so it is smoothed.
                pulled = before.Acceleration + ((vessel.Velocity - before.Velocity) / _step - before.Acceleration) * (1 - Math.Exp(-_step / 0.12));

            }

            _carriers[vessel] = new Carrier(vessel.Velocity, pulled, middle);

        }

    }

    private void MoveFlames(double universalTime) {

        for (var i = _flames.Count - 1; i >= 0; i--) {

            var flame = _flames[i];

            flame.Age += _step;

            if (flame.Age >= flame.Life || !Carry(ref flame)) {

                _flames.RemoveAt(i);

                continue;

            }

            Drive(ref flame, universalTime);
            _flames[i] = flame;

        }

    }

    // Keeps a flame where it is as its vessel's centre of mass shifts or its stage goes its own way.
    private bool Carry(ref Flame flame) {

        var vessel = flame.Vessel;

        if (_carriers.TryGetValue(vessel, out var now) && _carried.TryGetValue(vessel, out var before)) {

            flame.Position -= vessel.Rotation * (now.Middle - before.Middle);

        }

        if (_carriers.ContainsKey(vessel) && vessel.Stages[flame.Stage]) {

            return true;

        }

        foreach (var other in _simulation.Vessels) {

            if (other == vessel || other.Vehicle != vessel.Vehicle || other.Spawn != vessel.Spawn || !other.Stages[flame.Stage]) {

                continue;

            }

            flame.Position += vessel.CenterOfMass - other.CenterOfMass;
            flame.Velocity += vessel.Velocity - other.Velocity;
            flame.Vessel = other;

            return true;

        }

        return false;

    }

    // Slowed by the air and swept along with it, lifted by its own heat, and turned aside by the hull and the ground.
    private void Drive(ref Flame flame, double universalTime) {

        var vessel = flame.Vessel;
        var stage = vessel.Vehicle.Stages[flame.Stage];
        var environment = vessel.Environment;
        var hull = stage.Radius;
        var up = vessel.Rotation * double3.UnitY;
        var sky = -double3.Normalize(environment.Gravity);
        var foot = vessel.Position + vessel.Rotation * stage.Origin - vessel.CenterOfMass;

        var offset = flame.Position - foot;
        var height = double3.Dot(offset, up);
        var side = offset - up * height;
        var apart = side.Length();
        var outward = apart > hull * 0.05 ? side / apart : flame.Stray;

        var air = -environment.AirVelocity;
        var streaming = double3.Dot(air, up);

        // Air stops under a stage that falls on its engines and leaves round the rim; behind one that climbs it hangs back.
        var covered = Math.Exp(Math.Min(height, 0) / hull * 1.2) * (1 - Smooth((float)((apart / hull - 0.9) / 0.5)));

        air = streaming > 0
            ? air + (outward * 0.8 - up) * (streaming * covered)
            : air * (1 - 0.7 * covered);

        var thickness = Math.Clamp(environment.Air.Density / EngineDefinition.SeaLevelDensity, 0.1, 1.2);

        flame.Velocity += (air - flame.Velocity) * (1 - Math.Exp(-FireDrag * thickness * _step));
        flame.Velocity += (sky * (FireRise * FireDrag * hull * Smooth((float)(flame.Age / LiftSeconds))) - _carriers[vessel].Acceleration) * _step;

        var rising = double3.Dot(flame.Velocity, up);

        if (rising > 0 && apart < hull) {

            flame.Velocity += (outward - up) * (rising * Smooth((float)(height / hull + 1) / 0.7f) * (1 - Math.Exp(-6 * _step)));

        }

        flame.Position += flame.Velocity * _step;
        flame.Radius *= 1 + 0.75 * _step;

        var need = hull + flame.Radius * 0.35 - apart;

        if (height > -0.15 * hull && need > 0) {

            var inward = Math.Min(double3.Dot(flame.Velocity, outward), 0);

            flame.Position += outward * Math.Min(need, (4 + 2 * hull) * _step);
            flame.Velocity -= outward * inward;

        }

        var sunk = FloorOf(vessel, flame.Position, sky, universalTime) + flame.Radius * 0.45 - double3.Dot(flame.Position, sky);

        if (sunk > 0) {

            var falling = Math.Max(-double3.Dot(flame.Velocity, sky), 0);

            flame.Position += sky * sunk;
            flame.Velocity += (sky + outward * 0.8) * falling;

        }

    }

    // Height of the ground, or of what stands on it, under a place near a vessel, from its centre of mass.
    private double FloorOf(Vessel vessel, double3 position, double3 sky, double universalTime) {

        var environment = vessel.Environment;
        var floor = -environment.GroundAltitude;

        if (environment.GroundAltitude > 1000) {

            return floor;

        }

        var place = _bodies.WorldToBodyFixed(environment.Body, vessel.CenterOfMass + position, universalTime);

        LandingSpot? deck = _simulation.PadAt(environment.Body, place);

        deck ??= _simulation.DeckAt(environment.Body, place);

        if (deck is null) {

            return floor;

        }

        var local = deck.ToPad(place);

        // Looked for from higher up, or what sank into it within a frame would fall through.
        return deck.SurfaceBelow(local + double3.UnitY * 2) is { } top ? Math.Max(floor, double3.Dot(position, sky) + top - local.Y) : floor;

    }

    private void SpillFuel() {

        foreach (var vessel in _simulation.Vessels) {

            for (var s = 0; s < vessel.Stages.Length; s++) {

                if (vessel.Stages[s]) {

                    SpillFuel(vessel, s);

                }

            }

        }

    }

    private void SpillFuel(Vessel vessel, int stageIndex) {

        var stage = vessel.Vehicle.Stages[stageIndex];
        var spilled = 0.0;

        foreach (var e in stage.Engines) {

            spilled += SpilledBy(vessel, e);

        }

        if (spilled <= 1e-6) {

            return;

        }

        var burning = 0;

        foreach (var flame in _flames) {

            burning += flame.Vessel == vessel && flame.Stage == stageIndex ? 1 : 0;

        }

        var hull = stage.Radius;
        var size = Math.Min(Math.Sqrt(spilled * 3) / hull, 1);
        var births = double.Lerp(FewestFlames, MostFlames, size) / SpillSeconds * _step + _fireRandom.NextDouble();

        for (var n = (int)births; n > 0 && burning < FlameRoom; n--, burning++) {

            var pick = _fireRandom.NextDouble() * spilled;
            var source = -1;

            foreach (var e in stage.Engines) {

                var share = SpilledBy(vessel, e);

                if (share <= 0) {

                    continue;

                }

                source = e;
                pick -= share;

                if (pick <= 0) {

                    break;

                }

            }

            var (exit, axis) = BellOf(vessel, source);
            var across = vessel.Vehicle.Engines[source].Engine.Data.ExitDiameter * 0.5;
            var angle = Between(0, Math.Tau);
            var right = double3.Normalize(double3.Cross(axis, vessel.Rotation * double3.UnitZ));
            var aside = right * Math.Cos(angle) + double3.Cross(axis, right) * Math.Sin(angle);

            // The last of it leaves with less and less behind it.
            var push = hull * (1.3 + 1.7 * Math.Sqrt(size)) * FireDrag * (1 - 0.5 * vessel.Engines[source].Clock / SpillSeconds) * Between(0.6, 1.15);
            var age = _fireRandom.NextDouble() * _step;
            var velocity = axis * push + aside * (push * Between(0, 0.22));

            _flames.Add(new Flame {

                Vessel = vessel,
                Stage = stageIndex,
                Position = exit - vessel.CenterOfMass + aside * (across * 0.4) + velocity * age,
                Velocity = velocity,
                Stray = aside,
                Radius = Math.Max(hull * (0.20 + 0.22 * size) * Between(0.8, 1.25), across * 0.6),
                Age = age,
                Life = Between(ShortestFire, LongestFire),
                Heat = (float)(0.5 + 0.5 * size),
                Seed = (float)_fireRandom.NextDouble(),

            });

        }

    }

    // How much fuel an engine that has just stopped still lets out, by the size of its bell.
    private static double SpilledBy(Vessel vessel, int engine) {

        ref readonly var state = ref vessel.Engines[engine];

        if (state.Phase is EnginePhase.Starting or EnginePhase.Running || state.Cut <= 0 || state.Clock >= SpillSeconds || vessel.Vehicle.Engines[engine].Engine.Solid) {

            return 0;

        }

        var across = vessel.Vehicle.Engines[engine].Engine.Data.ExitDiameter * 0.5;

        return state.Cut * state.Throttle * across * across;

    }

    private double Between(double least, double most) => double.Lerp(least, most, _fireRandom.NextDouble());

    private void EmitFlames(Vessel vessel, int stageIndex) {

        var stage = vessel.Vehicle.Stages[stageIndex];

        if (stage.Engines.Length == 0 || _volumeCount >= MaxVolumes) {

            return;

        }

        var engine = vessel.Vehicle.Engines[stage.Engines[0]].Engine;
        var thinning = Debug.OverrideAtmosphere ? Debug.AtmosphereThinning : (float)engine.Thinning(ResolveAmbientPressure(vessel), 1);

        // It needs air to burn in.
        var fed = 1.0f - Smooth((thinning - 0.12f) / 0.35f);

        if (fed < 0.003f) {

            return;

        }

        var radius = (float)stage.Radius;
        var up = vessel.Rotation * double3.UnitY;
        var foot = vessel.Position + vessel.Rotation * stage.Origin;
        var firstLayer = _layerCount;
        var length = radius;
        var spread = 0.0f;
        var layerRadius = radius;
        var ignored = float2.Zero;
        var hasExtinction = false;

        PushEffectLayers(_engineEffects[engine.Data], ExhaustLayerScope.Impingement, 1.0f, thinning, 0.0f, 1.0f, radius, radius * 5, 0.0f, 1.0f, ref length, ref spread, ref layerRadius, ref ignored, ref hasExtinction, default);

        var firstFlame = _layerCount;

        if (firstFlame == firstLayer) {

            return;

        }

        var middle = double3.Zero;
        var moved = float3.Zero;
        var known = 0;

        for (var i = 0; i < _flames.Count && _layerCount < MaxLayers; i++) {

            var flame = _flames[i];

            if (flame.Vessel != vessel || flame.Stage != stageIndex) {

                continue;

            }

            var place = vessel.CenterOfMass + flame.Position;
            var local = _origin.ToLocal(place);
            var share = (float)(flame.Age / flame.Life);
            var heat = flame.Heat * MathF.Min((float)flame.Age * 12, 1) * Smooth((1 - share) * 1.6f) * (1 - Smooth((float)((place - foot).Length() / (radius * FireSight) - 0.6) / 0.4f));
            var streak = flame.Velocity + vessel.Environment.AirVelocity;
            var speed = streak.Length();

            if (flame.Drawn) {

                moved += local - flame.Last;
                known++;

            }

            middle += place;
            flame.Last = local;
            flame.Drawn = true;
            _flames[i] = flame;

            _layers[_layerCount++] = new GpuEffectLayer {

                InnerColorIntensity = new float4(local, (float)flame.Radius),
                OuterColorExtinction = new float4(speed > 0.1 ? SpaceMath.ToFloat(streak / speed) : float3.UnitY, 1 + 0.9f * Smooth((float)(speed / (radius * 8)))),
                TailColorFalloff = new float4(heat, share, flame.Seed, 0.0f),

            };

        }

        var count = _layerCount - firstFlame;

        if (count == 0) {

            _layerCount = firstLayer;

            return;

        }

        middle /= count;

        var center = _origin.ToLocal(middle);
        var axis = SpaceMath.ToFloat(-up);
        var wide = 0.0f;
        var half = 0.0f;

        for (var i = firstFlame; i < _layerCount; i++) {

            var ball = _layers[i].InnerColorIntensity;
            var off = ball.XYZ - center;
            var along = float3.Dot(off, axis);
            var room = ball.W * 1.8f * _layers[i].OuterColorExtinction.W;

            wide = MathF.Max(wide, (off - axis * along).Length() + room);
            half = MathF.Max(half, MathF.Abs(along) + room);

        }

        var start = center - axis * half;

        Motions.Track(vessel.Id, GasMotions.FireSource + stageIndex, start, axis, wide, 0, half * 2, from: known > 0 ? start - moved / known : null);

        _volumes[_volumeCount++] = new GpuPlumeVolume {

            OriginRadius = new float4(center, half),
            AxisLength = new float4(axis, half * 0.8f),
            RightSpread = new float4(SpaceMath.ToFloat(vessel.Rotation * double3.UnitX), 0.0f),
            Shape = new float4(0.0f, 0.0f, radius, 1.0f),
            Flow = new float4(fed, thinning, (vessel.Id * 19 + stageIndex * 3) * 0.31f, 0.0f),
            Surface = new float4(0.0f, 0.0f, fed * AftFire, 0.0f),
            LayerRange = new int4(firstLayer, firstFlame - firstLayer, (int)PlumeVolumeScope.WallJet, WallJetStepCount * 3),
            HullRange = new int4(firstFlame, count, 0, 0),
            Bounds = new float4(wide, 0.0f, 0.0f, 0.0f),
            Rival = NoRival,

        };

    }

}
