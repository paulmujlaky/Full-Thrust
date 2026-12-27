using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

// Cold-gas thrusters: each a valve that is open or shut, pushing from where it stands. They turn the vessel only as far as nothing else does.
public static class Thrusters {

    // Vacuum thrust over throat area times tank pressure, for a throat with a short flare.
    private const double ThrustCoefficient = 1.35;

    // Shortest a valve opens for, in seconds.
    private const double LeastPulse = 0.06;

    // Turning acceleration in rad/s^2 that sets an axis off, held between two shares of what its thrusters can do, and the share of that at which it rests again.
    private const double Trigger = 0.004;
    private const double LeastTrigger = 0.15;
    private const double MostTrigger = 0.5;

    // Of what little it weighs, for a craft whose thrusters are strong for it, and the pressure of the flow from which it would only fight the air with that.
    private const double LightTrigger = 0.02;
    private const double Eager = 2;
    private const double Windy = 5;
    private const double Rest = 0.7;

    // Duty too small to bother a valve with, and duty at which it no longer shuts in between.
    private const double LeastDuty = 0.06;
    private const double MostDuty = 0.9;

    // How much a stray push weighs against a stray turn, and gas spent against either; gas from a tank running low weighs more.
    private const double PushWeight = 0.06;
    private const double ShoveWeight = 1;
    private const double GasWeight = 0.004;
    private const double LowGas = 0.1;

    private const int Sweeps = 12;

    // Seconds the propellant is pushed to the bottom of its tanks before engines light in free fall.
    public const double SettleSeconds = 4;

    // Radians within which a slow turn has to be able to stop.
    private const double Stopping = 0.1;

    // Thrust over weight from which engines settle it themselves, and felt acceleration, in m/s^2, that already has.
    private const double Settled = 0.02;
    public const double FreeFall = 0.1;

    // Radians per second the thrusters turn a vessel at when nothing else helps, to save gas.
    public static double TurnRate(Vessel vessel, double3 authority) {

        var rate = (Steering(vessel) is >= 0 and var stage ? vessel.Vehicle.Stages[stage].Data.Rcs?.TurnRateDeg ?? 3 : 3) * Math.PI / 180;
        var inertia = vessel.Mass.Inertia.Diagonal;
        var pull = Math.Min(authority.X / Math.Max(inertia.X, 1), authority.Z / Math.Max(inertia.Z, 1));

        return pull > 0 ? Math.Min(rate, Math.Sqrt(2 * pull * Stopping)) : rate;

    }

    // Most torque its thrusters can make about each axis, in the vehicle frame.
    public static double3 Authority(Vessel vessel) {

        var up = double3.Zero;
        var down = double3.Zero;

        if (!Ready(vessel)) {

            return up;

        }

        for (var p = 0; p < vessel.Valves.Length; p++) {

            if (Steers(vessel, p)) {

                var torque = Torque(vessel, vessel.Vehicle.Ports[p], out _);

                up += Max(torque, double3.Zero);
                down += Max(-torque, double3.Zero);

            }

        }

        return Max(-Max(-up, -down), double3.Zero);

    }

    // Newtons its braking thrusters push it up with, all of them open.
    public static double Brake(Vessel vessel) {

        var total = 0.0;

        for (var p = 0; p < vessel.Valves.Length; p++) {

            if (vessel.Vehicle.Ports[p].Kind == PortKind.Brake && vessel.Stages[vessel.Vehicle.Ports[p].Stage]) {

                Torque(vessel, vessel.Vehicle.Ports[p], out var force);
                total += force.Y;

            }

        }

        return total;

    }

    private static bool Brakes(Vessel vessel, int port) => vessel.Braking && vessel.Stages[vessel.Vehicle.Ports[port].Stage] && vessel.Situation == VesselSituation.Flying && vessel.Fate == VesselFate.Flying;

    // Works the valves towards a torque in the vehicle frame, and leaves what they really do in the vessel's RcsForce and RcsTorque.
    public static void Update(Vessel vessel, double3 wanted, double3 authority, double deltaTime) {

        var ports = vessel.Vehicle.Ports;
        var ready = Ready(vessel);
        var settling = Settling(vessel, deltaTime) && ready;

        // Beside an engine that pushes there is only the roll to see to, unless it is one that cannot swing.
        var target = ready ? Wake(vessel, vessel.UnderPower && (vessel.Thrust <= 0 || Swinging(vessel) > 0) ? new double3(0, wanted.Y, 0) : wanted, authority) : double3.Zero;

        Span<double> duty = stackalloc double[ports.Length];

        duty.Clear();
        vessel.RcsForce = double3.Zero;
        vessel.RcsTorque = double3.Zero;

        if (settling || target != double3.Zero || ready && vessel.Shove != double3.Zero) {

            Share(vessel, target, authority, settling, duty);

        }

        for (var p = 0; p < ports.Length; p++) {

            if (ports[p].Kind is not (PortKind.Steer or PortKind.Brake)) {

                continue;

            }

            ref var valve = ref vessel.Valves[p];
            var open = ports[p].Kind == PortKind.Brake ? Brakes(vessel, p) : Opens(ref valve, duty[p], deltaTime);

            valve.Run(open ? Math.Clamp(vessel.Gas[ports[p].Tank].Pressure / GasSystem.SetPressure(vessel, ports[p].Stage), 0.01, 1) : 0, deltaTime);

            if (!open) {

                continue;

            }

            vessel.RcsTorque += Torque(vessel, ports[p], out var force);
            vessel.RcsForce += force;
            GasSystem.Draw(vessel, ports[p].Tank, GasSystem.Flow(vessel, ports[p]) * deltaTime);

        }

    }

    // Shuts every valve, for time that passes without steering.
    public static void Shut(Vessel vessel, double deltaTime) {

        vessel.RcsForce = double3.Zero;
        vessel.RcsTorque = double3.Zero;
        vessel.RcsAxes = 0;
        vessel.Settle = 0;

        for (var p = 0; p < vessel.Valves.Length; p++) {

            if (vessel.Vehicle.Ports[p].Kind == PortKind.Steer) {

                vessel.Valves[p].Owed = 0;
                vessel.Valves[p].Run(0, deltaTime);

            }

        }

    }

    // Engines that burn steer by themselves, except that a lone one cannot roll, and nothing steers what hangs on its lines.
    private static bool Ready(Vessel vessel) => vessel.Controls.Rcs && !Parachutes.Hanging(vessel) && (!vessel.UnderPower || Swinging(vessel) < 2) && vessel.Situation == VesselSituation.Flying && vessel.Fate == VesselFate.Flying;

    private static int Swinging(Vessel vessel) {

        var count = 0;

        for (var e = 0; e < vessel.Engines.Length; e++) {

            count += vessel.Vehicle.Engines[e].Gimbal && vessel.Engines[e].Thrust > 0 ? 1 : 0;

        }

        return count;

    }

    // In a stack only the lowest stage steers, or the lowest that has thrusters at all.
    private static bool Steers(Vessel vessel, int port) => vessel.Vehicle.Ports[port].Kind == PortKind.Steer && vessel.Vehicle.Ports[port].Stage == Steering(vessel);

    public static int Steering(Vessel vessel) {

        var lowest = vessel.LowestStage;

        for (var s = Math.Max(lowest, 0); s < vessel.Stages.Length; s++) {

            if (vessel.Stages[s] && vessel.Vehicle.Stages[s].Data.Rcs?.Ports.Exists(p => p.Kind == "steer") == true) {

                return s;

            }

        }

        return lowest;

    }

    private static double3 Torque(Vessel vessel, PortSlot port, out double3 force) {

        var push = Math.Max(vessel.Gas[port.Tank].Pressure * ThrustCoefficient - vessel.Environment.Air.Pressure, 0) * port.Area;

        force = port.Direction * -push;

        return double3.Cross(port.Position - vessel.Mass.CenterOfMass, force);

    }

    private static bool Settling(Vessel vessel, double deltaTime) {

        vessel.Settle = vessel.Thrust > Settled * vessel.Mass.Mass * EngineDefinition.StandardGravity ? 0 : Math.Max(vessel.Settle - deltaTime, 0);

        return vessel.Settle > 0;

    }

    // Each axis waits until enough has built up, then turns as hard as it can. It rests again soon after, as the drift it leaves is what the next spurt has to stop.
    private static double3 Wake(Vessel vessel, double3 wanted, double3 authority) {

        var inertia = vessel.Mass.Inertia.Diagonal;

        double Axis(int axis, double torque, double most, double weight) {

            var light = vessel.Environment.DynamicPressure < Windy && most * LeastTrigger > weight * LightTrigger;
            var trigger = Math.Clamp(weight * Trigger, light ? weight * LightTrigger : most * LeastTrigger, most * MostTrigger);
            var awake = (vessel.RcsAxes & 1 << axis) != 0;

            awake = most > 0 && Math.Abs(torque) > trigger * (awake ? Rest : 1);
            vessel.RcsAxes = awake ? vessel.RcsAxes | 1 << axis : vessel.RcsAxes & ~(1 << axis);

            // Strong for its weight, it would only jump from one side to the other.
            var strength = light ? Math.Min(Math.Abs(torque) * Eager, most) : most;

            return awake ? Math.CopySign(strength, torque) : 0;

        }

        return new double3(Axis(0, wanted.X, authority.X, inertia.X), Axis(1, wanted.Y, authority.Y, inertia.Y), Axis(2, wanted.Z, authority.Z, inertia.Z));

    }

    // How much of the time each thruster should push to make a torque with the least stray force: least squares, one thruster after another, each between shut and open.
    private static void Share(Vessel vessel, double3 target, double3 authority, bool settling, Span<double> duty) {

        var ports = vessel.Vehicle.Ports;

        Span<double3> torques = stackalloc double3[ports.Length];
        Span<double3> forces = stackalloc double3[ports.Length];

        var scale = new double3(1 / Math.Max(authority.X, 1), 1 / Math.Max(authority.Y, 1), 1 / Math.Max(authority.Z, 1));
        var strongest = 1.0;
        var lift = 0.0;

        for (var p = 0; p < ports.Length; p++) {

            if (!Steers(vessel, p)) {

                continue;

            }

            torques[p] = Torque(vessel, ports[p], out forces[p]) * scale;
            strongest = Math.Max(strongest, forces[p].Length());
            lift += Math.Max(forces[p].Y, 0);

        }

        var turn = target * -scale;
        var shoving = !settling && vessel.Shove != double3.Zero;
        var push = settling ? new double3(0, -lift / strongest, 0) : vessel.Shove * (-vessel.Mass.Mass / strongest);
        var pushWeight = shoving ? ShoveWeight : PushWeight;

        for (var sweep = 0; sweep < Sweeps; sweep++) {

            for (var p = 0; p < ports.Length; p++) {

                var force = forces[p] / strongest;
                var weight = torques[p].LengthSquared() + pushWeight * force.LengthSquared();

                if (weight <= 1e-12) {

                    continue;

                }

                var left = Math.Clamp(vessel.Gas[ports[p].Tank].Pressure / GasSystem.SetPressure(vessel, ports[p].Stage), LowGas, 1);
                var slope = double3.Dot(torques[p], turn) + pushWeight * double3.Dot(force, push) + GasWeight / (left * left) * force.Length();
                var next = Math.Clamp(duty[p] - slope / weight, 0, 1);

                turn += torques[p] * (next - duty[p]);
                push += force * (next - duty[p]);
                duty[p] = next;

            }

        }

    }

    // Spreads a duty over whole pulses.
    private static bool Opens(ref ValveState valve, double duty, double deltaTime) {

        var open = valve.Level > 0;

        if (duty < LeastDuty) {

            valve.Owed = 0;

            return open && valve.Length < LeastPulse;

        }

        valve.Owed = Math.Clamp(valve.Owed + (duty - (open ? 1 : 0)) * deltaTime, -LeastPulse, LeastPulse);

        return open ? valve.Length < LeastPulse || duty > MostDuty || valve.Owed > (duty - 1) * LeastPulse : valve.Owed > 0;

    }

    private static double3 Max(double3 a, double3 b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));

}
