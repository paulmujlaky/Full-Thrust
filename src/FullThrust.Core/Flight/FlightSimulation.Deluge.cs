using FullThrust.Core.Flight.Guidance;

namespace FullThrust.Core.Flight;

// The water a pad runs of itself under a stage that comes back to its arms.
public sealed partial class FlightSimulation {

    // Seconds it runs on once nothing is coming any more.
    private const double WaterAfter = 3;

    // Time at which each pad shuts the water it opened, or null while it has opened none.
    private readonly Dictionary<int, double> _waterUntil = [];

    private void WaterCatch(int index, double time) {

        var pad = _pads[index];

        if (pad.Data.Catch is not { Water: > 0 } tower) {

            return;

        }

        foreach (var vessel in _vessels) {

            if (vessel.HomePad != index || vessel.Fate != VesselFate.Flying || vessel.Guide.Choice != CatchChoice.Catch || !vessel.Guide.HasOffset || vessel.Phase is not { Program: "landing" } phase) {

                continue;

            }

            if (LandingProgram.Clock(phase, vessel.Guide.Offset.Y, vessel.Environment.AirSpeed) < tower.WaterLead) {

                pad.Deluge(tower.Water);
                _waterUntil[index] = time + WaterAfter;

            }

        }

        if (_waterUntil.TryGetValue(index, out var until) && time > until) {

            pad.Deluge(0);
            _waterUntil.Remove(index);

        }

    }

}
