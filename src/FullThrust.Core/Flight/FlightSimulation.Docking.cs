using Brutal.Numerics;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Core.Physics;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

// Craft held together at their collars: one flies, the other is carried along as a load.
public sealed partial class FlightSimulation {

    // Seconds the latches take to draw two collars together.
    private const double LatchSeconds = 1.2;

    // Metres a second the springs in the collars part two craft at.
    private const double SpringSpeed = 0.12;

    // What is docked to a craft.
    public Vessel? Guest(Vessel vessel) {

        foreach (var other in _vessels) {

            if (other.Host == vessel.Id) {

                return other;

            }

        }

        return null;

    }

    public Vessel? Host(Vessel vessel) => vessel.Host < 0 ? null : _vessels.Find(v => v.Id == vessel.Host);

    // The craft that carries the stage a phase is about.
    private Vessel? Mate(Vessel vessel, PhaseData phase) => vessel.Vehicle.StageIndex(phase.Mate ?? "") is >= 0 and var stage ? _vessels.Find(v => v != vessel && v.Spawn == vessel.Spawn && v.Stages[stage] && v.Fate == VesselFate.Flying) : null;

    // The stage by whose collar a craft docks, or -1.
    public static int Collar(Vessel vessel) {

        for (var s = vessel.Stages.Length - 1; s >= 0; s--) {

            if (vessel.Stages[s] && vessel.Vehicle.Stages[s].Data.Dock is not null) {

                return s;

            }

        }

        return -1;

    }

    // The middle of a craft's collar in its own frame, and the turn from +Y to the way it faces.
    public static double3 CollarPoint(Vessel vessel) => vessel.Vehicle.Stages[Collar(vessel)].Collar.Position;

    public static doubleQuat CollarTurn(Vessel vessel) => vessel.Vehicle.Stages[Collar(vessel)].Collar.Rotation;

    // How one craft sits in another's frame with their collars face to face.
    public static (double3 Position, doubleQuat Rotation) Seat(Vessel guest, Vessel host) {

        var yaw = host.Vehicle.Stages[Collar(host)].Data.Dock!.YawDeg * Math.PI / 180;
        var rotation = doubleQuat.Normalize(CollarTurn(host) * doubleQuat.CreateFromAxisAngle(double3.UnitY, yaw) * doubleQuat.CreateFromAxisAngle(double3.UnitX, Math.PI) * doubleQuat.Conjugate(CollarTurn(guest)));

        return (CollarPoint(host) - rotation * CollarPoint(guest), rotation);

    }

    // Brings a craft that its pilot flies by hand to where the plan has the two of them dock, once their collars meet.
    private void Touch() {

        if (Focus is not { Guide.Engaged: false, Fate: VesselFate.Flying } vessel || DockSight.Of(vessel, _vessels) is not { Meets: true } sight) {

            return;

        }

        var mate = sight.Mate;

        if (Docking(vessel, mate) is >= 0 and var own) {

            Meet(vessel, mate, own);

        } else if (Docking(mate, vessel) is >= 0 and var other) {

            Meet(mate, vessel, other);

        }

        void Meet(Vessel comer, Vessel other, int phase) {

            comer.Guide.Phase = phase;
            Dock(comer, other, comer.Vehicle.Data.Phases[phase]);

        }

    }

    // The phase from here on in which a craft docks with another, or -1.
    private static int Docking(Vessel vessel, Vessel mate) {

        var phases = vessel.Vehicle.Data.Phases;
        var at = vessel.Guide.Phase;

        for (var i = 0; i < phases.Count && at >= 0; i++) {

            if (phases[at].Program == "dock" && vessel.Vehicle.StageIndex(phases[at].Mate ?? "") is >= 0 and var stage && mate.Stages[stage]) {

                return at;

            }

            at = vessel.Vehicle.PhaseIndex(phases[at].Next);

        }

        return -1;

    }

    // The one that came in takes the other along, unless its phase says that it is the other's from here on.
    private void Dock(Vessel comer, Vessel other, PhaseData phase) {

        // Under the pilot's hand it may come in too fast for the latches.
        if (!comer.Guide.Engaged && comer == Focus && !DockSight.Between(comer, other).Meets) {

            return;

        }

        var stays = phase.Get("joins", 0) > 0;
        var (guest, host) = stays ? (comer, other) : (other, comer);
        var watched = Focus == guest || Focus == host;
        var turn = doubleQuat.Conjugate(host.Rotation);
        var total = guest.Mass.Mass + host.Mass.Mass;
        var speed = (guest.Velocity * guest.Mass.Mass + host.Velocity * host.Mass.Mass) / total;

        guest.Host = host.Id;
        guest.HostPosition = turn * (guest.Position - host.Position);
        guest.HostRotation = doubleQuat.Normalize(turn * guest.Rotation);
        (guest.SeatPosition, guest.SeatRotation) = Seat(guest, host);
        guest.Situation = VesselSituation.Docked;
        guest.Shove = host.Shove = double3.Zero;
        guest.Controls.Throttle = 0;
        guest.Pending.Clear();
        Array.Fill(guest.StageLit, false);

        if (guest.Body >= 0) {

            _bodies.Destroy(guest.Body);
            guest.Body = -1;

        }

        Load(host);
        host.UpdateMass();
        host.Velocity = speed;
        host.AngularVelocity = double3.Zero;
        host.StateDirty = true;
        host.ShapeDirty = true;

        Note($"{comer.Name} docked.");
        EnterPhase(guest, null, Time);
        EnterPhase(host, host.Phase?.Next, Time);

        if (watched) {

            Focus = host;

        }

    }

    public void Undock(Vessel guest, string? phase) {

        if (Host(guest) is not { } host) {

            return;

        }

        var total = guest.Mass.Mass + host.Mass.Mass - host.Burden.Mass;
        var push = host.Rotation * CollarTurn(host) * double3.UnitY * SpringSpeed;
        var alone = host.Mass.Mass - host.Burden.Mass;

        FollowHost(guest);
        guest.Host = -1;
        guest.Situation = VesselSituation.Flying;
        guest.Flown = true;
        guest.Controls = host.Controls;
        guest.Controls.Throttle = 0;
        guest.Controls.Input = double3.Zero;
        guest.SasTarget = guest.Rotation;
        guest.Guide.Engaged = host.Guide.Engaged;
        guest.Guide.Arrive = host.Guide.Arrive;
        guest.LiftoffTime = host.LiftoffTime;
        guest.Trail = host.Trail;
        guest.StateDirty = true;
        guest.ShapeDirty = true;
        guest.Environment = host.Environment;

        var middle = host.CenterOfMass;

        host.Burden = default;
        host.UpdateMass();
        host.Velocity += double3.Cross(host.AngularVelocity, host.CenterOfMass - middle) - push * (guest.Mass.Mass / total);
        host.ShapeDirty = true;
        host.StateDirty = true;
        guest.Velocity += push * (alone / total);

        Note($"{guest.Name} undocked.");
        EnterPhase(guest, phase, Time);

    }

    // Weighs what a craft carries at its collar.
    private void Load(Vessel vessel) {

        vessel.Burden = default;

        if (Guest(vessel) is not { } guest) {

            return;

        }

        var mass = guest.Mass;

        // Upside down and at any turn about the axis it is as wide one way as the other.
        var across = (mass.Inertia.Diagonal.X + mass.Inertia.Diagonal.Z) / 2;

        mass.CenterOfMass = guest.HostPosition + guest.HostRotation * mass.CenterOfMass;
        mass.Inertia = new InertiaTensor { Xx = across, Yy = mass.Inertia.Yy, Zz = across };
        vessel.Burden = mass;

    }

    // What goes on aboard a craft that is carried.
    private void Carry(Vessel vessel, double deltaTime, double time) {

        var share = 1 - Math.Exp(-deltaTime / LatchSeconds * 3);

        vessel.HostPosition += (vessel.SeatPosition - vessel.HostPosition) * share;
        vessel.HostRotation = doubleQuat.Normalize(doubleQuat.Slerp(vessel.HostRotation, vessel.SeatRotation, share));

        Vent(vessel, deltaTime);
        vessel.UpdatePoses(deltaTime);
        vessel.UpdateMass();
        FlightDynamics.UpdateEnvironment(vessel, _system, time);
        FlightDynamics.UpdateEngines(vessel, deltaTime);
        Thrusters.Shut(vessel, deltaTime);

    }

    private void FollowHosts() {

        foreach (var vessel in _vessels) {

            if (vessel.Situation == VesselSituation.Docked) {

                FollowHost(vessel);

            }

        }

    }

    private void FollowHost(Vessel vessel) {

        if (Host(vessel) is not { } host) {

            return;

        }

        vessel.Rotation = doubleQuat.Normalize(host.Rotation * vessel.HostRotation);
        vessel.Position = host.Position + host.Rotation * vessel.HostPosition;
        vessel.AngularVelocity = host.AngularVelocity;
        vessel.Velocity = host.Velocity + double3.Cross(host.AngularVelocity, vessel.CenterOfMass - host.CenterOfMass);
        vessel.Trail = host.Trail;

    }

}
