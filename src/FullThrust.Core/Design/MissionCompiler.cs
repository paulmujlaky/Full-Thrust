using System.Globalization;
using System.Text.Json;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// Turns a mission's choices into the phases the assist flies.
internal sealed partial class MissionCompiler(VehicleDesign design, MissionDesign mission, DesignLibrary library, MissionTuning tuning, VehicleData data, List<string> problems) {

    // Degrees a climb ends steeper or shallower than the best one, and what one that goes up only to come down ends at.
    private const double StyleDegrees = 7;
    private const double HopPitch = 84;

    // Metres under which side boosters and the core all push as hard as they can, and the core's throttle after that until the boosters are gone.
    private const double CoreEase = 1_500;
    private const double CoreThrottle = 0.6;

    // Minutes after which the orbit passes over the site again.
    private const double OnceRound = 100;

    // Perigee, in metres, that a stage brakes to so that it burns up.
    private const double BurnUp = 20_000;

    // Seconds a stage in orbit gets to turn right round before a burn.
    private const double TurnSeconds = 75;

    // Seconds before touchdown that legs come out.
    private const double LegsBefore = 7;

    // How a stage that usually flies on top leaves another one.
    private static readonly List<SequenceActionData> Parting = [new() { Do = "shutdown", Stage = "lower" }, new() { Do = "separate", Stage = "lower", Delay = 1 }, new() { Do = "ignite", Stage = "upper", Delay = 4 }];

    private readonly SiteChoice _site = library.Site(mission.Site);

    // Landing pads near the site not taken yet.
    private readonly Queue<string> _pads = new(library.Site(mission.Site).Pads);

    // The last stage of the launcher, whatever spacecraft it carries.
    private StageData Top => Stack[^1];

    // What takes it all to its first orbit: the last stage, or the one under it if its kit flies an insertion of its own.
    private StageData Inserter => !design.Own && Stack is [.., var below, _] && Kit(below).Flight.ContainsKey("insertion") ? below : Top;

    private List<StageData> Sides => data.Stages.FindAll(IsSide);

    private List<StageData> Stack => data.Stages.FindAll(s => !IsSide(s) && Kit(s).Role is not ("craft" or "station"));

    private static bool IsSide(StageData stage) => stage.Perch is null && (stage.Axis[0] != 0 || stage.Axis[1] != 0);

    private KitData Kit(StageData stage) => stage.Abroad is not null ? library.Kit(mission.Station) : library.Kit(IsSide(stage) ? design.Side!.Stage : design.Stages.Find(s => s.Id == stage.Id)!);

    // One stage that goes up and comes back down, without an orbit in between.
    private bool Hop => Stack.Count == 1 && mission.Suborbital;

    // A booster that throws what comes down by parachute, each to land on its own.
    private bool Lob => Stack.Count == 2 && mission.Suborbital && Kit(Top).Endings.Contains(Endings.Parachute);

    private EndingDesign Ending(StageData stage) => mission.Ending(IsSide(stage) ? "side" : stage.Id);

    public void Run() {

        var stack = Stack;

        if (Top.Wing is not null) {

            Shuttle();
            AddRules();

            return;

        }

        Countdown(stack[0]);

        for (var i = 0; i < stack.Count - 1; i++) {

            Climb(stack[i], stack[i + 1], i == 0);

        }

        if (stack.Count == 1) {

            Climb(stack[0], null, true);

        }

        if (Lob) {

            Descend(Top);

        } else if (!Hop) {

            Orbit();

        }

        AddRules();

    }

    // Degrees a style of climb ends steeper than the best.
    public static double Lean(string style) => style switch { "steep" => StyleDegrees, "shallow" => -StyleDegrees, _ => 0 };

    // A phase of a kit's leg under a stage's own name, last in the plan.
    private PhaseData Phase(StageData stage, string leg, string name, string program, string? next = null) {

        var legs = Kit(stage).Flight;

        // One that usually goes all the way climbs under another as it would alone.
        var phase = legs.TryGetValue(leg, out var kept) || leg == "climb" && legs.TryGetValue("insertion", out kept) ? StageBuilder.Copy(kept) : new PhaseData();

        phase.Id = $"{stage.Id}-{leg}";

        // The same leg may be flown more than once.
        for (var n = 2; data.Phases.Exists(p => p.Id == phase.Id); n++) {

            phase.Id = $"{stage.Id}-{leg}-{n}";

        }

        phase.Name = name;
        phase.Program = program;
        phase.Next = next;

        for (var i = 0; i < phase.Engines.Count; i++) {

            phase.Engines[i] = Fit(stage, phase.Engines[i]);

        }

        data.Phases.Add(phase);

        return phase;

    }

    private static void Set(PhaseData phase, string name, double value) => phase.Settings[name] = JsonSerializer.SerializeToElement(value);

    private static void Set(PhaseData phase, string name, double[] values) => phase.Settings[name] = JsonSerializer.SerializeToElement(values);

    private static double Thrust(StageData stage, IReadOnlyList<EngineData> engines) => stage.Engines.Sum(m => m.Count * engines.First(e => e.Id == m.Engine).ThrustVacuum);

    private static int Count(StageData stage) => stage.Engines.Sum(m => m.Count);

    private bool Solid(StageData stage) => stage.Engines.Exists(m => data.Engines.Find(e => e.Id == m.Engine)!.Grain.Length > 0);

    // How many of a stage's engines push it about as hard as so many do in its kit.
    private int Fit(StageData stage, int count) {

        var kit = Kit(stage).Stage;
        var before = Count(kit);
        var after = Count(stage);

        if (count == before || after <= 1) {

            return after;

        }

        var each = Thrust(stage, data.Engines) / after / stage.DryMass;
        var standard = Thrust(kit, [.. library.Engines.Select(e => e.Data)]) / before / kit.DryMass;
        var wanted = count * standard;

        // As good as the kit's own: what flies that flies this.
        if (after == before && Math.Abs(each / standard - 1) < 0.1) {

            return count;

        }

        var alone = stage.Engines[0].RingRadius == 0;
        var best = 1;

        for (var n = 1; n <= after; n++) {

            // Round one in the middle only pairs push evenly; without it one alone never does.
            if (alone ? n % 2 == 0 && n != after : n == 1) {

                continue;

            }

            if (best == 1 && !alone || Math.Abs(Math.Log(n * each / wanted)) < Math.Abs(Math.Log(best * each / wanted))) {

                best = n;

            }

        }

        return best;

    }

    private void Countdown(StageData first, StageData? burning = null) {

        if (design.Own ? !_site.Takes(design, library) : !Sides.Append(first).Any(s => _site.Fits.Contains(Kit(s).Id))) {

            problems.Add($"{first.Name} does not fit the launch mount at {_site.Name}.");

        }

        var phase = new PhaseData { Id = "pad", Name = "Launch", Program = "hold", Next = $"{(burning ?? first).Id}-ascent", Checkpoint = true, Steps = StageBuilder.Copy(_site.Countdown) };

        foreach (var step in phase.Steps) {

            // Nothing holds a solid motor down: they light as it is let go.
            if (step.Actions.Find(a => a.Do == "release") is { } release) {

                step.Actions.InsertRange(0, Sides.Append(first).Where(Solid).Select(s => new SequenceActionData { Do = "ignite", Stage = s.Id, Delay = release.Delay }));

            }

            for (var i = step.Actions.Count - 1; i >= 0; i--) {

                if (step.Actions[i] is not { Do: "ignite", Stage: null } ignite) {

                    continue;

                }

                // One ignition lights everything that stands on the pad.
                step.Actions.RemoveAt(i);
                step.Actions.InsertRange(i, Sides.Append(burning ?? first).Where(s => !Solid(s)).Select(s => new SequenceActionData { Do = "ignite", Stage = s.Id, Delay = ignite.Delay }));

            }

        }

        data.Phases.Add(phase);

    }

    // From the ground or a separation until the stage has only its reserve left.
    private void Climb(StageData stage, StageData? above, bool first) {

        var alone = above is null || stage == Inserter;
        var next = Lob ? $"{above!.Id}-coast" : alone ? $"{stage.Id}-insertion" : above == Inserter ? $"{above!.Id}-insertion" : $"{above!.Id}-climb";
        var ending = Ending(stage).Do;
        var phase = Phase(stage, first ? "ascent" : "climb", "Ascent", first ? "ascent" : "insertion", next);

        if (first) {

            phase.Engines = [Count(stage)];
            Set(phase, "endPitch", Hop ? HopPitch : tuning.EndPitch ?? phase.Get("endPitch", 27) + Lean(mission.Climb.Style));
            Set(phase, "maxG", mission.Climb.MaxLoad);
            Aim(phase);

            if (mission.Climb.MaxPressure > 0) {

                Set(phase, "maxQ", mission.Climb.MaxPressure);

            }

        } else {

            phase.Engines = [Count(stage)];
            Set(phase, "maxG", mission.Climb.MaxLoad);
            Set(phase, "inclination", mission.Steps.Exists(s => s.Do == "return") ? 0 : mission.Inclination);
            Target(phase, mission.Steps.Find(s => s.Do == "reach"));

        }

        if (first && Sides is { Count: > 0 } sides) {

            Shed(phase, stage, sides);

        }

        if (Hop) {

            phase.Next = Recover(stage, Kit(stage));
            phase.Steps.Add(new SequenceStepData { Name = "Shut down engines", When = new ConditionData { Of = "apogee", Value = mission.Steps[0].Apogee, Above = true }, Actions = [new SequenceActionData { Do = "shutdown", Stage = stage.Id }] });

            return;

        }

        if (above is null || alone) {

            // One stage goes all the way: out of the air it steers for the orbit.
            phase.Steps.Add(new SequenceStepData { Name = "Steer for orbit", When = new ConditionData { Of = "altitude", Value = phase.Get("turnEnd", 65_000), Above = true } });

            return;

        }

        var kit = Kit(stage);
        var reserve = tuning.Reserve.TryGetValue(stage.Id, out var tuned) ? tuned : kit.Reserve.GetValueOrDefault(ending) * stage.DryMass / kit.Stage.DryMass;
        var home = ending is Endings.Expend or Endings.Stay ? null : Recover(stage, kit);

        Set(phase, "reserve", reserve);

        var actions = Staging(stage, above, home);

        // Otherwise the guidance knows: with its share burned, or in orbit already.
        var due = Lob ? new ConditionData { Of = "apogee", Value = mission.Steps[0].Apogee, Above = true } : null;

        phase.Steps.Add(new SequenceStepData { Name = Lob ? $"Separate {above.Name.ToLowerInvariant()}" : "Separate stage", Actions = actions, When = due });

        if (!Lob) {

            return;

        }

        // Straight up, and only so far aside that it comes down by its landing pad.
        phase.Spot = data.Phases.Find(p => p.Id == home)?.Spot;
        Set(phase, "short", phase.Get("short", 0));
        Set(phase, "apogee", mission.Steps[0].Apogee);

    }

    // What a stage does as it parts from the one above, with the phase that takes it home if it goes there.
    private List<SequenceActionData> Staging(StageData stage, StageData above, string? home) {

        var actions = StageBuilder.Copy(Kit(stage).Staging is { Count: > 0 } own ? own : Parting);

        foreach (var action in actions) {

            action.Stage = action.Stage == "upper" ? above.Id : stage.Id;

            if (action.Do == "mode" && !stage.EngineModes.Exists(m => m.Name == action.Group)) {

                action.Do = "engines";
                action.To = Fit(stage, int.Parse(action.Group!.Split(' ')[0], CultureInfo.InvariantCulture));

            }

            if (action.Do == "separate") {

                action.Phase = home;
                action.FocusLower = home is not null;

            }

        }

        return actions;

    }

    // Falls from its highest point and lands under its parachutes.
    private void Descend(StageData stage) {

        var coast = Phase(stage, "coast", "Coast", "parachute", $"{stage.Id}-drogues");
        var drogues = Phase(stage, "drogues", "Drogue parachutes", "parachute", $"{stage.Id}-mains");
        var mains = Phase(stage, "mains", "Main parachutes", "parachute");

        static SequenceStepData Throw(string name, double height, params SequenceActionData[] actions) => new() { Name = name, When = new ConditionData { Of = "height", Value = height }, Actions = [.. actions] };

        coast.Steps = [Throw("Deploy drogue parachutes", drogues.Get("height", 3_000), new SequenceActionData { Do = "deploy", Group = "drogues" })];
        drogues.Steps = [Throw("Deploy main parachutes", mains.Get("height", 1_800), new SequenceActionData { Do = "stow", Group = "drogues" }, new SequenceActionData { Do = "deploy", Group = "mains", Delay = 0.5 })];
        coast.Checkpoint = true;
        mains.Checkpoint = true;

    }

    // Where the climb is headed: over the site again for a ship that comes back to it, or as the mission asks.
    private void Aim(PhaseData phase) {

        if (mission.Steps.Exists(s => s.Do == "return")) {

            Set(phase, "returnMinutes", OnceRound);

        } else if (mission.Inclination > 0) {

            Set(phase, "inclination", mission.Inclination);

            if (_site.South) {

                Set(phase, "south", 1);

            }

        }

    }

    // Side boosters burn out first, each flying home on its own.
    private void Shed(PhaseData phase, StageData core, List<StageData> sides) {

        var kit = Kit(sides[0]);
        var ending = Ending(sides[0]).Do;
        var reserve = tuning.Reserve.TryGetValue(sides[0].Id, out var tuned) ? tuned : kit.Reserve.GetValueOrDefault(ending) * sides[0].DryMass / kit.Stage.DryMass;
        var actions = new List<SequenceActionData>();
        var wait = kit.Staging.Find(a => a.Do == "separate") is { Delay: > 0 } parting ? parting.Delay : 2;

        foreach (var side in sides) {

            var home = ending is Endings.Expend or Endings.Stay ? null : Recover(side, kit);

            actions.Add(new SequenceActionData { Do = "shutdown", Stage = side.Id });
            actions.Add(new SequenceActionData { Do = "separate", Stage = side.Id, Phase = home, Delay = wait });

        }

        // Solid motors do most of the pushing, with no core to spare them; and some cores cannot burn so low.
        var ease = !Solid(sides[0]) && core.Engines.TrueForAll(m => data.Engines.Find(e => e.Id == m.Engine)!.MinThrottle <= CoreThrottle);

        if (ease) {

            actions.Add(new SequenceActionData { Do = "throttle", Stage = core.Id, To = 1, Delay = 4 });

        }

        phase.Steps.Add(new SequenceStepData { Name = "Separate boosters", Actions = actions, When = new ConditionData { Of = "propellant", Stage = sides[0].Id, Value = reserve } });

        if (!ease) {

            return;

        }

        data.Rules.Add(new RuleData {

            Name = "Throttle down core",
            Stage = core.Id,
            Phase = phase.Id,
            When = new ConditionData { Of = "altitude", Value = CoreEase, Above = true },
            Then = [new SequenceActionData { Do = "throttle", Stage = core.Id, To = CoreThrottle }],

        });

    }

    // The way down for a stage of the first part of the flight; the id of its first phase.
    private string? Recover(StageData stage, KitData kit) {

        var ending = Ending(stage);

        if (!kit.Endings.Contains(ending.Do)) {

            problems.Add($"{stage.Name} cannot be recovered that way.");

            return null;

        }

        if (ending.Do is Endings.Pad or Endings.Ship && !stage.Parts.Exists(p => p.Foot is not null)) {

            problems.Add($"{stage.Name} needs landing legs.");

        }

        var tower = kit.Endings.Contains(Endings.Tower);
        var back = ending.Do is Endings.Tower or Endings.Pad || tower;
        var spot = ending.Do switch {

            Endings.Pad => _pads.Count > 0 ? _pads.Dequeue() : null,
            Endings.Ship => Station(stage, false),
            Endings.Sea when !tower => Station(stage, true),
            _ => null,

        };

        if (ending.Do == Endings.Pad && spot is null) {

            problems.Add($"{_site.Name} has no free landing pad for {stage.Name}.");

        }

        if (ending.Do == Endings.Tower && !_site.Tower) {

            problems.Add($"{_site.Name} has no tower to catch {stage.Name}.");

        }

        var decide = ending.Do == Endings.Sea ? tower ? "never" : "always" : ending.Decide;
        var legs = new List<PhaseData>();

        // What goes straight up needs no turning back.
        if (back && !Lob) {

            legs.Add(Phase(stage, "boostback", "Boostback", "boostback"));
            Set(legs[^1], "onwards", _site.Downrange ? 1 : 0);

        }

        if (kit.Flight.ContainsKey("entry")) {

            legs.Add(Phase(stage, "coast", "Coast", "descent"));
            legs.Add(Phase(stage, "entry", "Entry burn", "brake"));

            // Coming straight back it is slower, and brakes to less.
            if (back && !_site.Downrange) {

                Set(legs[^1], "until", legs[^1].Get("untilBack", legs[^1].Get("until", 800)));

            }

        }

        legs.Add(Phase(stage, "descent", "Descent", "descent"));
        legs.Add(Phase(stage, "landing", "Landing", "landing"));
        FitLanding(stage, legs[^1]);

        for (var i = 0; i < legs.Count; i++) {

            legs[i].Next = i < legs.Count - 1 ? legs[i + 1].Id : null;
            legs[i].Spot = spot;
            legs[i].Decide = decide;
            legs[i].Checkpoint = i == 0 || i == legs.Count - 1;

        }

        // Fins out for the way down, and legs just before the end of it.
        var descent = legs.Find(l => l.Program == "descent")!;

        Cue(stage, descent, "Deploy grid fins", "time", 0, true, "fins");
        Cue(stage, descent, "Open drag brakes", "altitude", descent.Get("brakesBelow", 30_000), false, "brakes");
        Cue(stage, legs[^1], "Deploy legs", "arrival", LegsBefore, false, "legs");

        return legs[0].Id;

    }

    private void Cue(StageData stage, PhaseData phase, string name, string of, double value, bool above, string group) {

        if (!stage.Parts.Exists(p => p.Motions.Exists(m => m.Kind == "deploy" && m.Group == group))) {

            return;

        }

        data.Rules.Add(new RuleData { Name = name, Stage = stage.Id, Phase = phase.Id, When = new ConditionData { Of = of, Value = value, Above = above }, Then = [new SequenceActionData { Do = "deploy", Group = group }] });

    }

    // The name of the place at sea where a stage comes down.
    private string Station(StageData stage, bool empty) {

        var name = $"{stage.Id}-{(empty ? "splashdown" : "ship")}";

        // Until a rehearsal has found where it falls the ship waits far out along the way.
        var ship = tuning.Ships.TryGetValue(stage.Id, out var known) ? known : new ShipData { LatitudeDeg = 28.5, LongitudeDeg = -74 };

        data.Ships.Add(new ShipData { Name = name, LatitudeDeg = ship.LatitudeDeg, LongitudeDeg = ship.LongitudeDeg, HeadingDeg = ship.HeadingDeg, Empty = empty, Deck = Kit(stage).Ship ?? new DeckData() });

        return name;

    }

    // Brakes no harder than its engines can, and no softer than they have to.
    private void FitLanding(StageData stage, PhaseData landing) {

        var brakes = new double[Math.Max(landing.Engines.Count, 1)];
        var mass = stage.DryMass * 1.08;

        for (var i = 0; i < brakes.Length; i++) {

            var count = landing.Engines.Count > 0 ? landing.Engines[landing.Engines.Count - 1 - i] : 1;
            var engine = data.Engines.Find(e => e.Id == stage.Engines[0].Engine)!;
            var full = count * new EngineDefinition(engine).ThrustAt(EngineDefinition.SeaLevelPressure) / mass;
            var least = full * engine.MinThrottle - EngineDefinition.StandardGravity;
            var most = full - EngineDefinition.StandardGravity;

            if (most < 2) {

                problems.Add($"{stage.Name}'s engines are too weak to land it.");

            }

            brakes[i] = Math.Clamp(landing.Get("brake", i, 8), Math.Max(least * 1.15, 0.5), Math.Max(most * 0.75, 0.6));

        }

        Set(landing, "brake", brakes);
        Set(landing, "propellant", landing.Get("propellant", 0) * stage.DryMass / Kit(stage).Stage.DryMass);

    }

    // Level at the low point of an orbit, or at the high point of a hop that does not get round.
    private static void Target(PhaseData phase, OrbitStepDesign? step) {

        if (step is null) {

            return;

        }

        // One that cuts off on its way up needs no low point outside the air.
        var hop = step.Perigee < OrbitStepDesign.Atmosphere && phase.Get("cutoff", 0) <= 0;

        Set(phase, "altitude", hop ? step.Apogee : step.Perigee);
        Set(phase, "other", hop ? step.Perigee : Math.Max(step.Apogee, step.Perigee));

    }

    // Everything the last stage does, from its first burn on.
    private void Orbit() {

        var stage = Top;
        var kit = Kit(stage);
        var last = (PhaseData?)null;

        _flying = Top;
        var (low, high) = (0.0, 0.0);

        void Follow(PhaseData phase) {

            if (last is not null) {

                last.Next = phase.Id;

            }

            last = phase;

        }

        foreach (var step in mission.Steps) {

            switch (step.Do) {

                case not null when Swing(step, Follow) || Top.Wing is not null && Glide(step, Follow) || Ferry(step, Follow):
                    break;

                case "reach":
                    var inserter = Inserter;
                    var insertion = Phase(inserter, "insertion", "Orbit insertion", "insertion");

                    insertion.Engines = [Count(inserter)];
                    Set(insertion, "maxG", mission.Climb.MaxLoad);
                    Set(insertion, "inclination", mission.Steps.Exists(s => s.Do == "return") ? 0 : mission.Inclination);
                    Target(insertion, step);
                    insertion.Steps = [new SequenceStepData { Name = inserter == stage ? "SECO" : "MECO", Actions = [new SequenceActionData { Do = "shutdown", Stage = inserter.Id }] }];

                    if (inserter != stage) {

                        insertion.Steps.Add(new SequenceStepData { Name = "Separate stage", After = Kit(inserter).Flight["insertion"].Get("partAfter", 10), Actions = Staging(inserter, stage, null) });

                    }

                    Follow(insertion);
                    (low, high) = (step.Perigee, step.Apogee);
                    break;

                case "coast":
                    var coast = Phase(_flying, "coast", "Coast", "coast");

                    Set(coast, "seconds", step.Minutes * 60);
                    Follow(coast);
                    break;

                case "change":
                case "dispose":
                    var away = step.Do == "dispose";

                    // What never got round comes down by itself.
                    if (away && low < OrbitStepDesign.Atmosphere) {

                        break;

                    }

                    low = Math.Min(step.Perigee, step.Apogee);

                    // A high point that stays is not worth a burn for what the last one was off by.
                    var kept = away || step.At == "apogee" && step.Apogee == high;
                    var burn = Phase(_flying, "burn", away ? "Deorbit burn" : "Orbit change", "transfer");

                    burn.Engines = burn.Engines.Count > 0 ? burn.Engines : [Count(_flying)];
                    Set(burn, "lead", burn.Get("lead", TurnSeconds));
                    Set(burn, "perigee", away ? BurnUp : step.Perigee);
                    Set(burn, "apogee", kept ? 0 : step.Apogee);
                    Set(burn, "at", step.At switch { "now" => 1, "perigee" => 2, "apogee" => 3, "equator" => 4, _ => 0 });
                    high = step.Apogee;
                    Follow(burn);
                    break;

                case "release":
                    var release = Phase(stage, "release", "Payload release", "coast");

                    Set(release, "seconds", 20);
                    release.Checkpoint = true;
                    release.Steps = [new SequenceStepData { Name = "Release payload", Actions = [new SequenceActionData { Do = "jettison", Group = "fairing" }, new SequenceActionData { Do = "jettison", Group = "payload", Delay = 1 }] }];
                    Follow(release);
                    break;

                case "return":
                    Return(stage, kit, Follow);
                    break;

                case "moon" or "extract" or "correct" or "capture" or "land" or "home" or "splashdown":
                    Travel(step, Follow);
                    break;

                case "open" or "deploy" or "dock" or "undock" or "runway" or "descend":
                    problems.Add($"{design.Name} cannot fly {mission.Name}.");
                    break;

                default:
                    throw new InvalidDataException($"{mission.Id}: unknown step '{step.Do}'.");

            }

        }

        if (mission.Steps.FirstOrDefault()?.Do != "reach") {

            problems.Add("The mission has no orbit.");

        }

    }

    // Down out of orbit to the tower, or to the water beside it.
    private void Return(StageData stage, KitData kit, Action<PhaseData> follow) {

        var ending = mission.Ending(stage.Id);

        if (!kit.Endings.Contains(Endings.Tower)) {

            problems.Add($"{stage.Name} cannot return from orbit.");

            return;

        }

        if (!_site.Tower) {

            problems.Add($"{_site.Name} has no tower to catch {stage.Name}.");

        }

        var decide = ending.Do == Endings.Tower ? ending.Decide : "never";

        follow(Phase(stage, "orbit", "Deorbit", "orbit"));
        follow(Phase(stage, "deorbit", "Deorbit", "deorbit"));
        follow(Phase(stage, "entry", "Entry", "entry"));

        data.Phases[^1].Checkpoint = true;
        data.Phases[^1].Decide = decide;
        data.Phases[^3].Checkpoint = true;

        var landing = Phase(stage, "landing", "Landing", "landing");

        landing.Checkpoint = true;
        landing.Decide = decide;
        FitLanding(stage, landing);
        follow(landing);

    }

    private void AddRules() {

        foreach (var stage in data.Stages) {

            foreach (var cue in StageBuilder.Copy(Kit(stage).Cues)) {

                // Times off another rocket's flight mean nothing to this one's engines.
                if (design.Own && cue.Then.Exists(a => a.Do != "jettison")) {

                    continue;

                }

                cue.Stage = stage.Id;
                cue.Phase = cue.Phase is { } leg ? $"{stage.Id}-{leg}" : null;
                cue.When.Stage ??= cue.When.Of is "propellant" or "engines" ? stage.Id : null;

                foreach (var action in cue.Then) {

                    action.Stage ??= stage.Id;

                }

                data.Rules.Add(cue);

            }

        }

        if (Top.Parts.Exists(p => p.Jettison == "fairing")) {

            data.Rules.Add(new RuleData {

                Name = "Open fairing",
                Stage = Top.Id,
                When = new ConditionData { Of = "altitude", Value = mission.Climb.FairingAltitude, Above = true },
                Then = [new SequenceActionData { Do = "jettison", Group = "fairing" }],

            });

        }

        foreach (var rule in mission.Rules) {

            var stage = data.Stages.Find(s => s.Id == rule.Stage) ?? Top;
            var value = rule.When switch {

                "propellant" => rule.Value / 100 * stage.Tanks.Where(t => !t.Reserve && !t.Bottle).Sum(t => t.Mass),
                _ => rule.Value,

            };

            data.Rules.Add(new RuleData {

                Name = Say(rule),
                Stage = stage.Id,
                When = new ConditionData { Of = rule.When, Stage = rule.When is "propellant" or "engines" ? stage.Id : null, Value = value, Above = rule.Above },
                Then = [rule.Then switch {

                    "throttle" => new SequenceActionData { Do = "throttle", Stage = stage.Id, To = rule.Amount / 100 },
                    "engines" => new SequenceActionData { Do = "engines", Stage = stage.Id, To = rule.Amount },
                    "fairing" or "payload" => new SequenceActionData { Do = "jettison", Group = rule.Then },
                    "legs" or "fins" => new SequenceActionData { Do = "deploy", Group = rule.Then },
                    "separate" => new SequenceActionData { Do = "step" },
                    "next" or "manual" => new SequenceActionData { Do = rule.Then },
                    _ => throw new InvalidDataException($"{mission.Id}: a rule asks for '{rule.Then}'."),

                }],

            });

        }

    }

    // What a rule does, in a word or two for the flight's log.
    private static string Say(RuleDesign rule) => rule.Then switch {

        "throttle" => string.Create(CultureInfo.InvariantCulture, $"Set throttle to {rule.Amount:F0}%"),
        "engines" => string.Create(CultureInfo.InvariantCulture, $"Set engines to {rule.Amount:F0}"),
        "fairing" => "Open fairing",
        "payload" => "Release payload",
        "legs" => "Deploy legs",
        "fins" => "Deploy grid fins",
        "separate" => "Separate stage",
        "next" => "Go to next step",
        _ => "Turn autopilot off",

    };

}
