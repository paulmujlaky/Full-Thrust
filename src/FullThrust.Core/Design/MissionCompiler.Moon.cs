using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// The part of a mission that a spacecraft flies: to the Moon, down to it, and home.
internal sealed partial class MissionCompiler {

    // Seconds a craft gets to turn round before a burn.
    private const double CraftTurn = 240;

    // Hours from reaching the Moon until its lander casts off, and from there until it is down.
    private const double UntilUndock = 24.4;
    private const double UntilDown = 2.6;

    public const double UntilLanding = UntilUndock + UntilDown;

    // Hours before it meets the air that the capsule drops the module behind it.
    private const double UntilAlone = 0.25;

    // The stage whose engines do the work at this point of the mission.
    private StageData _flying = null!;

    private List<StageData> Craft => data.Stages.FindAll(s => !IsSide(s) && Kit(s).Role == "craft");

    // What brings its crew home, what drives it, and what lands, from the bottom up.
    private StageData Capsule => Craft[^1];

    private StageData Module => Craft[^2];

    private List<StageData> Lander => [.. Craft.SkipLast(2)];

    private void Travel(OrbitStepDesign step, Action<PhaseData> follow) {

        if (Craft.Count < 2) {

            problems.Add($"{design.Name} has no spacecraft.");

            return;

        }

        var site = mission.Steps.Find(s => s.Do == "land");
        var orbit = mission.Steps.Find(s => s.Do == "capture");

        // Where the way to the Moon has to lead.
        void AimAtMoon(PhaseData phase) {

            Set(phase, "height", (orbit ?? mission.Steps.Find(s => s.Do == "moon")!).Perigee);
            Set(phase, "latitude", site?.Latitude ?? 0);
            Set(phase, "longitude", site?.Longitude ?? 0);
            Set(phase, "landAfter", UntilUndock + UntilDown);
            Set(phase, "lead", phase.Get("lead", CraftTurn));

        }

        switch (step.Do) {

            case "moon":
                var away = Phase(_flying, "departure", "Translunar injection", "to-moon");

                away.Engines = [Count(_flying)];
                away.Checkpoint = true;
                AimAtMoon(away);
                Set(away, "hours", step.Hours);
                Set(away, "after", step.Minutes * 60);
                follow(away);

                if (_flying != Top) {

                    break;

                }

                // The launcher's last stage has done its part.
                var part = Phase(_flying, "release", "Spacecraft separation", "coast");

                Set(part, "seconds", part.Get("seconds", 600));
                part.Steps = [new SequenceStepData { Name = "Separate spacecraft", Actions = [
                    new SequenceActionData { Do = "jettison", Group = "panels" },
                    new SequenceActionData { Do = "separate", Stage = (Lander.Count > 0 ? Lander[^1] : _flying).Id, Delay = Lander.Count > 0 ? 1 : 0 },
                ] }];
                follow(part);
                _flying = Module;
                break;

            case "extract":
                if (Lander.Count == 0) {

                    problems.Add($"{design.Name} has no lander.");

                    break;

                }

                var dock = Phase(Module, "docking", "Docking", "dock");

                dock.Mate = Lander[^1].Id;
                dock.Checkpoint = true;
                follow(dock);

                var pull = Phase(Module, "extraction", "Extraction", "coast");

                Set(pull, "seconds", pull.Get("seconds", 300));
                pull.Steps = [new SequenceStepData { Name = $"Extract {Lander[^1].Name.Split(' ')[0].ToLowerInvariant()} module", Actions = [new SequenceActionData { Do = "part", Stage = Top.Id }] }];
                follow(pull);
                break;

            case "correct":
                var home = mission.Steps.FindIndex(s => s.Do == "home") is >= 0 and var turn && mission.Steps.IndexOf(step) > turn;
                var trim = Phase(_flying, "trim", "Course correction", home ? "home-correction" : "correction");

                trim.Engines = [Count(_flying)];
                AimAtMoon(trim);
                Set(trim, "hoursBefore", step.Hours);

                if (home) {

                    // Close to home only the height it passes at is still worth a push.
                    Set(trim, "height", step.Hours < 6 ? 1 : 0);

                }

                follow(trim);
                break;

            case "capture":
                var capture = Phase(_flying, "capture", "Lunar orbit insertion", "capture");

                capture.Engines = [Count(_flying)];
                capture.Checkpoint = true;
                Set(capture, "lead", capture.Get("lead", CraftTurn));
                Set(capture, "perigee", step.Perigee);
                Set(capture, "apogee", step.Apogee);
                follow(capture);
                break;

            case "land":
                Land(step, follow);
                break;

            case "home":
                var back = Phase(_flying, "return", "Trans-Earth injection", "home");

                back.Engines = [Count(_flying)];
                back.Checkpoint = true;
                Set(back, "lead", back.Get("lead", CraftTurn));
                Set(back, "hours", step.Hours);
                Set(back, "longitude", step.Longitude);
                Set(back, "wait", step.Minutes / 60);
                follow(back);
                break;

            case "splashdown":
                Splash(follow);
                break;

        }

    }

    // Down to the Moon and back up, while the ship waits in orbit.
    private void Land(OrbitStepDesign step, Action<PhaseData> follow) {

        if (Lander.Count < 2) {

            problems.Add($"{design.Name} has no lander.");

            return;

        }

        var (descent, ascent) = (Lander[^2], Lander[^1]);
        var last = (PhaseData?)null;

        PhaseData Then(PhaseData phase) {

            if (last is not null) {

                last.Next = phase.Id;

            }

            return last = phase;

        }

        // The lander's own flight, from casting off until it is back.
        var free = Phase(ascent, "free", "Lander checkout", "coast");
        var first = Then(free);

        Set(free, "seconds", free.Get("seconds", 900));
        free.Checkpoint = true;

        if (descent.Parts.Exists(p => p.Motions.Exists(m => m.Group == "legs"))) {

            free.Steps = [new SequenceStepData { Name = "Lower landing legs", After = free.Get("legs", 30), Actions = [new SequenceActionData { Do = "deploy", Group = "legs" }] }];

        }

        var lower = Then(Phase(descent, "lower", "Descent orbit insertion", "lower"));
        var landing = Then(Phase(descent, "landing", "Powered descent", "moon-landing"));

        foreach (var phase in new[] { lower, landing }) {

            phase.Engines = [Count(descent)];
            Set(phase, "latitude", step.Latitude);
            Set(phase, "longitude", step.Longitude);
            Set(phase, "lead", phase.Get("lead", CraftTurn));

        }

        landing.Checkpoint = true;

        var surface = Then(Phase(ascent, "surface", "Lunar surface", "surface"));

        surface.Mate = Module.Id;
        surface.Checkpoint = true;
        Set(surface, "hours", step.Hours);
        surface.Steps = [new SequenceStepData { Name = "Lift off", Actions = [
            new SequenceActionData { Do = "ignite", Stage = ascent.Id },
            new SequenceActionData { Do = "separate", Stage = descent.Id, Delay = surface.Get("hold", 0.3) },
        ] }];

        var rise = Then(Phase(ascent, "rise", "Lunar ascent", "moon-rise"));

        rise.Mate = Module.Id;
        rise.Engines = [Count(ascent)];
        Set(rise, "altitude", rise.Get("altitude", 18_500));
        Set(rise, "other", rise.Get("other", 84_000));
        rise.Steps = [new SequenceStepData { Name = "Shut down engine", Actions = [new SequenceActionData { Do = "shutdown", Stage = ascent.Id }] }];

        var meet = Then(Phase(ascent, "rendezvous", "Rendezvous", "rendezvous"));

        meet.Mate = Module.Id;
        meet.Checkpoint = true;

        var dock = Then(Phase(ascent, "docking", "Docking", "dock"));

        dock.Mate = Module.Id;
        Set(dock, "joins", 1);

        // The ship's part of it.
        var undock = Phase(Module, "undocking", "Lunar orbit", "coast");

        Set(undock, "arrival", UntilUndock);
        undock.Steps = [new SequenceStepData { Name = "Undock lander", Actions = [new SequenceActionData { Do = "undock", Phase = first.Id, FocusLower = true }] }];
        follow(undock);

        var wait = Phase(Module, "waiting", "Lunar orbit", "await");

        wait.Mate = ascent.Id;
        follow(wait);

        var leave = Phase(Module, "jettison", "Lunar orbit", "coast");

        Set(leave, "seconds", leave.Get("seconds", 5_400));
        leave.Checkpoint = true;
        leave.Steps = [new SequenceStepData { Name = "Jettison ascent stage", Actions = [new SequenceActionData { Do = "undock" }] }];
        follow(leave);

    }

    // Alone into the air, and down on the sea under its parachutes.
    private void Splash(Action<PhaseData> follow) {

        var part = Phase(Module, "parting", "Earth approach", "coast");

        Set(part, "arrival", -UntilAlone);
        part.Checkpoint = true;
        part.Steps = [new SequenceStepData { Name = $"Separate {Module.Name.ToLowerInvariant()}", Actions = [new SequenceActionData { Do = "separate", Stage = Module.Id }] }];
        follow(part);
        Fall(follow);

    }

    // The capsule alone, from the air to the ground.
    private void Fall(Action<PhaseData> follow) {

        var entry = Phase(Capsule, "entry", "Entry", "reentry");
        var drogues = Phase(Capsule, "drogues", "Drogue parachutes", "parachute");
        var mains = Phase(Capsule, "mains", "Main parachutes", "parachute");

        entry.Checkpoint = true;
        entry.Steps = [new SequenceStepData { Name = "Deploy drogue parachutes", When = new ConditionData { Of = "height", Value = drogues.Get("height", 7_300) }, Actions = [new SequenceActionData { Do = "deploy", Group = "drogues" }] }];
        drogues.Steps = [new SequenceStepData { Name = "Deploy main parachutes", When = new ConditionData { Of = "height", Value = mains.Get("height", 3_050) }, Actions = [new SequenceActionData { Do = "stow", Group = "drogues" }, new SequenceActionData { Do = "deploy", Group = "mains", Delay = 0.5 }] }];
        follow(entry);
        follow(drogues);
        follow(mains);
        _flying = Capsule;

    }

}
