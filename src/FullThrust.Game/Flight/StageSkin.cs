using Brutal.Numerics;
using FullThrust.Core.Flight;

namespace FullThrust.Game.Flight;

// Packs what a stage's skin is going through into the spare integers of its draw. Unpacked in Shaders/mesh.frag.
public static class StageSkin {

    private const double HeightSteps = 32;
    private const double FloorSteps = 2;
    private const int HeatBits = 16;

    // `heat` is the place of the stage's record in HeatSkins.
    public static int3 Pack(Vessel vessel, int stage, int heat) {

        var definition = vessel.Vehicle.Stages[stage];
        var ice = int2.Zero;
        var used = 0;

        foreach (var t in definition.Tanks) {

            var tank = vessel.Vehicle.Tanks[t];

            if (tank.Reserve || !tank.Contents.Cold || used == 2) {

                continue;

            }

            if (vessel.Frost[t].Amount > 0.01) {

                ice[used] = Height(vessel.FrostEdge(t) - definition.Base) | (Height(vessel.Frost[t].Line - definition.Base) << 12) | (Floor(tank.Bottom - definition.Base) << 24);

            }

            used++;

        }

        return new int3(ice.X, ice.Y, heat | Floor(vessel.FadeOf(stage)) << HeatBits);

    }

    private static int Height(double metres) => (int)Math.Round(Math.Clamp(metres * HeightSteps, 0, 4095));

    private static int Floor(double metres) => (int)Math.Round(Math.Clamp(metres * FloorSteps, 0, 255));

}
