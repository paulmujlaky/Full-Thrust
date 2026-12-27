using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

public enum ArmWork {

    Grapple,
    Lift,
    Release,
    Stow,

}

// A robot arm at work, seen from the side with the nose to the right and the hold opening upwards: metres along the hold from its foot, and over its sill.
public sealed class ArmView {

    // Foot of the first joint, each joint after it, and the grip.
    public List<double2> Joints { get; } = [];

    public ArmWork Work { get; private init; }

    public bool Holds { get; private init; }

    // How far its grip has closed.
    public double Grasp { get; private init; }

    public double Hold { get; private init; }

    public double Depth { get; private init; }

    public string Name { get; private init; } = "";

    public double Mass { get; private init; }

    // Foot and head of the load, and how wide it is; not there once it is let go.
    public bool Loaded { get; private init; }

    public double2 Foot { get; private init; }

    public double2 Head { get; private init; }

    public double Width { get; private init; }

    public double Height => Joints[^1].Y;

    // The arm of the stage that flies, as long as it is out of its cradle.
    public static ArmView? Of(Vessel vessel) {

        for (var s = vessel.Stages.Length - 1; s >= 0; s--) {

            if (vessel.Stages[s] && vessel.Vehicle.Stages[s].Data.Reach is { } reach) {

                return Of(vessel, vessel.Vehicle.Stages[s], reach);

            }

        }

        return null;

    }

    // Share of the arm's way over which it closes its grip.
    private const double Closing = 0.02;

    private static ArmView? Of(Vessel vessel, StageDefinition stage, ReachData reach) {

        var group = vessel.Vehicle.GroupIndex(reach.Group);
        var share = vessel.GroupFraction[group];

        if (share <= 0 && vessel.GroupTarget[group] <= 0 || share >= 1) {

            return null;

        }

        double2 Seen(double3 point) => new(point.Y - stage.Origin.Y - reach.Bottom, stage.Origin.X - point.X);

        var load = Array.FindIndex(vessel.Vehicle.Parts, p => p.Data.Id == reach.Load);
        var loaded = load >= 0 && vessel.Parts[load];
        var part = vessel.Vehicle.Parts[load];

        var sight = new ArmView {

            Work = !loaded ? ArmWork.Stow : share < reach.Take ? ArmWork.Grapple : share < reach.Held ? ArmWork.Lift : ArmWork.Release,
            Holds = loaded && share >= reach.Take,
            Grasp = loaded ? Math.Clamp((share - reach.Take) / Closing + 1, 0, 1) : 0,

            Hold = reach.Top - reach.Bottom,
            Depth = reach.Depth,

            Name = part.Data.Name,
            Mass = part.Data.Mass,

            Loaded = loaded,
            Foot = Seen(vessel.PartPoses[load].Position),
            Head = Seen(vessel.PartPoses[load].Position + vessel.PartPoses[load].Rotation * new double3(0, reach.Length, 0)),
            Width = reach.Width,

        };

        foreach (var id in reach.Joints) {

            sight.Joints.Add(Seen(vessel.PartPoses[Array.FindIndex(vessel.Vehicle.Parts, p => p.Data.Id == id)].Position));

        }

        var hand = vessel.PartPoses[Array.FindIndex(vessel.Vehicle.Parts, p => p.Data.Id == reach.Joints[^1])];

        sight.Joints.Add(Seen(hand.Position + hand.Rotation * VehicleDefinition.Vector(reach.Grip, "arm grip")));

        return sight;

    }

}
