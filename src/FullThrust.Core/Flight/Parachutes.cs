using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Terrain;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

public enum CanopyPhase {

    Packed,
    Out,

    // Cut away, torn, or with nothing left to carry once its load has landed.
    Gone,

}

// One parachute of a vessel: a body of its own on the end of its lines. Places are from the vessel's centre of mass, along the world's axes.
public struct CanopyState {

    public CanopyPhase Phase;
    public bool Torn;

    // Whether its lines have been drawn out, whether it lies on the ground, and whether nothing holds the other end of its lines.
    public bool Taut;
    public bool Down;
    public bool Cut;

    // Seconds since it was thrown out, or since it went, and since it was thrown out.
    public double Clock;
    public double Age;

    // How far across it has opened, about 1 when full, and how fast that changes.
    public double Spread;
    public double Swell;

    // How much of its shape it has lost with no load to hold it open, 0 to 1.
    public double Limp;

    // Newtons on its lines, and what they do to the vessel.
    public double Pull;
    public double3 Force;

    // The middle of the canopy, and the other end of its lines.
    public double3 Place;
    public double3 Velocity;
    public double3 Foot;
    public double3 FootVelocity;

    // Towards what it is pressed against, as a share of its own radius, and metres of its middle over the ground.
    public double3 Press;
    public double Height;

    // The air pressure it has got used to, and kilograms of air it carries along.
    public double Settled;
    public double Air;

    // From the other end of its lines to the canopy.
    public readonly double3 Way => double3.NormalizeOrZero(Place - Foot);

}

// Parachutes, each a mass of cloth and caught air on elastic lines. The side force on a canopy, how neighbours hold each other off and the air
// they carry follow the drop tests of Orion's main parachutes (Pei et al. 2019, Ray 2017).
public static class Parachutes {

    // Metres per second it is thrown out at, how far aside, and square metres a packed one shows the air for each kilogram.
    private const double Throw = 28;
    private const double ThrowAside = 0.12;
    private const double BagArea = 1.0 / 150;

    // Of the length of its lines, where the middle of the canopy is.
    public const double Middle = 0.88;

    // Share across at which a canopy pulls enough to be hurt by the air.
    private const double Filling = 0.05;

    // Radians at which its side force balances, how steeply that force rises there, the most it reaches, and how turning damps it.
    private const double Trim = 0.23;
    private const double SideSlope = 0.4;
    private const double MostSide = 0.9;
    private const double TurnDamping = 0.18;

    // Neighbours are pushed apart nearer than this share of the cloth's width, and drawn together beyond it. Two of Orion's keep a whole width, three crowd closer.
    private const double Berth = 0.72;
    private const double NearSlope = 1.5;
    private const double MostApart = 0.5;
    private const double MostTogether = 0.25;

    // How stiff the air inside makes two that touch, and how much of the bounce is lost.
    private const double Firmness = 2.5;
    private const double Softness = 0.5;

    // Caught air: volume over cloth width and open area, with the air dragged along outside.
    private const double Fullness = 0.228;
    private const double Alongside = 1.25;

    // Share its lines stretch by under the whole vessel's weight, and how much of the critical damping they have.
    private const double Stretch = 0.08;
    private const double LineDamping = 0.15;

    // Seconds between two breaths for each root metre of cloth, how fast they die out, and how much more air opens it.
    private const double Breath = 1.18;
    private const double BreathDamping = 0.15;
    private const double Eagerness = 0.14;
    private const double MostSpread = 1.12;
    private const double SettleSeconds = 4;

    // Seconds to fall in on itself unloaded, and what it still shows the air then.
    private const double Collapse = 1.8;
    private const double FreeLimp = 0.55;
    private const double LimpDrag = 0.12;

    // Metres per second of wind at ten metres that crews still fly in, how it grows with height, and the least the air ever stirs.
    private const double MostWind = 6;
    private const double WindGrowth = 0.14;
    private const double Stir = 0.5;
    private const double Gusts = 0.16;
    private const double EddySize = 90;
    private const double SwirlScale = 4;

    // Metres of cloth lying in folds, and how much of its slide the ground takes each second.
    private const double Folds = 0.35;
    private const double Grip = 3;

    // Seconds of one small step, and the most of them for one call.
    private const double Small = 0.004;
    private const int MostSteps = 60;

    // Newton metres per radian per second for each newton on the lines, as risers twist and rub against each other.
    private const double Rub = 0.25;

    // `wind` is that near the ground, along the world's axes.
    public static void Update(Vessel vessel, CelestialSystem system, double3 wind, double time, double deltaTime) {

        var any = false;

        for (var p = 0; p < vessel.Canopies.Length; p++) {

            if (vessel.Vehicle.Parts[p].Data.Parachute is { } data) {

                Work(vessel, p, data, deltaTime);
                any |= vessel.Canopies[p].Phase != CanopyPhase.Packed;

            }

        }

        if (!any || deltaTime <= 0) {

            return;

        }

        Span<double3> air = stackalloc double3[vessel.Canopies.Length];

        Surround(vessel, system, wind, time, deltaTime, air);

        var steps = Math.Clamp((int)Math.Ceiling(deltaTime / Small), 1, MostSteps);
        var small = Math.Min(deltaTime / steps, Small * 2);

        foreach (ref var canopy in vessel.Canopies.AsSpan()) {

            canopy.Force = double3.Zero;

        }

        for (var i = 0; i < steps; i++) {

            for (var p = 0; p < vessel.Canopies.Length; p++) {

                if (vessel.Canopies[p] is { Phase: not CanopyPhase.Packed, Down: false }) {

                    Move(vessel, p, air[p], small, 1.0 / steps);

                }

            }

        }

    }

    // Throws it out, cuts it away, and opens it.
    private static void Work(Vessel vessel, int part, ParachuteData data, double deltaTime) {

        ref var canopy = ref vessel.Canopies[part];

        var flying = vessel.Situation == VesselSituation.Flying && vessel.Fate == VesselFate.Flying;
        var wanted = vessel.Parts[part] && vessel.GroupTarget[vessel.Vehicle.GroupIndex(data.Group)] > 0.5;

        canopy.Clock += deltaTime;
        canopy.Age += deltaTime;

        if (canopy.Phase == CanopyPhase.Packed) {

            if (wanted && flying) {

                Out(vessel, part, ref canopy);

            }

            return;

        }

        if (canopy.Phase == CanopyPhase.Out && (!wanted || !flying)) {

            canopy = canopy with { Phase = CanopyPhase.Gone, Clock = 0 };

        }

        canopy.Cut |= !wanted || canopy.Torn;

        if (canopy.Phase == CanopyPhase.Gone) {

            // Falling free, the air under it keeps some of its shape.
            var limp = canopy.Cut && canopy.Height > data.Lines ? FreeLimp : 1;

            canopy.Limp += (limp - canopy.Limp) * (1 - Math.Exp(-deltaTime / Collapse));
            canopy.Swell = 0;
            return;

        }

        if (!canopy.Taut) {

            return;

        }

        Fill(vessel, part, data, ref canopy, deltaTime);

        if (canopy.Spread > Filling && vessel.Environment.DynamicPressure > data.MostPressure) {

            canopy = canopy with { Phase = CanopyPhase.Gone, Torn = true, Cut = true, Clock = 0 };

        }

    }

    private static void Out(Vessel vessel, int part, ref CanopyState canopy) {

        var anchor = Arm(vessel, part);
        var aside = double3.NormalizeOrZero(anchor - vessel.Rotation * double3.UnitY * double3.Dot(anchor, vessel.Rotation * double3.UnitY));
        var way = double3.Normalize(Behind(vessel) + aside * ThrowAside + Shuffle(vessel, part) * 0.05);
        var speed = vessel.Velocity + double3.Cross(vessel.AngularVelocity, anchor);

        canopy = new CanopyState { Phase = CanopyPhase.Out, Place = anchor + way * 0.5, Velocity = speed + way * Throw, Foot = anchor, FootVelocity = speed };

    }

    // It fills over so many of its own widths, a line holds its skirt in for a while, and once full it breathes.
    private static void Fill(Vessel vessel, int part, ParachuteData data, ref CanopyState canopy, double deltaTime) {

        var environment = vessel.Environment;
        var chance = Shuffle(vessel, part);
        var most = canopy.Clock < data.ReefSeconds + chance.X * 0.3 ? Math.Sqrt(data.Reefed) : 1;

        canopy.Settled += (environment.DynamicPressure - canopy.Settled) * (1 - Math.Exp(-deltaTime / SettleSeconds));

        if (canopy.Spread < most * 0.97 && canopy.Swell >= 0) {

            // One that is ahead of the others takes the air from them.
            var ahead = canopy.Spread;

            for (var p = 0; p < vessel.Canopies.Length; p++) {

                ahead = Beside(vessel, part, p) ? Math.Max(ahead, vessel.Canopies[p].Spread) : ahead;

            }

            canopy.Swell = environment.AirSpeed / (data.Fill * data.Flat) * (1 + 0.25 * chance.Y) * (1 - 0.5 * (ahead - canopy.Spread));

        } else {

            var rate = Math.Tau / (Breath * Math.Sqrt(data.Flat));
            var press = canopy.Settled > 0 ? Math.Clamp(environment.DynamicPressure / canopy.Settled - 1, -0.4, 0.4) : 0;
            var rest = most * (1 + Eagerness * press - 0.3 * Math.Min(canopy.Press.Length(), 0.4));

            canopy.Swell += (rate * rate * (rest - canopy.Spread) - 2 * BreathDamping * rate * canopy.Swell) * deltaTime;
            canopy.Swell = Math.Clamp(canopy.Swell, -0.12, 0.12);

        }

        // Reefed, its skirt cannot get past the line round it.
        canopy.Spread = Math.Clamp(canopy.Spread + canopy.Swell * deltaTime, 0, most < 1 ? Math.Max(most, canopy.Spread) : MostSpread);

    }

    // How the air about each of them moves, along the world's axes, and how far it is over the ground.
    private static void Surround(Vessel vessel, CelestialSystem system, double3 wind, double time, double deltaTime, Span<double3> air) {

        var environment = vessel.Environment;
        var body = system[environment.Body];
        var up = double3.Normalize(vessel.CenterOfMass - system.StateAt(body.Index, time).Position);
        var level = wind - up * double3.Dot(wind, up);
        var strength = level.Length();

        level *= strength > MostWind ? MostWind / strength : 1;
        strength = Math.Min(strength, MostWind);

        for (var p = 0; p < vessel.Canopies.Length; p++) {

            ref var canopy = ref vessel.Canopies[p];

            if (canopy.Phase == CanopyPhase.Packed) {

                continue;

            }

            var ground = vessel.Velocity - environment.AirVelocity - environment.Wind + double3.Cross(body.AngularVelocity, canopy.Place);
            var fixedTo = system.WorldToBodyFixed(body.Index, vessel.CenterOfMass + canopy.Place, time);

            if (canopy.Down) {

                // It turns with the ground under it.
                canopy.Velocity = canopy.FootVelocity = ground;
                canopy.Place += (ground - vessel.Velocity) * deltaTime;
                canopy.Foot = canopy.Cut ? canopy.Foot + (ground - vessel.Velocity) * deltaTime : Arm(vessel, p);
                continue;

            }

            canopy.Height = canopy.Phase == CanopyPhase.Gone ? fixedTo.Length() - body.Radius - body.GroundHeight(fixedTo) : environment.GroundAltitude + double3.Dot(canopy.Place, up);

            // Eddies stand in the air while the canopies fall through them, so each is pushed about in its own time.
            var turn = body.RotationAt(time);
            var eddy = Noise.Swirl((fixedTo - doubleQuat.Conjugate(turn) * level * time) / EddySize, 0x51A7u, 3, 0.6);
            var gust = turn * eddy * (SwirlScale * (Stir + Gusts * strength));

            air[p] = ground + (level * Math.Pow(Math.Clamp(canopy.Height, 1, 1000) / 10, WindGrowth) + gust) * Math.Clamp(canopy.Height / 6, 0, 1);

        }

    }

    private static void Move(Vessel vessel, int part, double3 air, double small, double share) {

        ref var canopy = ref vessel.Canopies[part];

        var data = vessel.Vehicle.Parts[part].Data.Parachute!;
        var gravity = vessel.Environment.Gravity;
        var density = vessel.Environment.Air.Density;
        var up = double3.Normalize(-gravity);

        if (!canopy.Cut) {

            canopy.Foot = Arm(vessel, part);
            canopy.FootVelocity = vessel.Velocity + double3.Cross(vessel.AngularVelocity, canopy.Foot);

        }

        var away = canopy.Place - canopy.Foot;
        var length = Math.Max(away.Length(), 0.01);
        var way = away / length;
        var whole = data.Lines * Middle;

        canopy.Taut |= length >= whole;

        var caught = density * Fullness * data.Flat * Math.PI / 4 * data.Width * data.Width * canopy.Spread * canopy.Spread * (1 - canopy.Limp) * Alongside;
        var mass = data.Mass + caught;
        var flow = air - canopy.Velocity;
        var force = gravity * data.Mass;

        // Air it takes in has to be brought along, which is most of the shock of opening.
        force += flow * (Math.Max(caught - canopy.Air, 0) / small * 0.5);
        canopy.Air = caught;

        force += canopy.Taut ? Lift(vessel, part, data, canopy, flow, way, length, density) : flow * (0.5 * density * flow.Length() * data.Mass * BagArea);
        canopy.Press = double3.Zero;

        if (canopy.Spread > Filling) {

            force += Crowd(vessel, part, data, ref canopy, mass, density, length);

        }

        // Lines only pull.
        var stiff = vessel.Mass.Mass * gravity.Length() / (Stretch * whole);
        var opening = double3.Dot(canopy.Velocity - canopy.FootVelocity, way);
        var pull = length > whole ? Math.Max(stiff * (length - whole) + 2 * LineDamping * Math.Sqrt(stiff * mass) * opening, 0) : 0;

        force -= way * pull;
        canopy.Pull = pull;

        if (!canopy.Cut && canopy.Phase == CanopyPhase.Out) {

            canopy.Force += way * (pull * share);

        }

        canopy.Velocity += force / mass * small;
        canopy.Place += (canopy.Velocity - vessel.Velocity) * small;

        if (canopy.Cut) {

            // What hung from it is some webbing now, which keeps its lines under it.
            var webbing = 0.2 * data.Mass + 3;
            var past = air - canopy.FootVelocity;

            canopy.FootVelocity += (gravity + (way * pull + past * (0.5 * density * past.Length() * 0.4)) / webbing) * small;
            canopy.Foot += (canopy.FootVelocity - vessel.Velocity) * small;

        }

        if (canopy.Phase == CanopyPhase.Gone) {

            Settle(vessel, data, ref canopy, air, up, small);

        }

    }

    // Along its lines, across them, and against turning about their other end.
    private static double3 Lift(Vessel vessel, int part, ParachuteData data, in CanopyState canopy, double3 flow, double3 way, double length, double density) {

        var speed = flow.Length();
        var pressure = 0.5 * density * speed * speed;
        var open = data.Area * canopy.Spread * canopy.Spread;
        var along = double3.Dot(flow, way);
        var across = flow - way * along;
        var side = across.Length();
        var limp = canopy.Limp;

        var angle = Math.Atan2(side, along);
        var slope = Math.Min(SideSlope / (2 * Trim * Trim) * angle * (angle * angle - Trim * Trim), MostSide);
        var force = way * (pressure * open * data.Drag * Math.Max(Math.Cos(angle), 0)) + double3.NormalizeOrZero(across) * (pressure * open * slope);
        var turning = canopy.Velocity - canopy.FootVelocity;

        turning -= way * double3.Dot(turning, way);
        force -= turning * (pressure * open * TurnDamping * data.Flat / (Math.Max(speed, 1) * length));

        return force * (1 - limp) + flow * (0.5 * density * speed * data.Area * LimpDrag * limp);

    }

    // What the others do to it: by the air between them, and by touch.
    private static double3 Crowd(Vessel vessel, int part, ParachuteData data, ref CanopyState canopy, double mass, double density, double length) {

        var force = double3.Zero;
        var radius = Radius(data, canopy);

        for (var p = 0; p < vessel.Canopies.Length; p++) {

            if (p == part || vessel.Canopies[p] is not { Phase: not CanopyPhase.Packed, Spread: > Filling } other) {

                continue;

            }

            var kind = vessel.Vehicle.Parts[p].Data.Parachute!;
            var apart = canopy.Place - other.Place;
            var distance = Math.Max(apart.Length(), 0.1);
            var way = apart / distance;
            var speed = vessel.Environment.AirSpeed;
            var pressure = 0.5 * density * Math.Max(speed * speed, 16);

            if (canopy.Phase == other.Phase && canopy.Limp < 0.5 && kind.Group == data.Group) {

                var wide = data.Flat * Berth * (canopy.Spread + other.Spread) * 0.5;
                var near = Math.Clamp((wide - distance) / (2 * length), -MostTogether, MostApart);

                force += way * (pressure * data.Area * canopy.Spread * canopy.Spread * NearSlope * near * (1 - canopy.Limp));

            }

            var touch = radius + Radius(kind, other);
            var overlap = touch - distance;

            if (overlap <= 0) {

                continue;

            }

            var stiff = Firmness * Math.PI * pressure * Math.Min(radius, touch - radius);
            var closing = double3.Dot(canopy.Velocity - other.Velocity, way);

            force += way * Math.Max(stiff * overlap - Softness * 2 * Math.Sqrt(stiff * mass) * closing, 0);
            canopy.Press -= way * (overlap * 0.5 / Math.Max(radius, 0.1));

        }

        return force;

    }

    // Slides off its load and comes to lie on the ground.
    private static void Settle(Vessel vessel, ParachuteData data, ref CanopyState canopy, double3 air, double3 up, double small) {

        var ground = vessel.Velocity - vessel.Environment.AirVelocity - vessel.Environment.Wind;

        canopy.Height += double3.Dot(canopy.Velocity - ground, up) * small;

        if (canopy.Cut && canopy.Height < data.Lines * 2) {

            var foot = canopy.Height - double3.Dot(canopy.Place - canopy.Foot, up);

            if (foot < 0.1) {

                canopy.Foot += up * (0.1 - foot);
                canopy.FootVelocity = ground;

            }

        } else if (!canopy.Cut) {

            var beside = canopy.Place - up * double3.Dot(canopy.Place, up);
            var clear = Radius(data, canopy) + vessel.Vehicle.Stages[vessel.HighestStage].Radius;
            var wind = air - ground;

            if (canopy.Height < data.Flat * 0.6 && beside.Length() < clear) {

                var off = beside.Length() > 0.5 ? double3.Normalize(beside) : double3.NormalizeOrZero(wind - up * double3.Dot(wind, up) + double3.Cross(up, canopy.Foot));

                canopy.Velocity += off * (6 * small);

            }

        }

        if (canopy.Height > Folds) {

            return;

        }

        canopy.Place += up * (Folds - canopy.Height);
        canopy.Height = Folds;

        var slide = canopy.Velocity - ground;

        slide -= up * double3.Dot(slide, up);
        canopy.Velocity = ground + slide * Math.Exp(-Grip * small);
        canopy.Down = canopy.Limp > 0.97 && slide.Length() < 0.05;

    }

    // Share of its lines that is drawn out.
    public static double Drawn(Vessel vessel, int part) {

        ref readonly var canopy = ref vessel.Canopies[part];

        return canopy.Taut ? 1 : Math.Clamp((canopy.Place - canopy.Foot).Length() / (vessel.Vehicle.Parts[part].Data.Parachute!.Lines * Middle), 0, 1);

    }

    // Whether the vessel hangs under anything.
    public static bool Hanging(Vessel vessel) {

        foreach (var canopy in vessel.Canopies) {

            if (canopy.Phase == CanopyPhase.Out && canopy.Spread > Filling) {

                return true;

            }

        }

        return false;

    }

    // Square metres times drag coefficient of all that are out, as far as they have opened.
    public static double DragArea(Vessel vessel) {

        var total = 0.0;

        for (var p = 0; p < vessel.Canopies.Length; p++) {

            total += vessel.Canopies[p] is { Phase: CanopyPhase.Out, Spread: var spread } ? vessel.Vehicle.Parts[p].Data.Parachute! is var data ? data.Area * data.Drag * spread * spread : 0 : 0;

        }

        return total;

    }

    // Adds what their lines do to the vessel to a force and a torque about its centre of mass, along the world's axes.
    public static void Pull(Vessel vessel, ref double3 force, ref double3 torque) {

        var total = 0.0;

        for (var p = 0; p < vessel.Canopies.Length; p++) {

            if (vessel.Canopies[p] is { Phase: CanopyPhase.Out, Force: var pull }) {

                force += pull;
                torque += double3.Cross(Arm(vessel, p), pull);
                total += pull.Length();

            }

        }

        torque -= vessel.AngularVelocity * (total * Rub);

    }

    // Where a parachute's lines are fixed, in the vehicle frame.
    public static double3 Anchor(Vessel vessel, int part) => vessel.PartPoses[part].Position + vessel.PartPoses[part].Rotation * VehicleDefinition.Vector(vessel.Vehicle.Parts[part].Data.Parachute!.Anchor, "anchor");

    // Metres from the middle of a canopy to its side.
    public static double Radius(ParachuteData data, in CanopyState canopy) => data.Width * 0.5 * canopy.Spread * (1 - 0.45 * canopy.Limp);

    private static double3 Arm(Vessel vessel, int part) => vessel.Rotation * (Anchor(vessel, part) - vessel.Mass.CenterOfMass);

    private static bool Beside(Vessel vessel, int part, int other) => other != part && vessel.Canopies[other].Phase == CanopyPhase.Out && vessel.Vehicle.Parts[other].Data.Parachute!.Group == vessel.Vehicle.Parts[part].Data.Parachute!.Group;

    // No two are packed quite alike: -1 to 1 each way.
    private static double3 Shuffle(Vessel vessel, int part) => new double3(Noise.Hash(vessel.Spawn, part, 1, 7), Noise.Hash(vessel.Spawn, part, 2, 7), Noise.Hash(vessel.Spawn, part, 3, 7)) * 2 - new double3(1, 1, 1);

    private static double3 Behind(Vessel vessel) => vessel.Environment.AirSpeed > 1 ? -vessel.Environment.AirVelocity / vessel.Environment.AirSpeed : vessel.Rotation * double3.UnitY;

}
