namespace FullThrust.Core.Vehicles;

// A wall the air heats.
public sealed class WallData {

    // Metres; the sharper the edge the air meets, the thinner the hot layer over it and the more heat gets through.
    public double Radius { get; set; } = 4.5;

    // Joules a square metre takes up per kelvin: little for the face of a tile, more for steel the thicker it is.
    public double Capacity { get; set; } = 17_000;

    public double Emissivity { get; set; } = 0.6;

    // Kelvins it withstands, and the seconds it lasts a tenth above that.
    public double Limit { get; set; } = 1250;

    public double Endurance { get; set; } = 12;

    // Kelvins that leftover propellant adds to fast air as it burns there.
    public double Burning { get; set; }

}

// A flap or fin: its leading edges, and the hinge behind them if it has one that can burn through.
public sealed class PartThermalData {

    // Start of the part's id, so one entry serves both sides.
    public string Id { get; set; } = "";

    public WallData Edge { get; set; } = new() { Radius = 0.5 };

    public WallData? Hinge { get; set; }

}

// What a stage's skin makes of hot air.
public sealed class ThermalData {

    // Azimuth of the middle of the heat shield, if it has one, and how far round from there it reaches.
    public double? ShieldAzimuthDeg { get; set; }

    public double ShieldSpanDeg { get; set; } = 100;

    // The shield's face, bare skin, and the stage's two ends.
    public WallData Tiles { get; set; } = new() { Capacity = 4000, Emissivity = 0.85, Limit = 1850 };

    public WallData Skin { get; set; } = new();

    public WallData Nose { get; set; } = new();

    public WallData Engines { get; set; } = new();

    public List<PartThermalData> Parts { get; set; } = [];

    public PartThermalData? For(string part) {

        foreach (var data in Parts) {

            if (part.StartsWith(data.Id, StringComparison.Ordinal)) {

                return data;

            }

        }

        return null;

    }

}
