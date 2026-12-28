using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

public enum FailureRate {

    Off,
    Realistic,
    Frequent,

}

// Engines that give out at random, each burn its own roll of the dice.
public sealed class EngineFailures {

    // How much worse than in life the odds are when failures are frequent.
    private const double FrequentScale = 5;

    // Most relights that go wrong do so as the engine starts; the rest within this many seconds.
    private const double StartShare = 0.7;
    private const double StartFuse = 0.3;
    private const double RelightFuse = 15;

    // Seconds a nozzle lasts with the flow tearing off its wall.
    private const double TornFuse = 2;

    // Share of burns that run rich in fuel.
    private const double RichShare = 0.025;

    private ulong _state;

    public EngineFailures(ulong seed) {

        _state = seed | 1;

    }

    public FailureRate Rate { get; set; }

    // Restored with a checkpoint, so a retry meets the same luck.
    public ulong State {

        get => _state;
        set => _state = value | 1;

    }

    // Counts down the engines' fuses and returns how many gave out in this step.
    public int Update(Vessel vessel, double deltaTime) {

        var scale = Rate switch {

            FailureRate.Realistic => 1,
            FailureRate.Frequent => FrequentScale,
            _ => 0,

        };

        var failed = 0;

        for (var e = 0; e < vessel.Engines.Length; e++) {

            ref var engine = ref vessel.Engines[e];

            if (engine.Level <= 0) {

                engine.Rolled = false;
                engine.Fuse = 0;

                continue;

            }

            if (!engine.Rolled) {

                engine.Rolled = true;
                engine.Burns++;
                engine.Rich = Rich(e, engine.Burns);
                engine.Fuse = Fuse(vessel.Vehicle.Engines[e], engine.Burns > 1, scale);

            }

            if (engine.Fuse <= 0 && vessel.Environment.Air.Pressure > vessel.Vehicle.Engines[e].Engine.SeparationPressure) {

                engine.Fuse = TornFuse;

            }

            // Once told to stop it no longer burns down its fuse.
            if (engine.Phase == EnginePhase.Stopping) {

                engine.Fuse = 0;

            }

            if (engine.Fuse <= 0) {

                continue;

            }

            engine.Fuse -= deltaTime;

            if (engine.Fuse <= 0) {

                Fail(vessel, e);
                failed++;

            }

        }

        return failed;

    }

    // Drawn aside from the dice, so that how an engine looks never changes what fails.
    private double Rich(int engine, int burn) {

        var draw = new EngineFailures(_state ^ ((ulong)(engine * 64 + burn) * 0x9E3779B97F4A7C15));

        draw.Next();

        return draw.Next() < RichShare ? 0.45 + 0.55 * draw.Next() : 0;

    }

    // Seconds a burn lasts before the engine gives out, or 0 if it is not going to.
    private double Fuse(in EngineSlot slot, bool relit, double scale) {

        if (slot.Trouble is not { } trouble || Next() >= (relit ? trouble.Relight : trouble.Burn) * scale) {

            return 0;

        }

        if (relit) {

            return Next() < StartShare ? StartFuse : StartFuse + Next() * RelightFuse;

        }

        // Three rolls together gather round the middle.
        var spread = (Next() + Next() + Next()) / 1.5 - 1;

        return Math.Max(trouble.Peak + spread * trouble.Spread, StartFuse);

    }

    public static void Fail(Vessel vessel, int engine) {

        ref var state = ref vessel.Engines[engine];

        state.Failed = true;
        state.Fuse = 0;
        EngineSelector.Select(vessel, vessel.Vehicle.Engines[engine].Stage);

    }

    // xorshift64*, as one word of state is all a checkpoint has to keep.
    private double Next() {

        _state ^= _state >> 12;
        _state ^= _state << 25;
        _state ^= _state >> 27;

        return (_state * 0x2545F4914F6CDD1Dul >> 11) * (1.0 / (1ul << 53));

    }

}
