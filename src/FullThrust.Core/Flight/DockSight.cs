using Brutal.Numerics;
using FullThrust.Core.Flight.Guidance;

namespace FullThrust.Core.Flight;

// Another craft's collar as the pilot sees it over their own. Right and up are of someone who looks out along the nose with the belly down.
public readonly record struct DockSight {

    // Metres a second that a thruster's last spurt may leave over what the guidance wants.
    private const double Spurt = 0.05;

    // Metres and metres a second within which a craft flown by hand is taken to be on its way to another.
    private const double Near = 1_000;
    private const double Calm = 20;

    public Vessel Mate { get; private init; }

    // Metres between the collars, straight and along the other's axis, and metres a second at which each of them shrinks.
    public double Range { get; private init; }
    public double Closing { get; private init; }

    public double Along { get; private init; }
    public double Coming { get; private init; }

    // Metres the other collar is to the right and up, metres a second it moves there, and how much each is in all.
    public double2 Offset { get; private init; }
    public double2 Drift { get; private init; }

    public double Miss { get; private init; }
    public double Slip { get; private init; }

    // Radians the other's axis leans to the right and up, how far that is in all, and how far it is rolled clockwise from square.
    public double2 Lean { get; private init; }
    public double Pointing { get; private init; }
    public double Roll { get; private init; }

    public bool Centred => Miss <= Math.Max(DockProgram.Aside, DockProgram.Narrow + Math.Max(Along, 0) * DockProgram.Lane);

    public bool Aligned => Pointing <= DockProgram.True && Math.Abs(Roll) <= DockProgram.True;

    public bool Slow => Coming <= DockProgram.Fastest + Spurt;

    public bool Steady => Slip <= DockProgram.Sideways + Spurt;

    // The collars meet, gently and square enough for the latches to catch.
    public bool Meets => Along is < DockProgram.Catch and > -DockProgram.Catch && Miss < DockProgram.Aside && Aligned && Coming > 0 && Slow;

    // What a craft is on its way to dock with, or null when it is not on its way to anything.
    public static DockSight? Of(Vessel vessel, IReadOnlyList<Vessel> vessels) {

        if (vessel.Situation != VesselSituation.Flying || FlightSimulation.Collar(vessel) < 0) {

            return null;

        }

        if (vessel.Phase is { Program: "dock" or "rendezvous" } phase) {

            var stage = vessel.Vehicle.StageIndex(phase.Mate ?? "");

            return stage >= 0 && Find(vessel, vessels, stage) is { } mate ? Between(vessel, mate) : null;

        }

        return !vessel.Guide.Engaged && Find(vessel, vessels, -1) is { } close ? Between(vessel, close) : null;

    }

    public static DockSight Between(Vessel vessel, Vessel mate) {

        var toOwn = doubleQuat.Conjugate(vessel.Rotation);
        var axis = mate.Rotation * FlightSimulation.CollarTurn(mate) * double3.UnitY;
        var collar = FlightSimulation.CollarTurn(vessel);
        var off = vessel.Position + vessel.Rotation * FlightSimulation.CollarPoint(vessel) - mate.Position - mate.Rotation * FlightSimulation.CollarPoint(mate);
        var speed = vessel.Velocity - mate.Velocity - double3.Cross(mate.AngularVelocity, vessel.CenterOfMass - mate.CenterOfMass);
        var range = off.Length();
        var along = double3.Dot(off, axis);
        var coming = -double3.Dot(speed, axis);

        var aside = axis * along - off;
        var drift = -(speed + axis * coming);

        toOwn = doubleQuat.Normalize(doubleQuat.Conjugate(collar) * toOwn);

        // What is left to turn, about its own collar's axes.
        var seat = doubleQuat.Normalize(mate.Rotation * FlightSimulation.Seat(vessel, mate).Rotation);
        var turn = doubleQuat.Normalize(toOwn * seat * collar);
        var facing = turn * double3.UnitY;
        var square = GuideMath.Horizontal(turn * double3.UnitX, double3.UnitY);

        return new DockSight {

            Mate = mate,

            Range = range,
            Closing = range > 1e-6 ? -double3.Dot(speed, off) / range : 0,

            Along = along,
            Coming = coming,

            Offset = Seen(toOwn * aside),
            Drift = Seen(toOwn * drift),

            Miss = aside.Length(),
            Slip = drift.Length(),

            Lean = Seen(facing) * (Angle(facing) / Math.Max(Seen(facing).Length(), 1e-9)),
            Pointing = Angle(facing),
            Roll = square.Length() > 1e-6 ? Math.Atan2(-square.Z, square.X) : 0,

        };

    }

    // The one that has a stage, or for -1 any that is close by.
    private static Vessel? Find(Vessel vessel, IReadOnlyList<Vessel> vessels, int stage) {

        for (var i = 0; i < vessels.Count; i++) {

            var other = vessels[i];

            if (other != vessel && other.Spawn == vessel.Spawn && other.Situation == VesselSituation.Flying && other.Fate == VesselFate.Flying && FlightSimulation.Collar(other) >= 0 && (stage >= 0 ? other.Stages[stage] : (other.CenterOfMass - vessel.CenterOfMass).Length() < Near && (other.Velocity - vessel.Velocity).Length() < Calm)) {

                return other;

            }

        }

        return null;

    }

    private static double Angle(double3 facing) => Math.Acos(Math.Clamp(facing.Y, -1, 1));

    private static double2 Seen(double3 own) => new(own.Z, -own.X);

}
