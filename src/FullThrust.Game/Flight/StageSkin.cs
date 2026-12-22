using Brutal.Numerics;
using FullThrust.Core.Flight;

namespace FullThrust.Game.Flight;

// Packs what a stage's skin is going through into the spare integers of its draw. Unpacked in Shaders/mesh.frag.
public static class StageSkin {

    private const double HeightSteps = 32;
    private const double FloorSteps = 2;

    public static int3 Pack(Vessel vessel, int stage) {

        var definition = vessel.Vehicle.Stages[stage];
        var ice = int2.Zero;
        var used = 0;

        foreach (var t in definition.Tanks) {

            var tank = vessel.Vehicle.Tanks[t];

            if (tank.Reserve || used == 2) {

                continue;

            }

            if (vessel.Frost[t].Amount > 0.01) {

                ice[used] = Height(vessel.FrostEdge(t) - definition.Base) | (Height(vessel.Frost[t].Line - definition.Base) << 12) | (Floor(tank.Bottom - definition.Base) << 24);

            }

            used++;

        }

        // The glow belongs to the dome beneath an open hot-stage ring, which the main tanks reach up to.
        var ends = vessel.Wash[stage];
        var heat = Share(ends.ForeHeat) | (Share(ends.AftHeat) << 8);

        return new int3(ice.X, ice.Y, heat == 0 ? 0 : heat | (Height(definition.Data.Length) << 16));

    }

    private static int Share(double value) => (int)Math.Round(Math.Clamp(value, 0, 1) * 255);

    private static int Height(double metres) => (int)Math.Round(Math.Clamp(metres * HeightSteps, 0, 4095));

    private static int Floor(double metres) => (int)Math.Round(Math.Clamp(metres * FloorSteps, 0, 255));

}
