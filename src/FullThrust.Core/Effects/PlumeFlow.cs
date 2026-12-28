using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Effects;

// Shape of a supersonic jet let into moving air, as its nozzle and that air make it. Lengths in metres, directions in world axes.
public readonly record struct PlumeFlow {

    private const double Gamma = EngineDefinition.ExhaustGamma;

    // Half-angle a bell still leaves the gas with at its lip.
    private const double LipAngle = 8 * Math.PI / 180;

    private const double SteepestTurn = 75 * Math.PI / 180;
    private const double SteepestPinch = 14 * Math.PI / 180;

    // Air a jet draws in each metre over the root of its momentum flux times the air's density (Ricou and Spalding), and what of it is left at supersonic speed.
    private const double Entrainment = 0.2836;
    private const double Compressible = 0.35;

    private const double Bluff = 1.0;

    // Share of the wind's pressure that hems in a plume flying along with it.
    private const double Hemming = 0.3;

    // How far a mid-cell bulge overshoots the radius the jet settles to.
    private const double Overshoot = 0.5;
    private const double Damping = 0.62;

    public double Exit { get; init; }

    // Radius the jet settles to once its pressure matches the air's.
    public double Settled { get; init; }

    // Slope at which the edge leaves the lip: positive where the jet bursts out, negative where the air pinches it.
    public double Turn { get; init; }

    public double Cell { get; init; }

    // Where in a cell its Mach disk stands, 0 to 1, and the disk's radius over the jet's.
    public double DiskAt { get; init; }
    public double DiskWidth { get; init; }

    // How hard the shocks are, 0 to 1.
    public double Shock { get; init; }

    // Side the air blows the jet to, times how much its slope grows per metre at first.
    public double3 Bend { get; init; }

    // Growth of the drawn-in air's momentum along the jet per metre, over the jet's own; negative when flying into the exhaust.
    public double Follow { get; init; }

    // Metres down the axis where air blowing against the exhaust stops it; infinite otherwise.
    public double Halt { get; init; }

    // Radians the outermost gas would turn to in vacuum.
    public double Limit { get; init; }

    // Fire led along a channel: it widens by half on the way and has no shocks.
    public static PlumeFlow Led(double radius, double length) => new() {

        Exit = radius,
        Settled = radius * 1.35,
        Turn = 0.3,
        Cell = length * 4,
        DiskAt = 0.5,
        DiskWidth = 0.1,
        Limit = 1,
        Halt = double.PositiveInfinity,

    };

    // `air` moves past the nozzle at that velocity.
    public static PlumeFlow Of(EngineDefinition engine, double throttle, double pressure, double density, double3 air, double3 axis, double exit, double thrust) {

        var level = Math.Max(throttle, 0.05);
        var along = double3.Dot(air, axis);
        var across = air - axis * along;
        var crossing = across.Length();
        var push = Math.Max(thrust, 1);
        var held = Math.Max(pressure, 1e-3);
        var hemmed = held + Hemming * 0.5 * density * air.LengthSquared();

        var ratio = engine.ExpansionRatio(held, level);
        var mach = Math.Max(engine.JetMach(held, level), 1.05);
        var turn = PrandtlMeyer(mach) - PrandtlMeyer(engine.ExitMach);

        // Matching the air's pressure, or as wide as the air's push on it balances its thrust: the first holds in thick air, the second in thin.
        var matched = exit * Math.Sqrt(AreaRatio(mach) / AreaRatio(engine.ExitMach));
        var bubble = Math.Sqrt(push / (Math.PI * hemmed));
        var settled = ratio > 1 ? Math.Max(Math.Min(matched, bubble), exit) : Math.Max(matched, exit * 0.6);

        var cell = 1.306 * 2 * settled * Math.Sqrt(Math.Max(mach * mach - 1, 0.08));
        var disk = 0.69 * 2 * exit * engine.ExitMach * Math.Sqrt(Gamma * ratio);

        var drawn = Compressible * Entrainment * Math.Sqrt(push * Math.Max(density, 0));
        var follow = drawn * along / push;
        var pushed = Bluff * density * crossing * crossing * settled;
        var bend = crossing > 1e-3 ? across / crossing * ((drawn * crossing + pushed) / push) : double3.Zero;

        return new PlumeFlow {

            Exit = exit,
            Settled = settled,
            Turn = Math.Tan(Math.Clamp(ratio > 1 ? turn + LipAngle : turn, -SteepestPinch, SteepestTurn)),
            Cell = cell,
            DiskAt = Math.Clamp(disk / cell, 0.42, 0.72),
            DiskWidth = 0.36 * Math.Sqrt(Math.Clamp(ratio - 1.6, 0.02, 3.4)),
            Shock = 0.25 + 0.75 * Math.Tanh(Math.Abs(Math.Log(ratio)) / 0.6),
            Bend = bend,
            Follow = follow,
            Halt = along < 0 ? HaltDepth(push, exit, 0.5 * density * along * along, -follow, ratio) : double.PositiveInfinity,
            Limit = Math.Min(MostTurn - PrandtlMeyer(engine.ExitMach) + LipAngle, 0.75 * Math.PI),

        };

    }

    // Radius of the jet's edge down the axis. Mirrors PlumeEdge in plume_common.glsl.
    public double Edge(double x, double growth) {

        var cells = Math.Max(x, 0) / Cell;
        var step = Settled - Exit;
        var peak = step * (1 + Overshoot);
        var lobe = Math.Abs(Math.Sin(Math.PI * cells));
        var wave = lobe;

        if (cells < 0.5 && Math.Abs(peak) > 1e-4) {

            wave = Math.Max(lobe, 1 - Math.Exp(-Math.Max(Turn / peak, 0) * x));

        }

        return Settled + step * ((1 + Overshoot) * wave - 1) * Math.Pow(Damping, cells) + growth * Math.Max(x, 0);

    }

    // Metres the jet's middle has been blown aside down the axis, for each unit of Bend. Mirrors PlumeDrift in plume_common.glsl.
    public static double Drift(double x, double follow) {

        var pull = Math.Max(follow, 0) * x;

        return pull < 0.02 ? x * x * (0.5 - pull / 3) : x * x * (pull - Math.Log(1 + pull)) / (pull * pull);

    }

    // Radians a flow at this Mach number has turned through since it was at the speed of sound.
    public static double PrandtlMeyer(double mach) {

        var root = Math.Sqrt((Gamma + 1) / (Gamma - 1));
        var beyond = Math.Sqrt(Math.Max(mach * mach - 1, 0));

        return root * Math.Atan(beyond / root) - Math.Atan(beyond);

    }

    private static double MostTurn => (Math.Sqrt((Gamma + 1) / (Gamma - 1)) - 1) * Math.PI / 2;

    // Area of a flow at this Mach number over its throat's.
    public static double AreaRatio(double mach) =>
        Math.Pow(2 / (Gamma + 1) * (1 + 0.5 * (Gamma - 1) * mach * mach), (Gamma + 1) / (2 * (Gamma - 1))) / mach;

    // The jet gets as far as its flux beats the wind's pressure, or until the air it has drawn in carries as much momentum against it.
    private static double HaltDepth(double thrust, double exit, double wind, double against, double ratio) {

        // It opens wider the thinner the air.
        var spread = 0.16 + 0.24 * Math.Clamp(Math.Log10(Math.Max(ratio, 1)) / 2, 0, 1);

        if (wind < 1e-3) {

            return double.PositiveInfinity;

        }

        var pressed = (Math.Sqrt(thrust / (Math.PI * wind)) - exit) / spread;

        return Math.Max(Math.Min(pressed, 1 / Math.Max(against, 1e-9)), exit * 2);

    }

}
