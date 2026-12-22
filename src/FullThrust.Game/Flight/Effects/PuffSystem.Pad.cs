using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Game.Flight.Exhaust;

namespace FullThrust.Game.Flight.Effects;

// What a launch pad throws about: fire and steam out of both ends of its trench, its water, and the vapour of its lines.
// Places and speeds are the pad's: x across the trench, y up and z along it.
public sealed partial class PuffSystem {

    private const int TrenchCapacity = 1800;
    private const int WaterCapacity = 1900;

    // Beyond this the water and vapour are too small to see.
    private const double PadSight = 6000;

    private const double TrenchRate = 105;
    private const double DeckRate = 340;
    private const double BucketRate = 160;
    private const double SprayRate = 45;
    private const double MistRate = 16;
    private const double LineVentRate = 11;

    // Share of a trench, from its middle, that gas runs along before its end turns it upwards.
    private const double TurnStart = 0.45;
    private const double TurnForce = 95;

    // Separate fans of water the deck throws, all the way round.
    private const int DeckFans = 10;

    // Metres a second a hanging cloud goes on widening.
    private const double Spread = 0.22;

    private const float FireFade = 1.25f;

    private static readonly float3 Fire = new float3(1.0f, 0.40f, 0.10f) * 1.7e5f;
    private static readonly float3 Water = new(0.74f, 0.78f, 0.80f);
    private static readonly float3 Smoke = new(0.46f, 0.40f, 0.34f);

    private int _padCount;
    private int _waterCount;

    // Keeps a puff inside the trench, over the platform and off the walls; false once water has landed.
    private static bool RunAlongPad(ref Puff puff, double deltaTime) {

        var pad = puff.Pad!;
        var place = pad.ToPad(puff.Position);

        if (Math.Abs(place.X) > 350 || Math.Abs(place.Z) > 550) {

            puff.Pad = null;

            return true;

        }

        var speed = doubleQuat.Conjugate(pad.Frame) * puff.Velocity;
        var floor = pad.SurfaceBelow(place + new double3(0, 1, 0)) ?? 0;

        if (puff.Water) {

            return place.Y > floor;

        }

        if (pad.InTrench(place) && place.Y < pad.Data.Trench!.Rim) {

            var trench = pad.Data.Trench;
            var side = Math.Sign(place.Z);
            var along = Math.Abs(place.Z) / trench.HalfLength;
            var wall = Math.Max(trench.HalfWidth - puff.Radius * 0.5, 0.5);

            place.X = Math.Clamp(place.X, -wall, wall);
            speed.Y += TurnForce * Math.Clamp((along - TurnStart) / (1 - TurnStart), 0, 1) * deltaTime;

            // The end wall stops what is left.
            if (along > 0.93 && speed.Z * side > 0) {

                speed.Y = Math.Max(speed.Y, speed.Z * side * 0.6);
                speed.Z *= Math.Exp(-deltaTime * 9);

            }

        }

        place.Y = Math.Max(place.Y, floor + puff.Radius * 0.35);
        puff.Position = pad.FromPad(place);
        puff.Velocity = pad.Frame * speed;

        return true;

    }

    private Puff OnPad(LaunchPad pad, double3 place, double3 speed) => new() {

        Pad = pad,
        Body = pad.Body,
        Position = pad.FromPad(place),
        Velocity = pad.Frame * speed,
        Heading = pad.Frame * double3.NormalizeOrZero(speed),
        Seed = (float)_random.NextDouble(),

    };

    // The ridge halves the exhaust, and each half boils the water it meets and rolls out of its end of the trench.
    private void FillTrench(LaunchPad pad, in ExhaustSystem.GroundStrike strike, double deltaTime) {

        var trench = pad.Data.Trench!;
        var power = strike.Strength * Math.Clamp(Math.Sqrt(strike.Thrust / 5e7), 0.25, 1.2);
        var room = Math.Clamp((TrenchCapacity - _padCount) / (TrenchCapacity * 0.1), 0, 1);

        for (var n = Births(TrenchRate * power * room * deltaTime); n > 0; n--) {

            var side = _random.NextDouble() < 0.5 ? -1 : 1;
            var steam = _random.NextDouble() < 0.35 + 0.55 * pad.Runoff;
            var surge = _random.NextDouble() < 0.4;

            var place = new double3(Range(-0.7, 0.7) * trench.HalfWidth, trench.Floor + Range(1, 7), side * Range(trench.Cover * 0.7, trench.HalfLength * 0.8));
            var speed = new double3(Range(-5, 5), Range(10, 26), side * (surge ? Range(62, 96) : Range(30, 60))) * (0.35 + 0.65 * power);
            var age = (float)(_random.NextDouble() * deltaTime);

            Add(OnPad(pad, place + speed * age, speed) with {

                Age = age,
                Radius = (float)Range(3.2, 5.2),
                Growth = (float)(Range(10, 17) * (0.5 + 0.5 * power)),
                Drag = (float)Range(0.38, 0.62),
                Weight = steam ? -0.30f : -0.16f,
                Life = (float)Range(45, 85),
                Cooling = 0.11f,
                Opacity = steam ? 0.80f : 0.66f,
                Albedo = (steam ? Steam : Smoke) * (float)Range(0.88, 1.06),
                Heat = (float)(Math.Pow(_random.NextDouble(), 1.4) * power),

            });

        }

        // A little escapes upwards past the vehicle through the mount's opening.
        for (var n = Births(TrenchRate * 0.10 * power * room * deltaTime); n > 0; n--) {

            var angle = Range(0, Math.Tau);

            Add(OnPad(pad, new double3(Math.Cos(angle) * 7, trench.Deck + 1, Math.Sin(angle) * 7), new double3(Math.Cos(angle) * 9, Range(2, 7), Math.Sin(angle) * 9)) with {

                Radius = (float)Range(1.4, 2.6),
                Growth = (float)Range(3, 6),
                Drag = 0.7f,
                Weight = -0.2f,
                Life = (float)Range(4, 7),
                Opacity = 0.5f,
                Albedo = Steam,

            });

        }

    }

    private void WorkPads(double deltaTime, double time, double3 camera) {

        foreach (var pad in _simulation.Pads) {

            var center = _bodies.BodyFixedToWorld(pad.Body, pad.Center, time).Position;

            if (pad.Data.Trench is null || (center - camera).Length() > PadSight) {

                continue;

            }

            RunWater(pad, deltaTime);
            VentLines(pad, deltaTime);

        }

    }

    private void RunWater(LaunchPad pad, double deltaTime) {

        var trench = pad.Data.Trench!;
        var flow = pad.Value(LaunchPad.Water);
        var room = Math.Clamp((WaterCapacity - _waterCount) / (WaterCapacity * 0.2), 0, 1);

        for (var n = Births(DeckRate * flow * room * deltaTime); n > 0; n--) {

            AddWater(OffFan(pad, flow), 0.8, 1.5, 0.60, 5.5, 0.12);

        }

        // The fans tear into spray that hangs about the mount.
        for (var n = Births(SprayRate * flow * deltaTime); n > 0 && _padCount < TrenchCapacity; n--) {

            Add(OffFan(pad, flow) with {

                Radius = (float)Range(1.0, 1.9),
                Growth = (float)Range(2.5, 4.5),
                Drag = 0.75f,
                Weight = 0.45f,
                Life = (float)Range(4, 8),
                Opacity = (float)Range(0.22, 0.40),
                Albedo = Steam,

            });

        }

        // Down either half of the bucket from the ridge.
        for (var n = Births(BucketRate * flow * room * deltaTime); n > 0; n--) {

            var side = _random.NextDouble() < 0.5 ? -1 : 1;
            var down = _random.NextDouble();
            var place = new double3(Range(-0.95, 0.95) * trench.HalfWidth, double.Lerp(trench.Ridge, trench.Floor + 1.5, down) + 0.5, side * trench.Cover * down);

            AddWater(OnPad(pad, place, new double3(Range(-1, 1), Range(-3, 4), side * Range(13, 24)) * flow), 0.7, 1.3, 0.46, 3.2, 0.28);

        }

        // With the supply shut, what is left drains off the deck in a few thinning streams.
        var drain = Math.Max(pad.Runoff - flow, 0);

        for (var n = Births(90 * drain * room * deltaTime); n > 0; n--) {

            AddWater(OffDeck(pad, (_random.Next(5) - 2) * 0.42 + Range(-0.02, 0.02), _random.NextDouble() < 0.5 ? -1 : 1, _random.NextDouble() < 0.5, Range(0.6, 1.4)), 0.16, 0.34, 0.20 + 0.3 * drain, 3.2, 0.28);

        }

        for (var n = Births(MistRate * (flow + 0.3 * drain) * deltaTime); n > 0 && _padCount < TrenchCapacity; n--) {

            var side = _random.NextDouble() < 0.5 ? -1 : 1;

            Add(OnPad(pad, new double3(Range(-1, 1) * trench.HalfWidth, trench.Floor + 3, side * Range(trench.Cover, trench.HalfLength * 0.7)), new double3(0, Range(1, 4), side * Range(3, 9))) with {

                Radius = (float)Range(1.8, 3.2),
                Growth = (float)Range(1.2, 2.6),
                Drag = 0.5f,
                Weight = -0.02f,
                Life = (float)Range(4, 7),
                Opacity = (float)Range(0.10, 0.20),
                Albedo = Steam,

            });

        }

    }

    private void AddWater(Puff puff, double low, double high, double opacity, double life, double drag) {

        puff.Water = true;
        puff.Radius = (float)Range(low, high);
        puff.Growth = puff.Radius * 0.9f;
        puff.Drag = (float)drag;
        puff.Weight = 1;
        puff.Life = (float)life;
        puff.Opacity = (float)(opacity * Range(0.7, 1.2));
        puff.Albedo = Water;

        Add(puff);

    }

    // Water thrown up and out by one of the deck's fans, as at SpaceX's test of the same deck: some 10 m up, and down well clear of the mount.
    private Puff OffFan(LaunchPad pad, double flow) {

        var angle = (_random.Next(DeckFans) + 0.5 + Range(-0.24, 0.24)) * Math.Tau / DeckFans;
        var away = new double3(Math.Cos(angle), 0, Math.Sin(angle));
        var reach = 0.3 + 0.7 * flow;

        return OnPad(pad, away * Range(6.6, 7.8) + new double3(0, pad.Data.Trench!.Deck + 0.6, 0), (away * Range(8, 15) + new double3(0, Range(10.5, 15.5), 0)) * reach);

    }

    // Water leaving one edge of the deck, `along` from -1 to 1.
    private Puff OffDeck(LaunchPad pad, double along, int side, bool across, double speed) {

        var trench = pad.Data.Trench!;
        var halfX = trench.DeckHalf[0];
        var halfZ = trench.DeckHalf[1];

        // Clear of the deck's outline, or it would land where it started.
        return across
            ? OnPad(pad, new double3(side * (halfX + 2.3), trench.Deck, along * halfZ), new double3(side * speed, Range(-0.5, 0.5), 0))
            : OnPad(pad, new double3(along * halfX, trench.Deck, side * (halfZ + 3.1)), new double3(0, Range(-0.5, 0.5), side * speed));

    }

    // Cold lines smoke while they feed a vehicle, until their arm lets go.
    private void VentLines(LaunchPad pad, double deltaTime) {

        var held = false;

        foreach (var vessel in _simulation.Vessels) {

            held |= vessel.Situation == VesselSituation.Held && _simulation.PadAt(vessel.AnchorBody, vessel.AnchorPosition) == pad;

        }

        if (!held) {

            return;

        }

        foreach (var vent in pad.Data.Vents.Where(v => v.Channel is null || pad.Value(v.Channel) <= 0)) {

            for (var n = Births(LineVentRate * deltaTime); n > 0 && _padCount < TrenchCapacity; n--) {

                Add(OnPad(pad, LaunchPad.Vector(vent.Position), new double3(Range(-1.5, 1.5), Range(-1, 1.5), Range(-1.5, 1.5))) with {

                    Radius = (float)Range(0.4, 0.8),
                    Growth = (float)Range(0.9, 1.7),
                    Drag = 0.7f,
                    Weight = 0.06f,
                    Life = (float)Range(2.5, 5),
                    Opacity = (float)Range(0.18, 0.32),
                    Albedo = Steam,

                });

            }

        }

    }

}
