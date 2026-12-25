using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;

namespace FullThrust.Game.Flight.Effects;

// What a launch pad throws about: the steam its water boils into, the mist of that water, and the vapour of its lines.
// Places and speeds are the pad's: x across the trench, y up and z along it.
public sealed partial class PuffSystem {

    private const int PadCapacity = 3400;

    // Beyond the first the vapour is too small to see, and beyond the second the wet ground.
    private const double PadSight = 9000;
    private const double WetSight = 100_000;

    private const double TrenchRate = 125;
    private const double SpillRate = 170;
    private const double MistRate = 60;
    private const double WispRate = 16;
    private const double LineVentRate = 11;

    // Newtons whose exhaust counts as a whole one, and the metres over the mount from which it is spent on the way down.
    private const double FullExhaust = 5e7;
    private const double SpentHeight = 150;

    // How wide a column is as it leaves the bells, and how much it widens each metre.
    private const double ColumnRadius = 4.6;
    private const double ColumnSpread = 0.085;

    // Radius of the opening in the mount.
    private const double Opening = 6.6;

    // Opacity a puff is thrown with below which it is mist.
    private const float ThinnestBillow = 0.3f;

    // Metres a second a hanging cloud goes on widening.
    private const double Spread = 0.45;

    // Fire dies away with a puff's age, and sooner in steam.
    private const float FireFade = 1.25f;
    private const float SteamFireFade = 6;

    // Metres of thick steam that take most of a fire's light.
    private const float FireReach = 38;

    // Where the fires stand in the trench, to either side of its ridge.
    private const float FireHeight = 10;
    private const float FireAlong = 30;

    private static readonly float3 Fire = new float3(1.0f, 0.40f, 0.10f) * 1.7e5f;
    private static readonly float3 Haze = new(0.52f, 0.46f, 0.39f);

    // The air over a pad as exhaust works on it.
    private sealed class PadAir {

        // How hard exhaust beats on it, 0 to about 1.2, where its column meets it, how wide it is there and how far it has come.
        public double Blast;
        public double3 Foot;
        public double Reach;
        public double Height;

        // Heat left over the pad, which draws the air round it in and up once the exhaust is gone.
        public double Warmth;

    }

    private readonly Dictionary<LaunchPad, PadAir> _airs = [];

    private int _padCount;

    // The steam close about the nearest pad, drawn as one volume.
    public SteamGrid PadSteam { get; } = new();

    // The nearest pad out to where its wet ground can still be seen.
    public LaunchPad? WetPad { get; private set; }

    // Where that pad stands in render-local space and how it is turned there, and the seconds its water and steam are drawn at.
    public (float3 Center, floatQuat Turn) PadFrame { get; private set; }

    public float Seconds { get; private set; }

    public double BlastOn(LaunchPad pad) => _airs.TryGetValue(pad, out var air) ? air.Blast : 0;

    private LaunchPad? NearestPad(double time, double3 camera, double sight) {

        LaunchPad? nearest = null;
        var least = sight;

        foreach (var pad in _simulation.Pads) {

            var distance = (_bodies.BodyFixedToWorld(pad.Body, pad.Center, time).Position - camera).Length();

            if (pad.Data.Trench is not null && distance < least) {

                nearest = pad;
                least = distance;

            }

        }

        return nearest;

    }

    private void WorkPads(double deltaTime, double time, double3 camera) {

        foreach (var pad in _simulation.Pads) {

            if (!_airs.TryGetValue(pad, out var air)) {

                _airs[pad] = air = new PadAir();

            }

            FeelExhaust(pad, air, deltaTime, time);

        }

        if (NearestPad(time, camera, PadSight) is not { } near) {

            return;

        }

        var over = _airs[near];

        if (over.Blast > 0.02) {

            Boil(near, over, deltaTime, time);

        }

        Drift(near, over, deltaTime);
        VentLines(near, deltaTime);

    }

    // The strongest exhaust pointed at the pad from over it.
    private void FeelExhaust(LaunchPad pad, PadAir air, double deltaTime, double time) {

        var blast = 0.0;

        foreach (var vessel in _simulation.Vessels) {

            if (vessel.Thrust <= 0 || vessel.Environment.Body != pad.Body || vessel.LowestStage < 0) {

                continue;

            }

            var bells = vessel.Position + vessel.Rotation * new double3(0, vessel.Vehicle.Stages[vessel.LowestStage].Base, 0);
            var place = pad.ToPad(_bodies.WorldToBodyFixed(pad.Body, bells, time));
            var down = doubleQuat.Conjugate(pad.Frame) * (doubleQuat.Conjugate(_bodies[pad.Body].RotationAt(time)) * (vessel.Rotation * -double3.UnitY));
            var height = place.Y - pad.Data.Height;

            if (down.Y > -0.5 || height < -2 || height > SpentHeight * 3 || Math.Abs(place.X) > 120 || Math.Abs(place.Z) > 120) {

                continue;

            }

            var power = Math.Min(Math.Sqrt(vessel.Thrust / FullExhaust), 1.25) * Math.Exp(-height * height / (SpentHeight * SpentHeight));

            if (power > blast) {

                blast = power;
                air.Foot = place - down * ((place.Y - pad.Data.Trench!.Deck) / down.Y);
                air.Height = Math.Max(height, 0);
                air.Reach = ColumnRadius + ColumnSpread * air.Height;

            }

        }

        air.Blast = blast;
        air.Warmth += (blast - air.Warmth) * (1 - Math.Exp(-deltaTime / (blast > air.Warmth ? 2.5 : 24)));

    }

    // The ridge halves what goes down the mount's opening, and each half boils the water it meets and rides up its ramp and out; what misses the opening sweeps the deck and the platform.
    private void Boil(LaunchPad pad, PadAir air, double deltaTime, double time) {

        var trench = pad.Data.Trench!;
        var off = Math.Sqrt(air.Foot.X * air.Foot.X + air.Foot.Z * air.Foot.Z);
        var through = Math.Clamp((Opening + air.Reach - off) / (2 * Math.Min(Opening, air.Reach)), 0, 1) * Math.Min(Opening * Opening / (air.Reach * air.Reach), 1);
        var steam = pad.Boiling();
        var room = Math.Clamp((PadCapacity - _padCount) / (PadCapacity * 0.1), 0, 1);
        // Blast goes by the root of the thrust, and what boils by the thrust itself.
        var share = (0.10 + 0.90 * steam) * Math.Min(air.Blast, 1);

        for (var n = Births(TrenchRate * air.Blast * Math.Sqrt(through) * share * room * deltaTime); n > 0; n--) {

            var side = _random.NextDouble() < 0.5 ? -1 : 1;
            // It leaves in surges, so the bank grows in towers rather than as one cone.
            var gust = 1 + 0.24 * Math.Sin(time * 2.1 + side * 1.9) + 0.16 * Math.Sin(time * 3.7 - side * 0.8);
            var along = Range(trench.Cover, trench.HalfLength * 0.94);
            var speed = (24 + 58 * Math.Pow(_random.NextDouble(), 1.6)) * ((0.35 + 0.65 * air.Blast * Math.Sqrt(through)) * gust);

            Add(OnPad(pad, new double3(Range(-0.7, 0.7) * trench.HalfWidth, trench.HeightAt(along) + Range(1, 6), side * along), new double3(Range(-0.28, 0.28) * speed, Range(-0.12, 0.10) * speed, side * speed), deltaTime) with {

                Radius = (float)Range(3.0, 5.2),
                Growth = (float)(Range(10, 19) * (0.5 + 0.5 * air.Blast)),
                Drag = (float)Range(0.42, 0.80),
                // Heavy with drops at first, so it runs out low before it swells and lifts.
                Weight = (float)Range(-0.15, 0.07),
                Life = (float)Range(65, 120),
                Cooling = 0.10f,
                Opacity = (float)double.Lerp(0.22, 0.86, steam),
                Albedo = float3.Lerp(Haze, Steam, (float)steam) * (float)Range(0.95, 1.05),
                Heat = (float)(Math.Pow(_random.NextDouble(), 2) * air.Blast),

            });

        }

        var spill = Math.Sqrt(1 - through) + 0.10;

        for (var n = Births(SpillRate * air.Blast * spill * share * room * deltaTime); n > 0; n--) {

            var angle = Range(0, Math.Tau);
            var away = new double3(Math.Cos(angle), 0, Math.Sin(angle));
            var speed = Range(26, 74) * (0.3 + 0.7 * air.Blast) * Tongue(angle, time);

            Add(OnPad(pad, air.Foot * new double3(1, 0, 1) + away * Range(8, 13) + new double3(0, Range(trench.Rim + 3, trench.Deck + 2), 0), away * speed + new double3(0, Range(-9, 3), 0), deltaTime) with {

                Radius = (float)Range(2.2, 6),
                Growth = (float)Range(6, 17),
                Drag = (float)Range(0.6, 1.1),
                Weight = (float)Range(-0.26, -0.10),
                Life = (float)Range(45, 95),
                Cooling = 0.12f,
                Opacity = (float)double.Lerp(0.16, 0.52, steam),
                Albedo = float3.Lerp(Haze, Steam, (float)steam) * (float)Range(0.95, 1.05),

            });

        }

    }

    // The finest of the falling water hangs in the air, and hot, wet steel steams on after a launch.
    private void Drift(LaunchPad pad, PadAir air, double deltaTime) {

        var trench = pad.Data.Trench!;
        var flow = pad.Flow() * (1 - Math.Min(air.Blast, 0.8));

        for (var n = Births(MistRate * flow * deltaTime); n > 0 && _padCount < PadCapacity; n--) {

            var angle = Range(0, Math.Tau);
            var side = _random.NextDouble() < 0.5 ? -1 : 1;
            var deck = _random.NextDouble() < 0.6;
            var aside = Range(13, 27);
            var place = deck ? new double3(Math.Cos(angle) * aside, trench.Rim + 1 + 12 * Math.Pow(_random.NextDouble(), 2), Math.Sin(angle) * aside) : new double3(Range(-1, 1) * trench.HalfWidth, trench.Rim - 3, side * Range(trench.Cover, trench.HalfLength));

            Add(OnPad(pad, place, new double3(Math.Cos(angle) * 3, Range(-1, 2), deck ? Math.Sin(angle) * 3 : side * Range(3, 8)), deltaTime) with {

                Radius = (float)Range(3.2, 6),
                Growth = (float)Range(1.4, 3),
                Drag = 0.6f,
                Weight = 0.02f,
                Life = (float)Range(5, 10),
                Opacity = (float)Range(0.05, 0.13),
                Albedo = Steam,

            });

        }

        var wisps = air.Warmth * Math.Min(pad.Runoff * 2, 1) * (1 - Math.Min(air.Blast * 2, 1));

        for (var n = Births(WispRate * wisps * deltaTime); n > 0 && _padCount < PadCapacity; n--) {

            var along = Range(-trench.HalfLength, trench.HalfLength);

            Add(OnPad(pad, new double3(Range(-1, 1) * trench.HalfWidth, trench.HeightAt(along) + 2, along), new double3(0, Range(1, 4), Math.Sign(along) * 2), deltaTime) with {

                Radius = (float)Range(2, 4),
                Growth = (float)Range(1.6, 3.4),
                Drag = 0.5f,
                Weight = -0.14f,
                Life = (float)Range(9, 18),
                Cooling = 0.14f,
                Opacity = (float)Range(0.12, 0.28),
                Albedo = Steam,

            });

        }

    }

    // Those of one frame left at different moments in it, or a slow frame would show them as a sheet.
    private Puff OnPad(LaunchPad pad, double3 place, double3 speed, double deltaTime) {

        var age = _random.NextDouble() * deltaTime;

        return new() {

            Pad = pad,
            Body = pad.Body,
            Position = pad.FromPad(place + speed * age),
            Velocity = pad.Frame * speed,
            Heading = pad.Frame * double3.NormalizeOrZero(speed),
            Seed = (float)_random.NextDouble(),
            Age = (float)age,

        };

    }

    // Keeps a puff inside the trench, over the platform and off the walls, and moves it with the air the exhaust drives.
    private void RunAlongPad(ref Puff puff, double deltaTime) {

        var pad = puff.Pad!;
        var place = pad.ToPad(puff.Position);

        if (Math.Abs(place.X) > 900 || Math.Abs(place.Z) > 900) {

            puff.Pad = null;
            puff.Floor = pad.Center.Length();

            return;

        }

        var speed = doubleQuat.Conjugate(pad.Frame) * puff.Velocity;
        var trench = pad.Data.Trench;

        if (_airs.TryGetValue(pad, out var air)) {

            speed += Draught(air, place) * deltaTime;

        }

        var floor = pad.SurfaceBelow(place + new double3(0, 1, 0)) ?? 0;

        if (trench is not null && pad.InTrench(place) && place.Y < trench.Rim) {

            var wall = Math.Max(trench.HalfWidth - puff.Radius * 0.5, 0.5);
            var slope = (trench.HeightAt(place.Z + 1) - trench.HeightAt(place.Z - 1)) * 0.5;
            var normal = double3.Normalize(new double3(0, 1, -slope));
            var into = double3.Dot(speed, normal);

            place.X = Math.Clamp(place.X, -wall, wall);

            // What runs at the bed is turned along it, and so leaves up the ramps.
            if (into < 0 && place.Y < floor + Math.Max(puff.Radius * 0.5, 2.5)) {

                speed -= normal * into;

            }

        }

        place.Y = Math.Max(place.Y, floor + Math.Min(puff.Radius * 0.35, 7));
        puff.Position = pad.FromPad(place);
        puff.Velocity = pad.Frame * speed;

    }

    // Pushed outwards along the ground while exhaust beats on the pad and drawn into its column higher up; once it has gone, in and up after the heat it left. Metres per second squared.
    private static double3 Draught(PadAir air, double3 place) {

        var offset = place - air.Foot;
        var aside = Math.Max(Math.Sqrt(offset.X * offset.X + offset.Z * offset.Z), 4);
        var away = new double3(offset.X, 0, offset.Z) / aside;
        var push = air.Blast * 26 * Math.Exp(-aside / 55) * Math.Clamp((48 - place.Y) / 24, 0, 1) * Math.Clamp((place.Y - 9) / 4, 0, 1);
        var draw = air.Blast * Math.Min(150 / aside, 9) * Math.Clamp((place.Y - 34) / 20, 0, 1) * Math.Clamp((air.Height + 24 - place.Y) / 20, 0, 1);
        var left = air.Warmth * Math.Max(1 - air.Blast * 2.5, 0);
        var near = Math.Exp(-aside * aside / (75 * 75));
        var pull = left * 5.5 * near * Math.Min(aside / 25, 1);
        var lift = left * 5 * Math.Exp(-aside * aside / (48 * 48)) * Math.Clamp((150 - place.Y) / 60, 0, 1);

        return away * (push - draw - pull) + new double3(0, lift, 0);

    }

    // Empties the steam of the pad nearest the camera to be filled again; returns the camera's place in that pad's axes.
    private float3 PlacePad(double time, double3 camera) {

        PadSteam.Begin(NearestPad(time, camera, PadSight));
        WetPad = NearestPad(time, camera, WetSight);
        Seconds = (float)(time % 3600);

        if (WetPad is not { } pad) {

            return float3.Zero;

        }

        PadFrame = (_origin.ToLocal(_bodies.BodyFixedToWorld(pad.Body, pad.Center, time).Position), SpaceMath.ToFloat(doubleQuat.Normalize(_bodies[pad.Body].RotationAt(time) * pad.Frame)));

        return SpaceMath.ToFloat(pad.ToPad(_bodies.WorldToBodyFixed(pad.Body, camera, time)));

    }

    // Lays what a puff near the pad holds into its steam, and leaves the rest to be drawn as it is.
    private float ShareWithSteam(in Puff puff, float opacity, out float3 place) {

        place = default;

        if (puff.Pad is not { } pad || pad != PadSteam.Pad) {

            return opacity;

        }

        place = SpaceMath.ToFloat(pad.ToPad(puff.Position));

        // Mist is haze, not billows.
        var share = puff.Opacity < ThinnestBillow ? 0 : SteamGrid.Share(place, puff.Radius);

        if (share > 0) {

            var flow = SpaceMath.ToFloat(doubleQuat.Conjugate(pad.Frame) * puff.Velocity);

            PadSteam.Add(place, flow, puff.Radius, opacity * share, puff.Heat * MathF.Exp(-puff.Age * SteamFireFade), puff.Sun, puff.Sky, puff.Fire);

        }

        return opacity * (1 - share);

    }

    // Share of the light of a pad's fires that each puff there gets through the rest, by the steam the grid held last frame.
    private void LightByFire(double deltaTime) {

        const int Steps = 6;

        if (PadSteam.Pad is not { } pad || !_airs.TryGetValue(pad, out var air) || air.Blast < 0.02) {

            return;

        }

        var ease = (float)(1 - Math.Exp(-deltaTime / LightEase));

        for (var i = 0; i < _count; i++) {

            ref var puff = ref _puffs[i];

            if (puff.Pad != pad) {

                continue;

            }

            var place = SpaceMath.ToFloat(pad.ToPad(puff.Position));
            var source = new float3(0, FireHeight, MathF.CopySign(FireAlong, place.Z));
            var toPuff = place - source;
            var step = toPuff.Length() / Steps;
            var held = 0.0f;

            for (var s = 0; s < Steps; s++) {

                held += Math.Min(PadSteam.DensityAt(source + toPuff * ((s + 0.5f) / Steps)), 1.5f) * step;

            }

            // Steam past the grid is about as thick as where puffs leave it.
            var depth = held / FireReach + Math.Max(MathF.Abs(place.Z) + SteamGrid.Corner.Z + SteamGrid.Handover, 0) * 0.02f;
            var seen = 0.6f * MathF.Exp(-depth) + 0.4f / (1 + depth);

            puff.Fire = puff.Fire > 0 ? puff.Fire + (seen - puff.Fire) * ease : seen;

        }

    }

    // Cold lines smoke while they feed a vehicle, until their arm lets go, and the water's own gas blows off while it runs.
    private void VentLines(LaunchPad pad, double deltaTime) {

        var held = false;

        foreach (var vessel in _simulation.Vessels) {

            held |= vessel.Situation == VesselSituation.Held && _simulation.PadAt(vessel.AnchorBody, vessel.AnchorPosition) == pad;

        }

        foreach (var vent in pad.Data.Vents) {

            var feeding = held && (vent.Channel is null || pad.Value(vent.Channel) <= 0);
            var rate = feeding ? 1.0 : 0.0;
            var brisk = Math.Sqrt(vent.Rate);

            if (vent.With is { } water) {

                rate = pad.Value(water);

            }

            for (var n = Births(LineVentRate * vent.Rate * rate * deltaTime); n > 0 && _padCount < PadCapacity; n--) {

                Add(OnPad(pad, LaunchPad.Vector(vent.Position), new double3(Range(-1.5, 1.5), vent.With is null ? Range(-1, 1.5) : Range(5, 9), Range(-1.5, 1.5)), deltaTime) with {

                    Radius = (float)(Range(0.4, 0.8) * brisk),
                    Growth = (float)(Range(0.9, 1.7) * brisk),
                    Drag = 0.7f,
                    Weight = vent.With is null ? 0.06f : -0.04f,
                    Life = (float)(Range(2.5, 5) * brisk),
                    // Below ThinnestBillow, or the steam's cells would swallow it.
                    Opacity = (float)Range(0.18, 0.29),
                    Albedo = Steam,

                });

            }

        }

    }

}
