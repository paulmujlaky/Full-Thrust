using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// What a rehearsal found out: the numbers of a flight plan that follow from flying it.
public sealed class MissionTuning {

    // Universal time it has to lift off at to meet the Moon; null for a mission that may go whenever it likes.
    public double? Start { get; set; }

    // Kilograms each stage keeps in its tanks as it stages, by its id.
    public Dictionary<string, double> Reserve { get; set; } = [];

    // Degrees over the horizon the climb ends at.
    public double? EndPitch { get; set; }

    // Where its ships wait, by the stage each is there for.
    public Dictionary<string, ShipData> Ships { get; set; } = [];

}
