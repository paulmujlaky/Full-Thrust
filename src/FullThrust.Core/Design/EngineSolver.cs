using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// What a set of sizes makes of an engine. Forces in newtons, pressures in pascals.
public readonly record struct EnginePerformance(

    double ThrustVacuum, double ThrustSeaLevel, double IspVacuum, double IspSeaLevel,
    double MassFlow, double Mass, double ExitDiameter, double Length,
    double ExitPressure, double PumpPower, double Spilled

) {

    // The thickest air it can run in without the flow leaving the nozzle's wall and shaking it apart.
    public double SeparationPressure => ExitPressure / EngineDefinition.Tearing;

    public bool SeaLevel => SeparationPressure >= EngineDefinition.SeaLevelPressure;

}

// Works out an engine from first principles: characteristic velocity from the mixture, thrust coefficient from the nozzle, and the price of driving the pumps.
public static class EngineSolver {

    // Expansion from which a nozzle counts as made for vacuum.
    private const double Wide = 60;

    // Shares of the ideal that burning and the nozzle reach in good engines, and what the pumps make of their shafts' work.
    private const double Combustion = 0.985;
    private const double Nozzle = 0.98;
    private const double Pumping = 0.7;

    // A bell four fifths as long as a cone of fifteen degrees, and the chamber, injector and joint above it in throat widths.
    private const double Bell = 0.8;
    private const double ConeSlope = 0.268;
    private const double Head = 3.6;

    // Kilograms: of chamber and injector by newton of throat force, of pumps and preburners by a power of their megawatts, of nozzle by square metre, and of the swivel by newton and degree.
    private const double ChamberMass = 2.2e-4;
    private const double PumpMass = 57;
    private const double PumpGrowth = 0.65;
    private const double NozzleMass = 32;
    private const double SwivelMass = 4e-6;

    // Injectors reach this throttle easily; every step below costs efficiency.
    private const double EasyThrottle = 0.4;
    private const double DeepThrottle = 0.05;

    public static EnginePerformance Solve(EngineDesign design, DesignLibrary library) {

        var mixture = library.Mixture(design.Mixture);
        var cycle = library.Cycle(design.Cycle);
        var throat = Math.PI * design.Throat * design.Throat / 4;
        var velocity = mixture.VelocityAt(design.MixtureRatio, design.ChamberPressure);
        var heat = mixture.HeatRatioAt(design.MixtureRatio, design.ChamberPressure);
        var (coefficient, exit) = Expand(heat, design.Expansion);
        var good = Combustion * Nozzle * (1 - Math.Max(EasyThrottle - design.MinThrottle, 0) * DeepThrottle);
        var chamberFlow = design.ChamberPressure * throat / (velocity * Combustion);
        var chamberIsp = velocity * coefficient * good / EngineDefinition.StandardGravity;

        // Work to lift a kilogram of both to the pumps' outlet, and the share of the flow an open cycle spends on it.
        var oxidizer = design.MixtureRatio / (1 + design.MixtureRatio);
        var volume = oxidizer / library.Propellant(mixture.Oxidizer).Density + (1 - oxidizer) / library.Propellant(mixture.Fuel).Density;
        var work = design.ChamberPressure * cycle.PressureRise * volume / Pumping;
        var spilled = cycle.Closed ? 0 : work / (work + mixture.TurbineWork);
        var flow = chamberFlow / (1 - spilled);
        var power = flow * work;

        var thrust = EngineDefinition.StandardGravity * (chamberFlow * chamberIsp + flow * spilled * mixture.TurbineIsp);
        var area = throat * design.Expansion;
        var level = Math.Max(thrust - EngineDefinition.SeaLevelPressure * area, 0);
        var across = design.Throat * Math.Sqrt(design.Expansion);

        var mass = ChamberMass * design.ChamberPressure * throat + PumpMass * Math.Pow(power / 1e6, PumpGrowth) + NozzleMass * area * Math.Pow(design.ChamberPressure / 1e7, 0.3) + SwivelMass * thrust * design.GimbalDeg;
        var length = Bell * (across - design.Throat) / (2 * ConeSlope) + Head * design.Throat;

        return new EnginePerformance(thrust, level, thrust / (flow * EngineDefinition.StandardGravity), level / (flow * EngineDefinition.StandardGravity), flow, mass, across, length, exit * design.ChamberPressure, power, spilled);

    }

    // Thrust coefficient in vacuum of a nozzle, and the pressure at its exit as a share of the chamber's.
    public static (double Coefficient, double Exit) Expand(double heat, double expansion) {

        var above = heat + 1;
        var below = heat - 1;
        var low = 1.0;
        var high = 50.0;

        // The Mach number at the exit has no closed form.
        for (var i = 0; i < 50; i++) {

            var mach = (low + high) / 2;
            var area = Math.Pow(2 / above * (1 + below / 2 * mach * mach), above / (2 * below)) / mach;

            if (area < expansion) {

                low = mach;

            } else {

                high = mach;

            }

        }

        var exit = Math.Pow(1 + below / 2 * low * low, -heat / below);
        var speed = Math.Sqrt(2 * heat * heat / below * Math.Pow(2 / above, above / below) * (1 - Math.Pow(exit, below / heat)));

        return (speed + exit * expansion, exit);

    }

    // The engine's flight figures: its library engine's own, changed as much as the sums say the design changes them.
    public static EngineData Build(EngineDesign design, DesignLibrary library) {

        var reference = library.Engine(design.Base);
        var data = reference.Data.Copy();

        data.Id = design.Id;
        data.Name = design.Name;

        if (design.Same(reference.Design)) {

            return data;

        }

        var mixture = library.Mixture(design.Mixture);
        var cycle = library.Cycle(design.Cycle);
        var now = Solve(design, library);
        var before = Solve(reference.Design, library);

        data.ThrustVacuum *= now.ThrustVacuum / before.ThrustVacuum;
        data.IspVacuum *= now.IspVacuum / before.IspVacuum;
        data.ExitDiameter *= now.ExitDiameter / before.ExitDiameter;
        data.Mass *= now.Mass / before.Mass;
        data.Length *= now.Length / before.Length;
        data.Wide *= now.ExitDiameter / before.ExitDiameter;
        data.Long *= now.Length / before.Length;

        // What air takes off goes with the exit's area alone; without a published figure the area itself tells.
        if (data.ThrustSeaLevel > 0) {

            var lost = (reference.Data.ThrustVacuum - reference.Data.ThrustSeaLevel) * now.ExitDiameter * now.ExitDiameter / (before.ExitDiameter * before.ExitDiameter);

            data.ThrustSeaLevel = Math.Max(data.ThrustVacuum - lost, 0);

        }

        data.IspSeaLevel = now.IspSeaLevel * (reference.Data.IspSeaLevel > 0 && before.IspSeaLevel > 0 ? reference.Data.IspSeaLevel / before.IspSeaLevel : 1);

        data.ChamberPressure = design.ChamberPressure;
        data.MixtureRatio = design.MixtureRatio;
        data.MinThrottle = design.MinThrottle;
        data.GimbalDeg = design.GimbalDeg;
        data.Oxidizer = mixture.Oxidizer;
        data.Fuel = mixture.Fuel;

        if (design.Cycle != reference.Design.Cycle) {

            data.Cycle = cycle.Start;

        }

        if (design.Mixture != reference.Design.Mixture || design.Cycle != reference.Design.Cycle || design.Expansion > Wide != reference.Expansion > Wide) {

            data.Exhaust = design.Expansion > Wide ? mixture.ExhaustVacuum : cycle.Closed ? mixture.ExhaustClosed : mixture.Exhaust;

        }

        return data;

    }

}
