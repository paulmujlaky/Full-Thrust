using FullThrust.Core.Flight.Guidance;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// The ways out of a winged craft's climb. Nothing in the mission leads to them: the flight turns to them itself.
internal sealed partial class MissionCompiler {

    // Metres up to which an orbit is close enough to the one an abort leaves it in for the mission to go on, and the ends of that one and of the way up to it (PUB, EST).
    private const double Worthwhile = 400_000;
    private const double LowOrbit = 188_000;
    private const double LowApogee = 206_000;
    private const double LowPerigee = 20_000;

    private void Aborts() {

        if (!Kit(Top).Flight.ContainsKey("rtls")) {

            return;

        }

        PhaseData Leg(string leg, string name, string program, PhaseData? next = null, bool checkpoint = false) {

            var phase = Phase(Top, leg, name, program, next?.Id);

            phase.Decide = "always";
            phase.Checkpoint = checkpoint;

            return phase;

        }

        PhaseData Way(AbortMode mode, string leg, string name, string program, PhaseData next) {

            var phase = Leg(leg, name, program, next, true);

            Set(phase, "abort", (int)mode);
            phase.Steps = [

                new SequenceStepData { Name = "MECO", Actions = [new SequenceActionData { Do = "shutdown", Stage = Top.Id }] },
                new SequenceStepData { Name = "Separate external tank", After = phase.Get("partAfter", 16), Actions = [new SequenceActionData { Do = "separate", Stage = Tank.Id }] },

            ];

            return phase;

        }

        // All that glide end alike, on whatever runway was chosen.
        var landing = Leg("landing", "Approach and landing", "glide-landing", null, true);
        var energy = Leg("energy", "Terminal area", "glide-energy", landing, true);
        var entry = Leg("entry", "Entry", "glide-entry", energy, true);

        // What the climb had no time to burn goes on the way down.
        foreach (var name in (string[])["dump", "dumpTo"]) {

            entry.Settings[name] = Kit(Top).Flight["tal"].Settings[name];

        }

        var recovery = Leg("recovery", "Glide recovery", "abort-recovery", entry, true);
        var clear = Leg("clear", "Tank separation", "attend", entry);

        Set(clear, "seconds", 30);
        Set(clear, "away", clear.Get("away", 0.12));
        Set(clear, "awaySeconds", clear.Get("awaySeconds", 10));

        Way(AbortMode.Return, "rtls", "Return to launch site", "abort-return", recovery);
        Way(AbortMode.Across, "tal", "Transatlantic landing", "abort-across", clear);
        Way(AbortMode.Adrift, "adrift", "Contingency abort", "abort-adrift", recovery);

        Lower();

    }

    // A lower orbit, and from there on with the mission if that will do, or home.
    private void Lower() {

        var last = (PhaseData?)null;
        var first = data.Phases.Count;

        void Follow(PhaseData phase) {

            if (last is not null) {

                last.Next = phase.Id;

            }

            last = phase;

        }

        Insert(new OrbitStepDesign { Do = "reach", Perigee = LowPerigee, Apogee = LowApogee }, Follow);

        var insertion = data.Phases[first];

        insertion.Name = "Abort to orbit";
        Set(insertion, "abort", (int)AbortMode.Orbit);
        Set(insertion, "throttle", 1);

        var burn = Phase(Top, "burn", "Orbit change", "transfer");

        Set(burn, "lead", burn.Get("lead", TurnSeconds));
        Set(burn, "perigee", LowOrbit);
        Set(burn, "apogee", 0);
        Set(burn, "at", 3);
        Follow(burn);

        var low = !mission.Steps.Exists(s => s.Do == "dock") && mission.Steps.TrueForAll(s => Math.Max(s.Apogee, s.Perigee) <= Worthwhile);
        var on = low ? data.Phases.Find(p => p.Id == $"{Top.Id}-bay") : null;

        burn.Next = (on ?? data.Phases.Find(p => p.Id == $"{Top.Id}-closing"))?.Id;

    }

}
