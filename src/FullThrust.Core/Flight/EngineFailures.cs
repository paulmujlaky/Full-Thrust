namespace FullThrust.Core.Flight;

public enum FailureRate {

    Off,
    Realistic,
    Frequent,

}

// Engines that give out at random, each burn its own roll of the dice.
public sealed class EngineFailures {

    private const double RealisticChance = 1.0 / 200;
    private const double FrequentChance = 1.0 / 50;

    // Longest a doomed engine lasts, and how often it fails right at ignition.
    private const double LongestFuse = 150;
    private const double StartShare = 0.3;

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

        var chance = Rate switch {

            FailureRate.Realistic => RealisticChance,
            FailureRate.Frequent => FrequentChance,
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

                if (Next() < chance) {

                    engine.Fuse = Next() < StartShare ? 0.5 : Next() * LongestFuse;

                }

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
