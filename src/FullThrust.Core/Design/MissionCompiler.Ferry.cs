using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// Flights of a capsule to a station and home to dry land.
internal sealed partial class MissionCompiler {

    // Whether a step belongs to such a flight, with its phases added if so.
    private bool Ferry(OrbitStepDesign step, Action<PhaseData> follow) {

        if (Craft.Count < 2 || !mission.Steps.Exists(s => s.Do == "descend") || step.Do == "reach") {

            return false;

        }

        if (_flying == Top) {

            Part(follow);

            if (Outpost is not null) {

                Phase(Outpost, "station", Outpost.Name, "station");

            }

        }

        switch (step.Do) {

            case "dock":
                Meet(step, follow);

                return true;

            case "undock":
                Leave(step, follow);

                return true;

            case "descend":
                Descend(step, follow);

                return true;

            default:
                return false;

        }

    }

    // Brakes over the far side of the planet, drops everything but the capsule before the air, and lands that under its parachute.
    private void Descend(OrbitStepDesign step, Action<PhaseData> follow) {

        PhaseData Toward(StageData stage, string leg, string name, string program) {

            var phase = Phase(stage, leg, name, program);

            Set(phase, "latitude", step.Latitude);
            Set(phase, "longitude", step.Longitude);
            follow(phase);

            return phase;

        }

        var flight = Kit(Capsule).Flight["entry"];
        var wait = Toward(Module, "waiting", "Wait for deorbit", "orbit");
        var burn = Toward(Module, "deorbit", "Deorbit burn", "deorbit");

        wait.Checkpoint = true;
        burn.Engines = [Count(Module)];
        Set(burn, "askew", flight.Get("askew", 18));
        Set(burn, "bank", flight.Get("bank", 62));

        var part = Phase(Module, "parting", "Module separation", "coast");

        Set(part, "arrival", 0);
        part.Checkpoint = true;
        part.Steps = [new SequenceStepData { Name = "Separate modules", Actions = [
            new SequenceActionData { Do = "jettison", Group = "orbital" },
            new SequenceActionData { Do = "separate", Stage = Module.Id, Delay = 0.5 },
        ] }];
        follow(part);

        Fall(follow);

    }

}
