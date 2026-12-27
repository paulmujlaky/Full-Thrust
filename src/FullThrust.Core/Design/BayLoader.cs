using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// Lays a load into a stage's hold, and works out how its arm lifts it out.
internal static class BayLoader {

    // Metres a second springs throw out what no arm holds, and that a load is let go at from the arm.
    private const double Spring = 1.1;
    private const double Cradled = 0.12;
    private const double Letting = 0.05;

    // Seconds a cradle takes to tip up.
    public const double Tipping = 120;

    public const string Part = "payload";
    public const string Cradle = "cradle";

    public static void Load(StageData stage, KitData kit, BayData bay, CargoDesign? cargo, MissionDesign mission, DesignLibrary library, List<string> problems) {

        var id = mission.Cargo.Length > 0 ? mission.Cargo : mission.Steps.Exists(s => s.Do == "deploy") ? cargo?.Payload ?? "" : "";

        if (id.Length == 0) {

            return;

        }

        var payload = library.Payload(id);
        var mass = cargo is { Mass: > 0 } && mission.Cargo.Length == 0 ? cargo.Mass : payload.Mass;

        if (payload.Height > bay.Top - bay.Bottom || payload.Width > bay.Diameter) {

            problems.Add($"{payload.Name} does not fit the payload bay.");

        }

        var foot = new double3(bay.Off, bay.Bottom + payload.Seat, 0);
        var turn = VehicleDefinition.AboutAxis(payload.YawDeg * Math.PI / 180);
        var held = kit.Arm is { } arm && payload.Grapple.Length == 3 && stage.Parts.Exists(p => p.Id == arm.Joints[0]);

        var body = new PartData {

            Id = Part,
            Name = payload.Name,
            Model = payload.Model,
            Shape = payload.Model is null ? new HullPieceData { Shape = "barrel", Foot = payload.Width, Length = payload.Height } : null,
            At = [foot.X, foot.Y, foot.Z],
            RotationDeg = [0, payload.YawDeg, 0],
            Mass = mass,
            CenterOfMass = [0, payload.Middle > 0 ? payload.Middle : payload.Height / 2, 0],
            Jettison = Part,
            Payload = true,
            Push = payload.Tilt > 0 ? [0, Cradled, 0] : Along(turn, new double3(held ? -Letting : -Spring, 0, 0)),

        };

        if (payload.Tilt > 0) {

            var axis = Along(turn, double3.UnitZ);

            body.Motions.Add(new MotionData { Group = Cradle, Pivot = [0, payload.Hinge, 0], Axis = axis, AngleDeg = payload.Tilt, Seconds = Tipping });

        }

        stage.Parts.Add(body);

        foreach (var child in StageBuilder.Copy(payload.Parts)) {

            var place = foot + turn * (child.At is [var x, var y, var z] ? new double3(x, y, z) : VehicleDefinition.OnRing(child.RingRadius, child.PhaseDeg * Math.PI / 180, child.Y));

            child.Id = $"{Part}-{child.Id}";
            child.On = child.On is null ? Part : $"{Part}-{child.On}";
            child.At = [place.X, place.Y, place.Z];
            child.RotationDeg = [child.RotationDeg[0], child.RotationDeg[1] + payload.YawDeg, child.RotationDeg[2]];

            foreach (var motion in child.Motions) {

                motion.Group = $"{Part}-{motion.Group}";

            }

            stage.Parts.Add(child);

        }

        if (held) {

            ArmPlanner.Plan(stage, kit.Arm!, body, foot + turn * Vector(payload.Grapple), turn * Vector(payload.Facing));

            stage.Reach = new ReachData {

                Group = kit.Arm!.Group,
                Load = Part,
                Joints = kit.Arm.Joints,
                Grip = kit.Arm.Grip,

                Take = ArmPlanner.Take,
                Held = ArmPlanner.Held,

                Bottom = bay.Bottom,
                Top = bay.Top,
                Depth = bay.Diameter / 2,

                Length = payload.Height,
                Width = payload.Width,

            };

        }

    }

    private static double[] Along(doubleQuat turn, double3 way) {

        var own = doubleQuat.Conjugate(turn) * way;

        return [own.X, own.Y, own.Z];

    }

    private static double3 Vector(double[] values) => VehicleDefinition.Vector(values, "payload place");

}
