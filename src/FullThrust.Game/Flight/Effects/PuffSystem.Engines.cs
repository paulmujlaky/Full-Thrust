using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Game.Flight.Exhaust;

namespace FullThrust.Game.Flight.Effects;

// What trickles out of engines in air: cold vapour as they chill and spin up, then the last of the methane burning under the skirt once they stop.
public sealed partial class PuffSystem {

    private const int EngineCapacity = 280;

    // Births per second: for all engines chilling together, and for each spinning up, burning off or fuming.
    private const double ChillRate = 11;
    private const double SpinRate = 7;
    private const double FlameRate = 12;
    private const double FumeRate = 3;

    // Seconds for which an engine goes on burning off after it stops, no two alike.
    private const double ShortestBurnoff = 5;
    private const double LongestBurnoff = 18;

    // Airspeed that halves the life of cold vapour, or a falling stage would draw it out into a column.
    private const double TearSpeed = 25;

    // Seconds after an engine stops in which its fire burns the fumes, and how much faster they spread where the air is thin.
    private const double FireSeconds = 1.8;
    private const double ThinGrowth = 1.6;

    private const double BlastSeconds = 0.2;
    private const int BlastPuffs = 26;

    private static readonly float3 Fumes = new(0.62f, 0.61f, 0.60f);

    private int _engineCount;

    private void BreatheEngines(double deltaTime) {

        foreach (var vessel in _simulation.Vessels) {

            if (vessel.Environment.Air.Pressure < ExhaustSystem.HangingAir) {

                continue;

            }

            Chill(vessel, deltaTime);

            for (var e = 0; e < vessel.Engines.Length; e++) {

                if (vessel.Stages[vessel.Vehicle.Engines[e].Stage]) {

                    Breathe(vessel, e, deltaTime);

                }

            }

        }

    }

    // Propellant run through cold engines on the pad boils off and sinks out of the bells.
    private void Chill(Vessel vessel, double deltaTime) {

        if (vessel.Situation != VesselSituation.Held || vessel.Tanks.All(t => t <= 0)) {

            return;

        }

        var engines = vessel.Vehicle.Stages[vessel.ActiveStage].Engines;

        foreach (var engine in engines) {

            if (vessel.Engines[engine].Burns > 0) {

                return;

            }

        }

        for (var n = Births(ChillRate * deltaTime); n > 0; n--) {

            AddFrom(vessel, engines[_random.Next(engines.Length)], Range(1, 3), 0.8, new Puff {

                Radius = (float)Range(0.5, 0.9),
                Growth = (float)Range(0.6, 1.3),
                Drag = 0.5f,
                Weight = 0.10f,
                Life = (float)Range(2.5, 5),
                Opacity = (float)Range(0.10, 0.22),
                Albedo = Steam,

            });

        }

    }

    private void Breathe(Vessel vessel, int engine, double deltaTime) {

        ref readonly var state = ref vessel.Engines[engine];
        var data = vessel.Vehicle.Engines[engine].Engine.Data;

        if (state.Phase == EnginePhase.Starting) {

            for (var n = state.Clock < data.Cycle.LightAt ? Births(SpinRate * deltaTime) : 0; n > 0; n--) {

                AddFrom(vessel, engine, Range(25, 45), 6, new Puff {

                    Radius = (float)(data.ExitDiameter * 0.3),
                    Growth = (float)Range(3, 5),
                    Drag = 1.6f,
                    Weight = 0.05f,
                    Life = (float)(Range(0.8, 1.8) / (1 + vessel.Environment.AirSpeed / TearSpeed)),
                    Opacity = (float)Range(0.20, 0.34),
                    Albedo = Steam,

                });

            }

            return;

        }

        if (state.Phase == EnginePhase.Running || state.Cut < 0.1) {

            return;

        }

        if (state.Cause == CutCause.Failed && state.Clock <= BlastSeconds) {

            Blast(vessel, engine, deltaTime);

        }

        var length = double.Lerp(ShortestBurnoff, LongestBurnoff, engine * 0.618034 % 1);
        var left = 1 - state.Clock / length;

        if (left <= 0 || state.Clock < data.Cycle.TailOff * 0.5) {

            return;

        }

        // It flares and dies down, and a wind of any strength blows it out.
        var flicker = 0.55 + 0.45 * Math.Sin(state.Clock * 3.1 + engine * 2.4 + Math.Sin(state.Clock * 1.3 + engine) * 2);
        var still = Math.Exp(-vessel.Environment.AirSpeed / 45);

        for (var n = Births(FlameRate * left * flicker * still * deltaTime); n > 0; n--) {

            AddFrom(vessel, engine, Range(0.5, 4), 0.9, new Puff {

                Radius = (float)(data.ExitDiameter * Range(0.22, 0.50)),
                Growth = (float)Range(0.3, 1.1),
                Drag = 0.9f,
                Weight = -0.40f,
                Life = (float)Range(0.6, 1.3),
                Opacity = 0.55f,
                Albedo = Soot,
                Heat = (float)(Range(0.35, 1.1) * (0.4 + 0.6 * left)),

            });

        }

        for (var n = Births(FumeRate * Math.Sqrt(left) * Math.Clamp(state.Clock / FireSeconds - 1, 0, 1) * deltaTime); n > 0; n--) {

            AddFrom(vessel, engine, Range(1, 5), 1.2, new Puff {

                Radius = (float)(data.ExitDiameter * Range(0.3, 0.6)),
                Growth = (float)Range(0.9, 1.8),
                Drag = 0.8f,
                Weight = -0.10f,
                Life = (float)Range(2, 4),
                Opacity = (float)Range(0.12, 0.24),
                Albedo = Fumes,

            });

        }

    }

    // An engine coming apart: a short gout of sooty fire out of the skirt.
    private void Blast(Vessel vessel, int engine, double deltaTime) {

        for (var n = Births(BlastPuffs * Math.Min(deltaTime / BlastSeconds, 1)); n > 0; n--) {

            AddFrom(vessel, engine, Range(8, 30), 2.5, new Puff {

                Radius = (float)Range(0.3, 0.7),
                Growth = (float)Range(1, 2.5),
                Drag = 1.6f,
                Weight = -0.3f,
                Life = (float)Range(0.3, 0.8),
                Opacity = 0.6f,
                Albedo = Soot * (float)Range(1, 2),
                Heat = (float)Range(0.3, 0.9),

            });

        }

    }

    // Out of a bell at so many metres a second, straying sideways by so many more.
    private void AddFrom(Vessel vessel, int engine, double speed, double stray, in Puff puff) {

        if (_engineCount >= EngineCapacity) {

            return;

        }

        var (exit, axis) = ExhaustSystem.BellOf(vessel, engine);
        var aside = Stray();
        var width = vessel.Vehicle.Engines[engine].Engine.Data.ExitDiameter * 0.35;
        var loose = 1 + ThinGrowth * (1 - Math.Clamp(vessel.Environment.Air.Pressure / 101_325, 0, 1));

        aside -= axis * double3.Dot(aside, axis);
        _engineCount++;

        Add(puff with {

            Vessel = vessel,
            Position = exit + aside * width - vessel.CenterOfMass,
            Velocity = axis * speed + aside * (stray * loose),
            Growth = puff.Growth * (float)loose,
            Seed = (float)_random.NextDouble(),
            Engine = true,

        });

    }

}
