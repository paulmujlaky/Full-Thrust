using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

public enum EnginePhase {

    Off,

    // From the start command: chilling, spinning up, preburners, main stage.
    Starting,

    Running,

    // Cut off, with the chamber still emptying.
    Stopping,

}

public enum CutCause {

    Commanded,
    Starved,
    Failed,

}

// Takes one engine from the start command to full thrust, and from cutoff to nothing.
public static class EngineCycle {

    // Run dry, an engine coughs on for longer than when its valves shut; one that breaks stops short.
    private const double StarvedTail = 1.5;
    private const double FailedTail = 0.35;

    private const double CoughRate = 23;
    private const double CoughDepth = 0.45;

    public static void Step(ref EngineState state, EngineSlot slot, bool wanted, double throttle, double deltaTime) {

        var cycle = slot.Engine.Data.Cycle;
        var burning = state.Phase is EnginePhase.Starting or EnginePhase.Running;

        if (wanted && !burning) {

            state.Phase = EnginePhase.Starting;
            state.Clock = -Lateness(slot);
            state.Throttle = throttle;

        } else if (!wanted && burning) {

            state.Phase = EnginePhase.Stopping;
            state.Clock = state.Failed ? 0 : -Lateness(slot) * 0.5;
            state.Cut = state.Level;
            state.Cause = state.Failed ? CutCause.Failed : state.Starved ? CutCause.Starved : CutCause.Commanded;

        }

        state.Clock += deltaTime;

        switch (state.Phase) {

            case EnginePhase.Starting:
                // Relit before the chamber has emptied, the last burn's gas still pushes.
                state.Level = Math.Max(cycle.StartLevel(state.Clock), state.Level * Math.Exp(-4 * deltaTime / cycle.TailOff));
                state.Phase = state.Clock >= cycle.FullAt ? EnginePhase.Running : state.Phase;
                break;

            case EnginePhase.Running:
                state.Level = cycle.StartLevel(state.Clock);
                state.Throttle += (throttle - state.Throttle) * (1 - Math.Exp(-deltaTime / Math.Max(cycle.ThrottleLag, 1e-3)));
                break;

            case EnginePhase.Stopping:
                state.Level = state.Cut * TailShare(cycle, state.Cause, state.Clock);
                state.Phase = state.Level <= 0 ? EnginePhase.Off : state.Phase;
                break;

            default:
                state.Level = 0;
                break;

        }

    }

    // While time is warped nothing burns, but what an engine did last goes on ageing.
    public static void Rest(Vessel vessel, double deltaTime) {

        for (var e = 0; e < vessel.Engines.Length; e++) {

            ref var state = ref vessel.Engines[e];

            state.Phase = EnginePhase.Off;
            state.Level = 0;
            state.Thrust = 0;
            state.Clock += deltaTime;

        }

        vessel.Thrust = 0;

    }

    // Share of the push at cutoff still there some seconds later.
    public static double TailShare(EngineCycleData cycle, CutCause cause, double seconds) {

        var scale = cause switch {

            CutCause.Starved => StarvedTail,
            CutCause.Failed => FailedTail,
            _ => 1,

        };

        var left = 1 - Math.Clamp(seconds / (cycle.TailOff * scale), 0, 1);
        var cough = cause == CutCause.Starved ? CoughDepth * Math.Pow(Math.Sin(seconds * CoughRate), 2) * (1 - left) : 0;

        return left * left * left * (1 - cough);

    }

    // How late this engine always is, in seconds: no two are quite alike.
    private static double Lateness(EngineSlot slot) => (slot.Index * 2654435761u >> 12 & 0xffff) / 65535.0 * slot.Engine.Data.Cycle.Scatter;

}
