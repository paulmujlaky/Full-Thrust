using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// Finds the angles an arm's joints go through to take a load out of a hold, hold it out, let go and fold away again.
internal static class ArmPlanner {

    // Shares of its whole way: out of its cradle, in front of the load, at it, holding it, up and out, still there, clear of it again, and home.
    private const double Out = 0.06;
    private const double Before = 0.22;
    private const double There = 0.30;
    private const double Holding = 0.34;
    public const double Held = 0.70;
    private const double Letting = 0.74;
    private const double Clear = 0.80;

    // Share at which the load goes over to the arm.
    public const double Take = 0.32;

    // Metres it stops short of a load first, and steps in which it is lifted.
    private const double Short = 1.5;
    private const int Lifts = 12;

    private const int Sweeps = 400;
    private const double Ease = 0.02;

    // The pedestal is leant out in the first of these shares and back in the last.
    private const double Leaning = 0.04;

    private readonly record struct Joint(double3 Place, double3 Axis, double Least, double Most);

    public static void Plan(StageData stage, ArmData arm, PartData load, double3 grapple, double3 facing) {

        var parts = arm.Joints.ConvertAll(id => stage.Parts.Find(p => p.Id == id) ?? throw new InvalidDataException($"{stage.Id} has no arm joint '{id}'."));

        var pedestal = stage.Parts.Find(p => p.Id == arm.Pedestal)?.Motions.Find(m => m.Group == arm.Group);
        var foot = pedestal is null ? default : new Joint(VehicleDefinition.Vector(stage.Parts.Find(p => p.Id == arm.Pedestal)!.At!, "arm pedestal"), double3.Normalize(VehicleDefinition.Vector(pedestal.Axis, "arm pedestal axis")), 0, 0);
        var lean = pedestal is null ? doubleQuat.Identity : doubleQuat.CreateFromAxisAngle(foot.Axis, pedestal.AngleDeg * Math.PI / 180);

        // Everything is solved as if the pedestal stood still and the world leant instead.
        double3 Leant(double3 point) => foot.Place + doubleQuat.Conjugate(lean) * (point - foot.Place);

        var joints = parts.Select((part, i) => new Joint(

            VehicleDefinition.Vector(part.At!, "arm joint"),
            double3.Normalize(VehicleDefinition.Vector(part.Motions.Find(m => m.Group == arm.Group)!.Axis, "arm joint axis")),
            arm.Limits[i][0] * Math.PI / 180,
            arm.Limits[i][1] * Math.PI / 180

        )).ToArray();

        var grip = joints[^1].Place + VehicleDefinition.Vector(arm.Grip, "arm grip");
        var reach = double3.Normalize(VehicleDefinition.Vector(arm.Reach, "arm reach"));

        facing = double3.Normalize(facing);

        if (pedestal is not null) {

            pedestal.Keys = [[0, 0], [Leaning, pedestal.AngleDeg], [1 - Leaning, pedestal.AngleDeg], [1, 0]];
            pedestal.Seconds = arm.Seconds;

        }

        var keys = joints.Select(_ => new List<double[]> { new double[] { 0, 0 } }).ToArray();
        var angles = new double[joints.Length];

        var way = doubleQuat.Conjugate(lean) * -facing;
        doubleQuat? level = null;

        void Go(double share, double3 point, bool still = false) {

            if (!still) {

                Reach(joints, angles, grip, reach, Leant(point), way, level);

            }

            for (var j = 0; j < angles.Length; j++) {

                keys[j].Add([share, angles[j] * 180 / Math.PI]);

            }

        }

        // Up out of its cradle first, so that nothing swings through the load.
        var up = -double3.UnitX;

        Rise(joints, angles, arm);
        Go(Out, default, true);
        Bend(joints, angles, grip, reach, Leant(grapple + facing * Short), way);
        Go(Before, grapple + facing * Short);
        Go(There, grapple);

        // The load stays as it lay, so that it comes out straight.
        level = Place(joints, angles, grip).Turn;

        Go(Holding, grapple, true);

        for (var i = 1; i <= Lifts; i++) {

            var along = (double)i / Lifts;

            // Straight up until it is out of the hold, and only then ahead.
            Go(double.Lerp(Holding, Held, along), grapple + up * (arm.Lift * along) + double3.UnitY * (arm.Ahead * Math.Max(along * 2 - 1, 0)));

        }

        var end = grapple + up * arm.Lift + double3.UnitY * arm.Ahead;

        Go(Letting, end, true);
        Go(Clear, end + facing * Short);
        Rise(joints, angles, arm);
        Go(1 - Out, default, true);
        Array.Clear(angles);
        Go(1, default, true);

        for (var j = 0; j < parts.Count; j++) {

            var motion = parts[j].Motions.Find(m => m.Group == arm.Group)!;

            motion.Keys = keys[j];
            motion.Seconds = arm.Seconds;

        }

        load.On = parts[^1].Id;
        load.Take = new TakeData { Group = arm.Group, At = Take };

    }

    // An arm can bend several ways to one place: takes the one that gets there with the least turning.
    private static void Bend(Joint[] joints, double[] angles, double3 grip, double3 reach, double3 point, double3 way) {

        var best = double.MaxValue;
        var chosen = (double[])angles.Clone();

        for (var start = 0; start < 1 << joints.Length; start++) {

            var trial = joints.Select((joint, j) => (start >> j & 1) == 0 ? Math.Max(joint.Least, -Math.PI) * 0.35 : Math.Min(joint.Most, Math.PI) * 0.35).ToArray();

            Reach(joints, trial, grip, reach, point, way, null);

            var (place, turn) = Place(joints, trial, grip);
            var worth = ((place - point).Length() + (turn * reach - way).Length()) * 1000 + trial.Sum(a => a * a);

            if (worth < best) {

                best = worth;
                chosen = trial;

            }

        }

        chosen.CopyTo(angles, 0);

    }

    // Lifts the arm at its second joint alone.
    private static void Rise(Joint[] joints, double[] angles, ArmData arm) {

        Array.Clear(angles);

        var lifted = joints.Length > 1 ? Math.Min(joints[1].Most, 25 * Math.PI / 180) : 0;

        angles[1] = lifted;

        // Whichever way takes the grip up.
        var grip = joints[^1].Place + VehicleDefinition.Vector(arm.Grip, "arm grip");

        if (Place(joints, angles, grip).Point.X > grip.X && joints[1].Least < 0) {

            angles[1] = -Math.Min(-joints[1].Least, 25 * Math.PI / 180);

        }

    }

    // Where a point fixed to the last joint is with the joints turned so far, and the turn it has made.
    private static (double3 Point, doubleQuat Turn) Place(Joint[] joints, double[] angles, double3 point) {

        var turn = doubleQuat.Identity;

        for (var j = joints.Length - 1; j >= 0; j--) {

            var own = doubleQuat.CreateFromAxisAngle(joints[j].Axis, angles[j]);

            point = joints[j].Place + own * (point - joints[j].Place);
            turn = own * turn;

        }

        return (point, turn);

    }

    // Moves the joints from where they are until the grip is at a point and reaches one way, by damped least squares.
    private static void Reach(Joint[] joints, double[] angles, double3 grip, double3 reach, double3 point, double3 way, doubleQuat? level) {

        const double Probe = 1e-5;
        const int Rows = 9;

        var side = double3.Normalize(double3.Cross(reach, Math.Abs(reach.X) < 0.9 ? double3.UnitX : double3.UnitZ));

        var count = joints.Length;

        double[] Miss(double[] at) {

            var (place, turn) = Place(joints, at, grip);
            var off = place - point;
            var aim = (turn * reach - (level is { } held ? held * reach : way)) * 4;
            var roll = level is { } kept ? (turn * side - kept * side) * 4 : double3.Zero;

            return [off.X, off.Y, off.Z, aim.X, aim.Y, aim.Z, roll.X, roll.Y, roll.Z];

        }

        for (var sweep = 0; sweep < Sweeps; sweep++) {

            var miss = Miss(angles);

            if (miss.Sum(m => m * m) < 1e-10) {

                return;

            }

            var slopes = new double[Rows, count];

            for (var j = 0; j < count; j++) {

                var moved = (double[])angles.Clone();

                moved[j] += Probe;

                var other = Miss(moved);

                for (var r = 0; r < Rows; r++) {

                    slopes[r, j] = (other[r] - miss[r]) / Probe;

                }

            }

            // (J'J + e)x = -J'm, solved by elimination.
            var normal = new double[count, count + 1];

            for (var a = 0; a < count; a++) {

                for (var b = 0; b < count; b++) {

                    for (var r = 0; r < Rows; r++) {

                        normal[a, b] += slopes[r, a] * slopes[r, b];

                    }

                }

                normal[a, a] += Ease;

                for (var r = 0; r < Rows; r++) {

                    normal[a, count] -= slopes[r, a] * miss[r];

                }

            }

            for (var a = 0; a < count; a++) {

                for (var b = a + 1; b < count; b++) {

                    var share = normal[b, a] / normal[a, a];

                    for (var c = a; c <= count; c++) {

                        normal[b, c] -= share * normal[a, c];

                    }

                }

            }

            for (var a = count - 1; a >= 0; a--) {

                for (var b = a + 1; b < count; b++) {

                    normal[a, count] -= normal[a, b] * normal[b, count];

                }

                normal[a, count] /= normal[a, a];

            }

            for (var j = 0; j < count; j++) {

                angles[j] = Math.Clamp(angles[j] + Math.Clamp(normal[j, count], -0.2, 0.2), joints[j].Least, joints[j].Most);

            }

        }

    }

}
