using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// Flights of a winged craft that rides up on the side of its tank: orbit, work there, and home to a runway.
internal sealed partial class MissionCompiler {

    // Metres over the station's orbit it aims to stay under while it catches up, and kilometres behind it that the last leg starts from.
    private const double Trailing = 15_000;

    // Seconds into the flight that the second part of the climb begins at.
    private const double BoostersGone = 124;

    private const string DoorsGroup = "doors";

    // Seconds of sun a release needs beyond its steps, and the turn under the station with the docking after it.
    private const double ReleaseLight = 300;
    private const double DockLight = 2_100;

    // The stage its main engines empty.
    private StageData Tank => data.Stages.Find(s => s.Id == Top.Feed) ?? throw new InvalidDataException($"{design.Id}: {Top.Id} has no tank to draw on.");

    private StageData? Outpost => data.Stages.Find(s => s.Abroad is not null);

    // From the pad to the end of the mission.
    private void Shuttle() {

        Countdown(Tank, Top);

        var ascent = Phase(Top, "ascent", "Ascent", "ascent", $"{Top.Id}-insertion");

        // Nothing else may light on the pad.
        data.Phases[0].Mode = ascent.Mode;

        Set(ascent, "maxG", mission.Climb.MaxLoad);

        if (tuning.EndPitch is { } pitch) {

            Set(ascent, "endPitch", pitch);

        }

        if (mission.Inclination > 0) {

            Set(ascent, "inclination", mission.Inclination);

        }

        var kit = Kit(Sides[0]);
        var actions = new List<SequenceActionData>();

        foreach (var side in Sides) {

            var home = Ending(side).Do == Endings.Parachute ? Float(side) : null;

            actions.Add(new SequenceActionData { Do = "separate", Stage = side.Id, Phase = home });

        }

        ascent.Steps = [new SequenceStepData { Name = "Separate boosters", Actions = actions, When = new ConditionData { Of = "propellant", Stage = Sides[0].Id, Value = kit.Reserve.GetValueOrDefault(Ending(Sides[0]).Do) } }];

        if (Outpost is not null) {

            Phase(Outpost, "station", Outpost.Name, "station");

        }

        Orbit();
        Aborts();

    }

    // A spent booster's way down: over on its side, then under its drogue and its three mains.
    private string Float(StageData side) {

        var coast = Phase(side, "coast", "Coast", "parachute", $"{side.Id}-drogues");
        var drogues = Phase(side, "drogues", "Drogue parachute", "parachute", $"{side.Id}-mains");
        var mains = Phase(side, "mains", "Main parachutes", "parachute");

        static SequenceStepData At(string name, double height, params SequenceActionData[] actions) => new() { Name = name, When = new ConditionData { Of = "height", Value = height }, Actions = [.. actions] };

        coast.Steps = [At("Release nose cap", drogues.Get("height", 4_800), new SequenceActionData { Do = "jettison", Group = "cap" }, new SequenceActionData { Do = "deploy", Group = "drogues", Delay = 0.5 })];
        drogues.Steps = [At("Release main parachutes", mains.Get("height", 1_900), new SequenceActionData { Do = "stow", Group = "drogues" }, new SequenceActionData { Do = "jettison", Group = "frustum" }, new SequenceActionData { Do = "deploy", Group = "mains", Delay = 0.5 })];

        return coast.Id;

    }

    // Whether a step belongs to such a flight, with its phases added if so.
    private bool Glide(OrbitStepDesign step, Action<PhaseData> follow) {

        switch (step.Do) {

            case "reach":
                Insert(step, follow);

                return true;

            case "open":
                var open = Work("bay", "Open payload bay", 0, 0, follow);

                open.Steps = [Do("Open payload bay doors", 30, new SequenceActionData { Do = "deploy", Group = DoorsGroup })];
                open.Checkpoint = true;
                Work("coast", "Orbit", 0, Math.Max(step.Minutes * 60, 200), follow);

                return true;

            case "coast":
                Work("coast", "Orbit", 0, step.Minutes * 60 + step.Hours * 3600, follow);

                return true;

            case "deploy":
                Deploy(follow);

                return true;

            case "dock":
                Meet(step, follow);

                return true;

            case "undock":
                Leave(step, follow);

                return true;

            case "runway":
                Home(follow);

                return true;

            default:
                return false;

        }

    }

    private static SequenceStepData Do(string name, double after, params SequenceActionData[] actions) => new() { Name = name, After = after, Actions = [.. actions] };

    private PhaseData Work(string leg, string name, double rest, double seconds, Action<PhaseData> follow) {

        var phase = Phase(Top, leg, name, "attend");

        Set(phase, "seconds", Math.Max(seconds, rest));
        follow(phase);

        return phase;

    }

    // Out of the air to main engine cutoff, away from the tank, and a little up from it.
    private void Insert(OrbitStepDesign step, Action<PhaseData> follow) {

        var insertion = Phase(Top, "insertion", "Second stage", "insertion");

        Set(insertion, "maxG", mission.Climb.MaxLoad);
        Set(insertion, "inclination", mission.Inclination);
        Target(insertion, step);

        if (mission.Climb.HeadsUp > 0) {

            Set(insertion, "roll", 180);
            Set(insertion, "rollAfter", Math.Max(mission.Climb.HeadsUp - BoostersGone, 0));
            Set(insertion, "rollTime", 36);

        }

        insertion.Steps = [

            new SequenceStepData { Name = "MECO", Actions = [new SequenceActionData { Do = "shutdown", Stage = Top.Id }] },
            new SequenceStepData { Name = "Separate external tank", After = insertion.Get("partAfter", 18), Actions = [new SequenceActionData { Do = "separate", Stage = Tank.Id }] },

        ];

        follow(insertion);

        var clear = Work("clear", "Tank separation", 0, 75, follow);

        Set(clear, "away", clear.Get("away", 0.12));
        Set(clear, "awaySeconds", clear.Get("awaySeconds", 10));

        // Over the holes in its belly that the tank's pipes ran through.
        clear.Steps = [Do("Close umbilical doors", 25, new SequenceActionData { Do = "deploy", Group = "tank-doors" })];

    }

    // Lifts the load out on the arm, lets it unfold and lets it go; without an arm it is sprung out.
    private void Deploy(Action<PhaseData> follow) {

        if (Top.Parts.Find(p => p.Id == BayLoader.Part) is not { } load) {

            problems.Add($"{design.Name} carries no payload.");

            return;

        }

        var choice = library.Payload(mission.Cargo.Length > 0 ? mission.Cargo : design.Cargo!.Payload);
        var phase = Work("deploy", $"Deploy {load.Name}", 0, 0, follow);

        var before = data.Phases[^2];

        phase.Checkpoint = true;

        if (load.Take is not { } take) {

            var tipped = choice.Tilt > 0;

            phase.Steps = tipped ? [Do("Raise cradle", 30, new SequenceActionData { Do = "deploy", Group = BayLoader.Cradle })] : [];
            phase.Steps.Add(Do($"Release {load.Name}", tipped ? BayLoader.Tipping + 60 : 60, new SequenceActionData { Do = "jettison", Group = BayLoader.Part }));

        } else {

            var seconds = Kit(Top).Arm!.Seconds;

            phase.Steps = [Do($"Lift {load.Name}", 30, new SequenceActionData { Do = "deploy", Group = take.Group, To = ArmPlanner.Held + 0.01 })];

            var wait = seconds * ArmPlanner.Held + 20;

            foreach (var unfold in choice.Unfold) {

                foreach (var action in unfold.Actions) {

                    action.Group = $"{BayLoader.Part}-{action.Group}";

                }

                phase.Steps.Add(Do(unfold.Name, wait, [.. unfold.Actions]));
                wait = Math.Max(unfold.After, 30);

            }

            phase.Steps.Add(Do($"Release {load.Name}", wait, new SequenceActionData { Do = "jettison", Group = BayLoader.Part }));
            phase.Steps.Add(Do("Stow robot arm", 5, new SequenceActionData { Do = "deploy", Group = take.Group }));

            var stow = Work("stow", "Stow robot arm", 0, seconds * (1 - ArmPlanner.Held) + 20, follow);

            stow.Checkpoint = true;

        }

        if (before.Program == "attend" && before.Steps.Count == 0) {

            Set(before, "light", phase.Steps.Sum(s => s.After) + ReleaseLight);

        }

    }

    // Catches up with the station, comes round in front of it and docks.
    private void Meet(OrbitStepDesign step, Action<PhaseData> follow) {

        if (Outpost is not { } station) {

            problems.Add($"{mission.Name} has no station to go to.");

            return;

        }

        PhaseData Toward(string leg, string name, string program) {

            var phase = Phase(_flying, leg, name, program);

            phase.Mate = station.Id;
            follow(phase);

            return phase;

        }

        var chase = Toward("chase", "Rendezvous", "chase");

        Set(chase, "trail", Trailing);
        chase.Checkpoint = true;

        Set(Toward("match", "Rendezvous", "match"), "trail", Trailing);

        var approach = Toward("approach", "Station approach", "approach");

        approach.Checkpoint = true;
        Set(approach, "light", DockLight);
        Set(approach, "straight", station.Dock!.Faces[0] > 0.5 ? 1 : 0);

        var dock = Toward("docking", "Docking", "dock");

        dock.Checkpoint = true;

        var stay = Phase(_flying, "docked", $"Docked at {station.Name}", "station");

        Set(stay, "hours", Math.Max(step.Hours, 0.05));
        stay.Checkpoint = true;
        stay.Steps = [new SequenceStepData { Name = "Undock", Actions = [new SequenceActionData { Do = "undock", Phase = $"{station.Id}-station" }] }];
        follow(stay);

    }

    // Backs off the way it came, and drops below and ahead.
    private void Leave(OrbitStepDesign step, Action<PhaseData> follow) {

        var leave = Phase(_flying, "leaving", "Departure", "leave");

        leave.Mate = Outpost?.Id;
        Set(leave, "seconds", Math.Max(step.Minutes * 60, 600));
        follow(leave);

    }

    // Shuts its bay, leaves orbit when a runway comes within reach, and glides to it.
    private void Home(Action<PhaseData> follow) {

        if (mission.Runway.Length == 0) {

            problems.Add($"{mission.Name} has no runway to land on.");

            return;

        }

        var close = Work("closing", "Prepare for entry", 0, 200, follow);

        close.Steps = [Do("Close payload bay doors", 20, new SequenceActionData { Do = "stow", Group = DoorsGroup })];

        PhaseData Toward(string leg, string name, string program, bool checkpoint = false) {

            var phase = Phase(Top, leg, name, program);

            phase.Spot = mission.Runway;
            phase.Decide = "always";
            phase.Checkpoint = checkpoint;
            follow(phase);

            return phase;

        }

        Toward("waiting", "Wait for deorbit", "runway-orbit", true);
        Toward("deorbit", "Deorbit burn", "runway-deorbit");
        Toward("entry", "Entry", "glide-entry", true);
        Toward("energy", "Terminal area", "glide-energy", true);
        Toward("landing", "Approach and landing", "glide-landing", true);

    }

}
