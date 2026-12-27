using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

// Turns "this many engines" into which ones: the vehicle's own set for that number, with sound engines standing in for dead ones so the push stays centred.
public static class EngineSelector {

    // How much a fixed engine, or one further out, is worth avoiding next to a metre of imbalance.
    private const double FixedPenalty = 3;
    private const double RadiusPenalty = 0.15;

    // Keeps engines that already burn, as a relight takes time.
    private const double RunningBonus = 0.4;

    public static void Select(Vessel vessel, int stage) {

        var vehicle = vessel.Vehicle;
        var definition = vehicle.Stages[stage];
        var engines = Pool(vessel, stage);
        var wanted = Math.Clamp(vessel.EngineCount[stage], 0, engines.Length);
        var on = vessel.EngineOn;
        var count = 0;
        var center = double3.Zero;
        var mode = definition.Data.EngineModes.Find(m => Count(vehicle, stage, m) == wanted);

        foreach (var e in definition.Engines) {

            on[e] = false;

        }

        // Some never relight their fixed engines to land, whatever is dead.
        var swingOnly = SwingOnly(vessel);

        foreach (var e in engines) {

            var slot = vehicle.Engines[e];
            var chosen = !vessel.Engines[e].Failed && (wanted == engines.Length || mode?.Groups.Contains(slot.Group) == true);

            on[e] = chosen;

            if (chosen) {

                count++;
                center += Off(slot);

            }

        }

        while (count < wanted) {

            var best = -1;
            var lowest = double.MaxValue;

            foreach (var e in engines) {

                if (on[e] || vessel.Engines[e].Failed || swingOnly && !vehicle.Engines[e].Gimbal) {

                    continue;

                }

                var slot = vehicle.Engines[e];
                var off = Off(slot);
                var cost = (center + off).Length() + off.Length() * RadiusPenalty + (slot.Gimbal ? 0 : FixedPenalty) - (vessel.Engines[e].Level > 0 ? RunningBonus : 0);

                if (cost < lowest - 1e-9) {

                    lowest = cost;
                    best = e;

                }

            }

            if (best < 0) {

                break;

            }

            on[best] = true;
            center += Off(vehicle.Engines[best]);
            count++;

        }

    }

    // The engines a stage has to choose from: all of them, unless it is flown on one of its modes.
    public static int[] Pool(Vessel vessel, int stage) {

        var engines = vessel.Vehicle.Stages[stage].Engines;

        return vessel.StageMode[stage] is { } mode ? [.. engines.Where(e => mode.Groups.Contains(vessel.Vehicle.Engines[e].Group))] : engines;

    }

    public static int Count(VehicleDefinition vehicle, int stage, EngineModeData mode) {

        var count = 0;

        foreach (var e in vehicle.Stages[stage].Engines) {

            count += mode.Groups.Contains(vehicle.Engines[e].Group) ? 1 : 0;

        }

        return count;

    }

    // Engines of a stage that still work and can steer.
    public static int Swinging(Vessel vessel, int stage) {

        var count = 0;

        foreach (var e in vessel.Vehicle.Stages[stage].Engines) {

            count += vessel.Vehicle.Engines[e].Gimbal && !vessel.Engines[e].Failed ? 1 : 0;

        }

        return count;

    }

    // How many burn when so many are asked for.
    public static int Standing(Vessel vessel, int stage, int count) => SwingOnly(vessel) ? Math.Clamp(count, 1, Math.Max(Swinging(vessel, stage), 1)) : count;

    private static bool SwingOnly(Vessel vessel) => vessel.Phase?.Get("swingOnly", 0) > 0;

    // Thrust of the first `count` engines the stage could light, sound or not.
    public static double Thrust(VehicleDefinition vehicle, int stage, int count, double pressure) {

        var engines = vehicle.Stages[stage].Engines;
        var total = 0.0;

        for (var i = 0; i < Math.Min(count, engines.Length); i++) {

            total += vehicle.Engines[engines[i]].Engine.ThrustAt(pressure);

        }

        return total;

    }

    private static double3 Off(EngineSlot slot) => new(slot.Position.X, 0, slot.Position.Z);

}
