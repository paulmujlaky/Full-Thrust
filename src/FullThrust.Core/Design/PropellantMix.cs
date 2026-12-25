using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// An oxidizer and a fuel burnt together, from data/design/propellants.json: what the flame gives against how much of each goes in.
public sealed class MixtureData {

    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    public string Oxidizer { get; set; } = "";

    public string Fuel { get; set; } = "";

    // Oxidizer to fuel by mass that engines mostly run at.
    public double Ratio { get; set; } = 1;

    // The tables' rows and columns: mixture ratios, and chamber pressures in pascals.
    public double[] Ratios { get; set; } = [];

    public double[] Pressures { get; set; } = [];

    // Characteristic velocity in m/s, and the ratio of specific heats the gas expands with.
    public double[][] Velocity { get; set; } = [];

    public double[][] HeatRatio { get; set; } = [];

    // Joules a kilogram of a gas generator's gas does in its turbine, and the seconds of specific impulse it leaves with.
    public double TurbineWork { get; set; }

    public double TurbineIsp { get; set; }

    // Exhaust profiles for a nozzle that works in thick air, of engines that lose the turbine's gas and of those that burn it, and for a wide one.
    public string Exhaust { get; set; } = "";

    public string ExhaustClosed { get; set; } = "";

    public string ExhaustVacuum { get; set; } = "";

    public double LeastRatio => Ratios[0];

    public double MostRatio => Ratios[^1];

    public double VelocityAt(double ratio, double pressure) => Read(Velocity, ratio, pressure);

    public double HeatRatioAt(double ratio, double pressure) => Read(HeatRatio, ratio, pressure);

    // Smooth along the mixture ratio, so that the best one is not always a row of the table, and straight along the logarithm of the pressure.
    private double Read(double[][] table, double ratio, double pressure) {

        var row = Math.Clamp((ratio - Ratios[0]) / (Ratios[1] - Ratios[0]), 0, Ratios.Length - 1);
        var i = Math.Min((int)row, Ratios.Length - 2);
        var t = row - i;

        var column = 0;

        while (column < Pressures.Length - 2 && pressure > Pressures[column + 1]) {

            column++;

        }

        var share = Math.Clamp(Math.Log(pressure / Pressures[column]) / Math.Log(Pressures[column + 1] / Pressures[column]), 0, 1);

        double At(int r) {

            // Straight on past either end.
            if (r < 0) {

                return 2 * At(0) - At(1);

            }

            return r >= Ratios.Length ? 2 * At(Ratios.Length - 1) - At(Ratios.Length - 2) : double.Lerp(table[r][column], table[r][column + 1], share);

        }

        var (a, b, c, d) = (At(i - 1), At(i), At(i + 1), At(i + 2));

        return b + 0.5 * t * (c - a + t * (2 * a - 5 * b + 4 * c - d + t * (3 * (b - c) + d - a)));

    }

}

// How an engine's pumps are driven, from data/design/engines.json.
public sealed class CycleData {

    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    // What the pumps lift the propellant to, as a share of the chamber's pressure.
    public double PressureRise { get; set; } = 1.5;

    // Whether the turbine's gas burns in the chamber afterwards rather than going overboard.
    public bool Closed { get; set; }

    // Pascals and newtons past which nobody has made one work; 0 for no bound on the thrust.
    public double MaxPressure { get; set; } = 1e7;

    public double MaxThrust { get; set; }

    // The mixtures it can run on; empty for all.
    public List<string> Mixtures { get; set; } = [];

    public EngineCycleData Start { get; set; } = new();

    public bool Runs(string mixture) => Mixtures.Count == 0 || Mixtures.Contains(mixture);

}
