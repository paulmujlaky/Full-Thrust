using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

public enum FailureRate {

    Off,
    Realistic,
    Frequent,

}

// Engines that give out at random, each burn its own roll of the dice.
public sealed class EngineFailures {

    // Most relights that go wrong do so as the engine starts; the rest within this many seconds.
    private const double StartShare = 0.7;
    private const double StartFuse = 0.3;
    private const double RelightFuse = 15;

    // Seconds a nozzle lasts with the flow tearing off its wall.
    private const double TornFuse = 2;

    // Of the engines that give out: those whose chamber wall burns through first, and those that come apart at once.
    private const double EatenShare = 0.25;
    private const double BurstShare = 0.17;

    // How much rarer both are on a relight, which mostly just fails to start.
    private const double RelitHarm = 0.15;

    // Seconds copper burns before an eaten engine is done, and how often it ends with a bang.
    private const double EatenLeast = 2;
    private const double EatenMost = 7;
    private const double EatenBursts = 0.35;

    // Share of burns that run rich in fuel.
    private const double RichShare = 0.025;

    private ulong _state;

    private readonly List<int> _torn = [];

    public EngineFailures(ulong seed) {

        _state = seed | 1;

    }

    public FailureRate Rate { get; set; }

    // Restored with a checkpoint, so a retry meets the same luck.
    public ulong State {

        get => _state;
        set => _state = value | 1;

    }

    // Engines that came apart in the last update.
    public IReadOnlyList<int> Torn => _torn;

    // Whether something this likely in one flight happens in this one.
    public bool Strikes(double[] odds) => Of(odds) is > 0 and var share && Next() < share;

    private double Of(double[] odds) => Rate switch {

        FailureRate.Realistic => odds[0],
        FailureRate.Frequent => odds[1],
        _ => 0,

    };

    public double Roll(double from, double to) => from + (to - from) * Next();

    // Counts down the engines' fuses and returns how many gave out in this step.
    public int Update(Vessel vessel, double deltaTime) {

        var failed = 0;

        _torn.Clear();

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
                engine.Fuse = Fuse(vessel.Vehicle.Engines[e], engine.Burns > 1);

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
            engine.Copper = Math.Min(engine.Copper + engine.Eating * deltaTime, 1);

            if (engine.Fuse > 0) {

                continue;

            }

            if (Rate != FailureRate.Off && engine.Eating <= 0) {

                var draw = Next() / (engine.Burns > 1 ? RelitHarm : 1);

                if (draw < EatenShare && vessel.Vehicle.Engines[e].Engine.Data.Copper) {

                    Eat(ref engine, Roll(EatenLeast, EatenMost), Next() < EatenBursts);

                    continue;

                }

                engine.Bursts = draw is >= EatenShare and < EatenShare + BurstShare;

            }

            Fail(vessel, e);
            failed++;

            if (engine.Bursts) {

                _torn.Add(e);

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
    private double Fuse(in EngineSlot slot, bool relit) {

        if (slot.Trouble is not { } trouble || Next() >= Of(relit ? trouble.Relight : trouble.Burn)) {

            return 0;

        }

        if (relit) {

            return Next() < StartShare ? StartFuse : StartFuse + Next() * RelightFuse;

        }

        // Three rolls together gather round the middle.
        var spread = (Next() + Next() + Next()) / 1.5 - 1;

        return Math.Max(trouble.Peak + spread * trouble.Spread, StartFuse);

    }

    // Sets an engine burning its own chamber wall for so many seconds.
    public static void Eat(ref EngineState engine, double seconds, bool bursts) {

        engine.Eating = 1 / seconds;
        engine.Fuse = seconds;
        engine.Bursts = bursts;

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
