using Brutal.Numerics;
using FullThrust.Core.Effects;
using FullThrust.Core.Flight;
using FullThrust.Core.Vehicles;

namespace FullThrust.Game.Flight.Exhaust;

// The cold ends of a burn where there is too little air for smoke: gas blown through the bells as an engine spins up, what drains out after cutoff, and the leak of one that broke.
public sealed partial class ExhaustSystem {

    // An engine that broke flares this much brighter than one that was shut down.
    private const float FailureFlare = 3;

    // Pascals above which vapour hangs about as puffs instead.
    public const double HangingAir = 12_000;

    // Pascals at which cold gas out of a bell flies apart as freely as in space.
    private const double FreeAir = 5;

    private const double BleedSight = 6000;
    private const int MostBleeds = 14;

    private const double PurgeSeconds = 7;
    private const double LeakSeconds = 90;

    // How far an engine is into lighting and into dying, each from 0 to 1 as the effect curves count them, and how hard it burned at cutoff.
    private readonly record struct FlameCycle(float Ignition, float Shutdown, float Cut) {

        public static readonly FlameCycle Steady = new(1, 1, 0);

        // Light of the flashes, 0 to about 1.
        public float Flare => Pulse(Ignition) + Cut * Pulse(Shutdown);

        private static float Pulse(float share) => share is <= 0 or >= 1 ? 0 : MathF.Min(share * 8, 1) * (1 - share);

    }

    private static FlameCycle CycleOf(in EngineState state, EngineSlot slot, ExhaustEffectDefinition effect) {

        if (state.Phase is EnginePhase.Starting or EnginePhase.Running) {

            return FlameCycle.Steady with { Ignition = Math.Clamp((float)(state.Clock - slot.Engine.Data.Cycle.LightAt) / effect.IgnitionDuration, 0, 1) };

        }

        if (state.Cut <= 0) {

            return FlameCycle.Steady;

        }

        return FlameCycle.Steady with {

            Shutdown = Math.Clamp((float)state.Clock / effect.ShutdownDuration, 0, 1),
            Cut = (float)(state.Cut * state.Throttle) * (state.Cause == CutCause.Failed ? FailureFlare : 1),

        };

    }

    private void EmitBleeds(double3 cameraPosition) {

        foreach (var vessel in _simulation.Vessels) {

            if ((vessel.CenterOfMass - cameraPosition).Length() > BleedSight) {

                continue;

            }

            var thick = vessel.Environment.Air.Pressure > HangingAir;
            var bleeding = 0;

            for (var e = 0; e < vessel.Engines.Length; e++) {

                bleeding += vessel.Stages[vessel.Vehicle.Engines[e].Stage] && Bleed(vessel, e, thick) > 0 ? 1 : 0;

            }

            // With many at once every second or third stands for its neighbours.
            var stride = (bleeding + MostBleeds - 1) / MostBleeds;
            var index = 0;

            for (var e = 0; e < vessel.Engines.Length; e++) {

                if (vessel.Stages[vessel.Vehicle.Engines[e].Stage] && Bleed(vessel, e, thick) is > 0 and var strength && index++ % stride == 0) {

                    EmitBleed(vessel, e, (float)strength);

                }

            }

        }

    }

    // How hard cold gas leaves an engine, 0 to 1.
    private static double Bleed(Vessel vessel, int engine, bool thick) {

        ref readonly var state = ref vessel.Engines[engine];
        var cycle = vessel.Vehicle.Engines[engine].Engine.Data.Cycle;

        if (state.Phase is EnginePhase.Starting) {

            return thick ? 0 : 0.55 * Math.Clamp(state.Clock / cycle.LightAt, 0, 1) * Math.Clamp((cycle.MainAt - state.Clock) * 8, 0, 1);

        }

        if (state.Phase is EnginePhase.Running || state.Cut < 0.1) {

            return 0;

        }

        if (state.Cause == CutCause.Failed) {

            return 0.5 * Math.Clamp(state.Clock - 0.8, 0, 1) * Math.Exp(-state.Clock / LeakSeconds * 2.5) * Math.Clamp((LeakSeconds - state.Clock) / 10, 0, 1);

        }

        if (thick || state.Clock > PurgeSeconds) {

            return 0;

        }

        // Lines empty in fits and starts, no two engines alike.
        var time = state.Clock + engine * 1.7;
        var fits = 0.5 + 0.5 * Math.Sin(time * 5.1 + Math.Sin(time * 2.3) * 2);

        return 0.8 * Math.Clamp(state.Clock / cycle.TailOff - 0.3, 0, 1) * Math.Exp(-state.Clock / 2.2) * (0.25 + 0.75 * fits * fits) * Math.Clamp(PurgeSeconds - state.Clock, 0, 1);

    }

    private void EmitBleed(Vessel vessel, int engine, float strength) {

        ref readonly var state = ref vessel.Engines[engine];
        var data = vessel.Vehicle.Engines[engine].Engine.Data;
        var (exit, axis) = BellOf(vessel, engine);
        var leaking = state is { Phase: EnginePhase.Off or EnginePhase.Stopping, Cause: CutCause.Failed };
        var seed = engine * 0.37f % 1;
        var open = Smooth((float)(Math.Log(HangingAir / Math.Max(ResolveAmbientPressure(vessel), 1e-3)) / Math.Log(HangingAir / FreeAir)));

        if (leaking) {

            // Thin, and drawn out by the air it is left in.
            var wind = -vessel.Environment.AirVelocity * Math.Min(vessel.Environment.Air.Density * 4, 1) + axis * 60;

            AddJet(new GasJet(exit, wind, (float)data.ExitDiameter * 0.22f) { Length = 70, Spread = float.Lerp(0.05f, 0.55f, open), Strength = strength, Seed = seed });

            return;

        }

        AddJet(new GasJet(exit, axis, (float)data.ExitDiameter * 0.34f) {

            Length = (state.Phase == EnginePhase.Starting ? 16 : 24) * float.Lerp(0.9f, 1.6f, open),
            Spread = float.Lerp(0.28f, 1.15f, open),
            Depth = float.Lerp(0.9f, 1.8f, open),
            Strength = strength,
            Head = (float)Math.Max(state.Clock, 0.05) * 45,
            Seed = seed,

        });

    }

    // How much smoke an engine's exhaust leaves behind.
    public float SmokeTrail(EngineData engine) => _engineEffects.TryGetValue(engine, out var effect) ? effect.SmokeTrail : 0;

    // Middle of an engine's exit and the way it points.
    public static (double3 Exit, double3 Axis) BellOf(Vessel vessel, int engine) {

        var down = -vessel.Vehicle.Engines[engine].Push(vessel.Engines[engine].Gimbal);
        var exit = vessel.EnginePoses[engine].Position + down * vessel.Vehicle.Engines[engine].Engine.Data.Length;

        return (vessel.Position + vessel.Rotation * exit, vessel.Rotation * down);

    }

}
