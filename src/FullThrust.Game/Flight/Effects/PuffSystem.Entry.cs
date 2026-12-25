using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Flight.Entry;

namespace FullThrust.Game.Flight.Effects;

// Molten steel and burning scraps the air tears out of an overheated hinge.
public sealed partial class PuffSystem {

    // A second, from one hinge at its worst. With MostHinges and the longest life it keeps the whole shower under 300.
    private const double SparkRate = 62;
    private const int MostHinges = 4;

    // Kelvins below its limit at which a hinge starts to shed, and above that at which it sheds most.
    private const double SparksFrom = 30;
    private const double SparksFull = 160;

    private static readonly float3 Cinder = new(0.10f, 0.09f, 0.085f);

    private void ShedSparks(double deltaTime) {

        var hinges = 0;

        foreach (var vessel in _simulation.Vessels) {

            for (var p = 0; p < vessel.Parts.Length && hinges < MostHinges; p++) {

                if (!vessel.Parts[p] || vessel.PartHeat[p].Burn <= 0 || HeatSkins.HingeOf(vessel, p) is not { } line) {

                    continue;

                }

                var slot = vessel.Vehicle.Parts[p];

                if (vessel.Vehicle.Stages[slot.Stage].Data.Thermal.For(slot.Data.Id)?.Hinge is not { } wall) {

                    continue;

                }

                var worst = Math.Clamp((vessel.PartHeat[p].Hinge - wall.Limit + SparksFrom) / (SparksFrom + SparksFull), 0, 1);

                if (worst > 0) {

                    hinges++;
                    ShedFrom(vessel, vessel.PartPoses[p], line, worst, deltaTime);

                }

            }

        }

    }

    private void ShedFrom(Vessel vessel, Pose pose,(double3 Middle, double3 Axis, double Half) line, double worst, double deltaTime) {

        var gas = -vessel.Environment.AirVelocity / Math.Max(vessel.Environment.AirSpeed, 1);

        for (var n = Births(SparkRate * worst * deltaTime); n > 0; n--) {

            var scrap = _random.NextDouble() < 0.12;
            var place = pose.Position + pose.Rotation * (line.Middle + line.Axis * (line.Half * Range(-1, 1)));
            var loose = new double3(Range(-1, 1), Range(-1, 1), Range(-1, 1));

            // Small drops are whipped away at once; scraps have weight behind them and trail out.
            Add(new Puff {

                Vessel = vessel,
                Position = vessel.Rotation * (place - vessel.Mass.CenterOfMass) + loose * 0.15,
                Velocity = gas * Range(8, 45) + loose * Range(2, 11),
                Radius = (float)(scrap ? Range(0.07, 0.15) : Range(0.025, 0.06)),
                Drag = (float)(scrap ? Range(12, 30) : Range(50, 160)),
                Weight = 1,
                Life = (float)Range(0.45, 1.15),
                Opacity = 1,
                Seed = (float)_random.NextDouble(),
                Albedo = Cinder,
                Heat = (float)(scrap ? Range(0.5, 1.2) : Range(1.2, 3.2)),
                Solid = true,

            });

        }

    }

}
