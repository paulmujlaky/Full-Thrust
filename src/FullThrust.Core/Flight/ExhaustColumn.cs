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

            var down = -double3.Normalize(double3.UnitY + double3.Cross(vessel.Engines[e].Gimbal, double3.UnitY));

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

    // Force and torque about its centre of mass on every stage of a vessel below `ceiling`, and the flux its ends take, which heats them.
    public void Wash(Vessel target, int ceiling, out double3 force, out double3 torque) {

        var center = target.CenterOfMass;

        force = double3.Zero;
        torque = double3.Zero;

        if (target.IsDebris) {

            force = Flux(center, out var push) * DebrisArea * push;

            return;

        }

        var up = target.Rotation * double3.UnitY;

        for (var s = 0; s < Math.Min(ceiling, target.Stages.Length); s++) {

            if (!target.Stages[s]) {

                continue;

            }

            var stage = target.Vehicle.Stages[s];
            var width = Radius + Spread * Math.Max(double3.Dot(target.Position + up * stage.Base - Exit, Axis), 0);

            // Vents that face one way let the gas trapped above the dome push off centre.
            var vent = target.Rotation * VehicleDefinition.OnRing(stage.Data.BlastOffset, stage.Data.BlastAzimuthDeg * Math.PI / 180, 0);

            target.Wash[s].Fore += Strike(target, stage, stage.Top, up, vent, stage.Data.NoseLength > 0 ? NoseShare : stage.Data.BlastOffset > 0 ? VentedShare : 1, center, ref force, ref torque);
            target.Wash[s].Aft += Strike(target, stage, stage.Base, -up, double3.Zero, 1, center, ref force, ref torque);

            var slice = stage.Data.Length / SideSlices;

            for (var i = 0; i < SideSlices; i++) {

                var height = stage.Base + slice * (i + 0.5);
                var point = target.Position + up * height;
                var flux = Flux(point, out var flow);
                var across = flow - up * double3.Dot(flow, up);
                var push = across * (0.5 * CrossflowDrag * flux * across.Length() * Math.Min(stage.WidthAt(height), Math.Sqrt(Math.PI) * width) * slice);

                force += push;
                torque += double3.Cross(point - center, push);

            }

        }

    }

    // Gas stopped by a stage's end; returns the mean flux on it.
    private double Strike(Vessel target, StageDefinition stage, double height, double3 normal, double3 vent, double share, double3 center, ref double3 force, ref double3 torque) {

        var middle = target.Position + target.Rotation * new double3(0, height, 0);
        var patch = Math.PI * stage.Radius * stage.Radius / (RimSamples + 1);
        var total = 0.0;

        for (var i = 0; i <= RimSamples; i++) {

            var point = i == 0 ? middle : middle + target.Rotation * VehicleDefinition.OnRing(stage.Radius * 0.75, Math.Tau * i / RimSamples, 0);
            var flux = Flux(point, out var flow);
            var facing = flux * Math.Max(-double3.Dot(flow, normal), 0);
            var push = flow * (facing * patch * share);

            total += facing;
            force += push;
            torque += double3.Cross(point + vent - center, push);

        }

        return total / (RimSamples + 1);

    }

}
