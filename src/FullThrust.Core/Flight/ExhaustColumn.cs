using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

// The exhaust of one stage as whatever stands in it feels it: momentum spreading from the bells in a Gaussian cone.
public readonly record struct ExhaustColumn(double3 Exit, double3 Axis, double Radius, double Spread, double Thrust) {

    // Past this the gas is too thin to matter.
    public const double Range = 400;

    private const double SpreadDense = 0.10;
    private const double SpreadVacuum = 0.34;

    private const double CrossflowDrag = 0.5;
    private const int SideSlices = 8;
    private const int RimSamples = 6;

    // Gas slides off a pointed nose where a flat end stops it.
    private const double NoseShare = 0.4;

    // An open hot-stage ring lets most of the gas out sideways before it reaches the dome.
    private const double VentedShare = 0.4;

    private const double DebrisArea = 12;

    // Two flows start to clash past a right angle, and clash in full where their directions' dot product falls to minus this.
    private const double FullyOpposed = 0.7;

    // Natural logs of flux over which one flow gives way to the other.
    private const double Contest = 0.7;

    // Cosines of how far two exhausts are off blowing straight at each other's bells, from which they start to press on each other and at which they do in full.
    private const double Glancing = 0.72;
    private const double HeadOn = 0.95;

    private const int RaySamples = 4;
    private const int SearchSteps = 48;
    private const double Sharpness = 4;

    // The gas fans out as if from a point behind the bells.
    public double3 Apex => Exit - Axis * (Radius / Spread);

    public static bool TryFrom(Vessel vessel, int stage, out ExhaustColumn column) {

        var vehicle = vessel.Vehicle;
        var exit = double3.Zero;
        var axis = double3.Zero;
        var thrust = 0.0;
        var strongest = -1;

        column = default;

        if (!vessel.Stages[stage]) {

            return false;

        }

        foreach (var e in vehicle.Stages[stage].Engines) {

            var push = vessel.Engines[e].Thrust;

            if (push <= 0) {

                continue;

            }

            var down = -vehicle.Engines[e].Push(vessel.Engines[e].Gimbal);

            exit += (vehicle.Engines[e].Position + down * vehicle.Engines[e].Engine.Data.Length) * push;
            axis += down * push;
            thrust += push;
            strongest = strongest < 0 || push > vessel.Engines[strongest].Thrust ? e : strongest;

        }

        if (strongest < 0) {

            return false;

        }

        exit /= thrust;

        var spread = 0.0;

        foreach (var e in vehicle.Stages[stage].Engines) {

            var off = vehicle.Engines[e].Position - exit;

            spread += vessel.Engines[e].Thrust * (off.X * off.X + off.Z * off.Z);

        }

        var engine = vehicle.Engines[strongest].Engine;
        var thinning = engine.Thinning(vessel.Environment.Air.Pressure, vessel.Engines[strongest].Level);

        column = new ExhaustColumn(
            vessel.Position + vessel.Rotation * exit,
            vessel.Rotation * double3.Normalize(axis),
            Math.Sqrt(spread / thrust) + engine.Data.ExitDiameter * 0.5,
            double.Lerp(SpreadDense, SpreadVacuum, thinning),
            thrust);

        return true;

    }

    // Momentum flux in pascals at a point, and the way the gas moves there.
    public double Flux(double3 point, out double3 flow) {

        var offset = point - Exit;
        var depth = double3.Dot(offset, Axis);

        flow = Axis;

        if (depth < -Radius) {

            return 0;

        }

        var width = Radius + Spread * Math.Max(depth, 0);
        var aside = offset - Axis * depth;

        flow = double3.Normalize(Axis + aside * (Spread / width));

        return Thrust / (Math.PI * width * width) * Math.Exp(-aside.LengthSquared() / (width * width));

    }

    // Where it presses on a cylinder, and how hard: the mean over its ends and side, weighed towards where it presses hardest, so that it slides along as the cylinder turns.
    public double PressOn(double3 fore, double3 aft, double radius, out double3 point, out double3 normal) {

        const int Places = 32;

        var length = (fore - aft).Length();
        var up = double3.NormalizeOrZero(fore - aft);
        var end = Math.PI * radius * radius;
        var slice = 2 * radius * length / Places;
        var weights = 0.0;
        var pressure = 0.0;

        point = double3.Zero;
        normal = double3.Zero;

        for (var i = -2; i < Places; i++) {

            var place = i == -2 ? fore : aft + (fore - aft) * (Math.Max(i + 0.5, 0) / Places);
            var toward = Exit - place;
            var way = i == -2 ? up : i == -1 ? -up : double3.NormalizeOrZero(toward - up * double3.Dot(toward, up));
            var at = i < 0 ? place : place + way * radius;
            var press = Flux(at, out var flow) * Math.Max(-double3.Dot(flow, way), 0);
            var weight = press * press * press * (i < 0 ? end : slice);

            weights += weight;
            pressure += weight * press;
            point += at * weight;
            normal += way * weight;

        }

        if (weights <= 0) {

            return 0;

        }

        point /= weights;
        normal = double3.NormalizeOrZero(normal);

        return pressure / weights;

    }

    // Natural log of the flux at a point as another exhaust meets it: with a wider skirt than Flux gives it, and as strong behind the bells as at them, since nothing gets past a burning stage. Mirrored by PlumeFlux in plume_common.glsl.
    public double LogFlux(double3 point, out double3 flow) {

        var offset = point - Exit;
        var along = double3.Dot(offset, Axis);
        var width = Radius + Spread * Math.Max(along, 0);
        var aside = (offset - Axis * along) / width;

        flow = double3.Normalize(Axis + aside * Spread);

        return Math.Log(Thrust / (Math.PI * width * width)) - 1.2 * Math.Log(1 + aside.LengthSquared());

    }

    // How squarely two flows meet, from 0 to 1.
    private static double Opposition(double3 flow, double3 against) => Smooth(0, FullyOpposed, -double3.Dot(flow, against));

    // Share of this exhaust that reaches a point when another one blows against it: whatever loses the contest anywhere on the way there is turned aside.
    public double Share(double3 point, in ExhaustColumn rival) {

        var apex = Apex;
        var share = 1.0;

        for (var i = 1; i <= RaySamples; i++) {

            var sample = apex + (point - apex) * ((double)i / RaySamples);

            if (double3.Dot(sample - Exit, Axis) < 0) {

                continue;

            }

            var lead = LogFlux(sample, out var flow) - rival.LogFlux(sample, out var against);

            share = Math.Min(share, double.Lerp(1, Smooth(-Contest, Contest, lead), Opposition(flow, against)));

        }

        return share;

    }

    // How directly two exhausts blow at each other, from 0 to 1: that of a stage still turning only brushes past.
    public double Facing(in ExhaustColumn rival) {

        var line = double3.NormalizeOrZero(rival.Exit - Exit);
        var aim = Math.Min(double3.Dot(Axis, line), -double3.Dot(rival.Axis, line));

        return Smooth(Glancing, HeadOn, Math.Min(aim, -double3.Dot(Axis, rival.Axis)));

    }

    // Finds where two exhausts blowing against each other press hardest and the flux there; zero when they miss each other.
    public double Meet(in ExhaustColumn rival, out double3 point) {

        var line = rival.Exit - Exit;
        var gap = line.Length();
        var best = double.NegativeInfinity;

        point = Exit + line * 0.5;

        if (gap < 1e-3) {

            return 0;

        }

        for (var i = 1; i < 12; i++) {

            var guess = Exit + line * (i / 12.0);
            var press = Press(this, rival, guess);

            if (press > best) {

                (best, point) = (press, guess);

            }

        }

        // Steps along and across the line between them, as the contact is far thinner one way than the other.
        var along = line / gap;
        var side = double3.Normalize(double3.Cross(along, Math.Abs(along.Y) < 0.9 ? double3.UnitY : double3.UnitX));
        var up = double3.Cross(along, side);
        var step = gap / 8;

        for (var i = 0; i < SearchSteps && step > gap * 1e-3; i++) {

            var better = point;

            foreach (var way in (ReadOnlySpan<double3>)[along, -along, side, -side, up, -up]) {

                var press = Press(this, rival, point + way * step);

                if (press > best) {

                    (best, better) = (press, point + way * step);

                }

            }

            if (better == point) {

                step *= 0.5;

            }

            point = better;

        }

        return double.IsNegativeInfinity(best) ? 0 : Math.Exp(best);

    }

    // Log of the pressure two flows build up between them: a rounded-off minimum, as the weaker one sets it.
    private static double Press(in ExhaustColumn first, in ExhaustColumn second, double3 point) {

        if (double3.Dot(point - first.Exit, first.Axis) < 0 || double3.Dot(point - second.Exit, second.Axis) < 0) {

            return double.NegativeInfinity;

        }

        var a = first.LogFlux(point, out var flow);
        var b = second.LogFlux(point, out var against);

        return Math.Log(Opposition(flow, against)) - Math.Log(Math.Exp(-Sharpness * a) + Math.Exp(-Sharpness * b)) / Sharpness;

    }

    private static double Smooth(double from, double to, double value) {

        var t = Math.Clamp((value - from) / (to - from), 0, 1);

        return t * t * (3 - 2 * t);

    }

    // Force and torque about its centre of mass on every stage of a vessel below `ceiling`, and the flux its ends take, which heats them. An exhaust of its own blowing back shields it.
    public void Wash(Vessel target, int ceiling, ReadOnlySpan<ExhaustColumn> shields, out double3 force, out double3 torque) {

        var center = target.CenterOfMass;

        force = double3.Zero;
        torque = double3.Zero;

        if (target.IsDebris) {

            force = Felt(center, shields, out var push) * DebrisArea * push;

            return;

        }

        var up = target.Rotation * double3.UnitY;
        var beside = ceiling < target.Stages.Length && (ceiling == target.LowestStage || target.Aside(ceiling));

        for (var s = 0; s < Math.Min(ceiling, target.Stages.Length); s++) {

            // What is strapped beside a burning stage does not stand under it.
            if (!target.Stages[s] || beside && target.Aside(s)) {

                continue;

            }

            var stage = target.Vehicle.Stages[s];
            var axis = target.Rotation * stage.Axis;
            var width = Radius + Spread * Math.Max(double3.Dot(target.Position + axis + up * stage.Base - Exit, Axis), 0);

            // Vents that face one way let the gas trapped above the dome push off centre.
            var vent = target.Rotation * VehicleDefinition.OnRing(stage.Data.BlastOffset, stage.Data.BlastAzimuthDeg * Math.PI / 180, 0);

            target.Wash[s].Fore += Strike(target, stage, stage.Top, up, vent, stage.Data.NoseLength > 0 ? NoseShare : stage.Data.BlastOffset > 0 ? VentedShare : 1, center, shields, ref force, ref torque);
            target.Wash[s].Aft += Strike(target, stage, stage.Base, -up, double3.Zero, 1, center, shields, ref force, ref torque);

            var slice = stage.Data.Length / SideSlices;

            for (var i = 0; i < SideSlices; i++) {

                var height = stage.Base + slice * (i + 0.5);
                var point = target.Position + axis + up * height;
                var flux = Felt(point, shields, out var flow);
                var across = flow - up * double3.Dot(flow, up);
                var push = across * (0.5 * CrossflowDrag * flux * across.Length() * Math.Min(stage.WidthAt(height), Math.Sqrt(Math.PI) * width) * slice);

                force += push;
                torque += double3.Cross(point - center, push);

            }

        }

    }

    // Flux at a point after whatever blows against it has turned its share aside.
    private double Felt(double3 point, ReadOnlySpan<ExhaustColumn> shields, out double3 flow) {

        var flux = Flux(point, out flow);

        foreach (var shield in shields) {

            flux *= flux > 0 ? Share(point, shield) : 1;

        }

        return flux;

    }

    // Gas stopped by a stage's end; returns the mean flux on it.
    private double Strike(Vessel target, StageDefinition stage, double height, double3 normal, double3 vent, double share, double3 center, ReadOnlySpan<ExhaustColumn> shields, ref double3 force, ref double3 torque) {

        var middle = target.Position + target.Rotation * (stage.Axis + new double3(0, height, 0));
        var patch = Math.PI * stage.Radius * stage.Radius / (RimSamples + 1);
        var total = 0.0;

        for (var i = 0; i <= RimSamples; i++) {

            var point = i == 0 ? middle : middle + target.Rotation * VehicleDefinition.OnRing(stage.Radius * 0.75, Math.Tau * i / RimSamples, 0);
            var flux = Felt(point, shields, out var flow);
            var facing = flux * Math.Max(-double3.Dot(flow, normal), 0);
            var push = flow * (facing * patch * share);

            total += facing;
            force += push;
            torque += double3.Cross(point + vent - center, push);

        }

        return total / (RimSamples + 1);

    }

}
