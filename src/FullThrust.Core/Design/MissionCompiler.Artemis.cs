using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// Flights that go past the Moon instead of stopping low over it: round it and home, or on to a far orbit and back.
internal sealed partial class MissionCompiler {

    // Days from the first flyby until a far orbit crosses behind the Moon.
    private const double UntilFar = 7.9;

    private const double HomePerigee = 40_000;

    // Metres a second up to which thrusters do better than the engine, which is never lit for less than it takes to settle its propellant.
    private const double TrimSpeed = 8;

    // Whether a step belongs to such a flight, with its phases added if so.
    private bool Swing(OrbitStepDesign step, Action<PhaseData> follow) {

        var flyby = mission.Steps.FindIndex(s => s.Do == "flyby");

        if (flyby < 0 || step.Do is not ("high" or "moon" or "correct" or "flyby" or "distant" or "depart")) {

            return false;

        }

        if (Craft.Count < 2) {

            problems.Add($"{design.Name} has no spacecraft.");

            return true;

        }

        var index = mission.Steps.IndexOf(step);
        var distant = mission.Steps.Find(s => s.Do == "distant");

        // The flyby that a step before it leads to; none on the last leg.
        var ahead = mission.Steps.Skip(index).FirstOrDefault(s => s.Do == "flyby");

        PhaseData Burn(StageData stage, string leg, string name, string program) {

            var phase = Phase(stage, leg, name, program);

            phase.Engines = [Count(stage)];
            Set(phase, "lead", phase.Get("lead", CraftTurn));
            Set(phase, "perigee", HomePerigee);

            if (ahead is not null) {

                Set(phase, "height", ahead.Perigee);

            }

            return phase;

        }

        switch (step.Do) {

            case "high":
                var high = Burn(_flying, "departure", "Apogee raise", "high-orbit");

                high.Checkpoint = true;
                Set(high, "hours", step.Hours);
                Set(high, "after", step.Minutes * 60);
                follow(high);
                Part(follow);
                break;

            case "moon":
                var launcher = _flying == Top;
                var away = Burn(_flying, launcher ? "departure" : "burn", "Translunar injection", distant is null ? "free-return" : "to-flyby");

                away.Checkpoint = true;
                Set(away, "hours", step.Hours);
                Set(away, "after", step.Minutes * 60);
                follow(away);

                if (launcher) {

                    Part(follow);

                }

                break;

            case "correct":
                var trim = Burn(_flying, "trim", "Course correction", ahead is null ? "home-correction" : "flyby-correction");

                Set(trim, "hoursBefore", step.Hours);
                Set(trim, "small", TrimSpeed);

                if (ahead is null) {

                    // How high it comes in is all that counts by then.
                    Set(trim, "height", 1);

                } else {

                    Set(trim, "free", distant is null ? 1 : 0);

                }

                follow(trim);
                break;

            case "flyby" when distant is null:
                var pass = Phase(_flying, "flyby", "Lunar flyby", "flyby");

                pass.Checkpoint = true;
                follow(pass);
                break;

            case "flyby" when index == flyby:
                var swing = Burn(_flying, "burn", "Outbound powered flyby", "flyby-out");

                swing.Checkpoint = true;
                Set(swing, "size", distant.Apogee);
                Set(swing, "days", UntilFar);
                follow(swing);
                break;

            case "flyby":
                var back = Burn(_flying, "return", "Return powered flyby", "flyby-home");

                back.Checkpoint = true;
                Set(back, "hours", step.Hours);
                Set(back, "longitude", step.Longitude);
                follow(back);
                break;

            case "distant":
                var round = Burn(_flying, "burn", "Distant orbit insertion", "distant");

                Set(round, "size", step.Apogee);
                follow(round);
                break;

            case "depart":
                var leave = Burn(_flying, "burn", "Distant orbit departure", "depart");

                leave.Checkpoint = true;

                // It crosses behind the Moon halfway through its stay.
                Set(leave, "past", distant!.Hours / 2);
                Set(leave, "hours", step.Hours);
                follow(leave);
                break;

        }

        return true;

    }

    // The launcher's last stage has done its part.
    private void Part(Action<PhaseData> follow) {

        var part = Phase(_flying, "release", "Spacecraft separation", "coast");

        Set(part, "seconds", part.Get("seconds", 600));
        part.Steps = [new SequenceStepData { Name = "Separate spacecraft", Actions = [new SequenceActionData { Do = "separate", Stage = _flying.Id }] }];
        follow(part);
        _flying = Module;

    }

}
