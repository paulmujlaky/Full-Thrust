using Brutal.Numerics;
using FullThrust.Core.Simulation;
using FullThrust.Core.Space;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Core.Orbits;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

// What a tower catch needs before anyone should commit to it.
public readonly record struct CatchChecks(bool Propellant, bool Engines, bool Tower, bool Path) {

    public bool All => Propellant && Engines && Tower && Path;

}

// The flight plan: which phase each vessel is in, what its guidance advises, and who follows the advice.
public sealed partial class FlightSimulation {

    private static readonly Dictionary<string, GuideProgram> Programs = new() {

        ["hold"] = new HoldProgram(),
        ["ascent"] = new AscentProgram(),
        ["insertion"] = new InsertionProgram(),
        ["boostback"] = new BoostbackProgram(),
        ["descent"] = new DescentProgram(),
        ["landing"] = new LandingProgram(),
        ["orbit"] = new OrbitProgram(),
        ["deorbit"] = new DeorbitProgram(),
        ["entry"] = new EntryProgram(),
        ["brake"] = new BrakeProgram(),
        ["coast"] = new CoastProgram(),
        ["transfer"] = new TransferProgram(),
        ["parachute"] = new ParachuteProgram(),
        ["to-moon"] = new ToMoonProgram(),
        ["correction"] = new CorrectionProgram(),
        ["capture"] = new CaptureProgram(),
        ["dock"] = new DockProgram(),
        ["await"] = new AwaitProgram(),
        ["rendezvous"] = new RendezvousProgram(),
        ["lower"] = new LowerProgram(),
        ["moon-landing"] = new MoonLandingProgram(),
        ["home"] = new HomeProgram(),
        ["home-correction"] = new HomeCorrectionProgram(),
        ["reentry"] = new ReentryProgram(),
        ["high-orbit"] = new HighOrbitProgram(),
        ["free-return"] = new FreeReturnProgram(),
        ["to-flyby"] = new ToFlybyProgram(),
        ["flyby-correction"] = new FlybyCorrectionProgram(),
        ["flyby"] = new FlybyProgram(),
        ["flyby-out"] = new FlybyOutProgram(),
        ["distant"] = new DistantProgram(),
        ["depart"] = new DepartProgram(),
        ["flyby-home"] = new FlybyHomeProgram(),
        ["surface"] = new SurfaceProgram(),
        ["moon-rise"] = new MoonRiseProgram(),
        ["station"] = new StationProgram(),
        ["attend"] = new AttendProgram(),
        ["chase"] = new ChaseProgram(),
        ["match"] = new MatchProgram(),
        ["approach"] = new ApproachProgram(),
        ["leave"] = new LeaveProgram(),
        ["runway-orbit"] = new RunwayOrbitProgram(),
        ["runway-deorbit"] = new RunwayDeorbitProgram(),
        ["glide-entry"] = new GlideEntryProgram(),
        ["glide-energy"] = new GlideEnergyProgram(),
        ["glide-landing"] = new GlideLandingProgram(),
        ["abort-return"] = new AbortReturnProgram(),
        ["abort-across"] = new AbortAcrossProgram(),
        ["abort-adrift"] = new AbortAdriftProgram(),
        ["abort-recovery"] = new AbortRecoveryProgram(),

    };

    // Metres per second, on the low side, for what a burn still to come will use.
    private const double ReturnExhaust = 3200;

    private readonly GuideContext _guide = new();

    // Whether vessels out of focus fly themselves.
    public bool Autopilot { get; set; }

    // Metres a second squared the pilot's hand asks of the thrusters.
    private const double HandPush = 0.06;

    // Whether long sums are done beside the game, which then goes on without a hitch.
    public bool Background { get => _guide.Background; set => _guide.Background = value; }

    public EngineFailures Failures { get; } = new(1);

    // The pad a vessel left from, and may be caught at.
    public LaunchPad? HomePad(Vessel vessel) => vessel.HomePad >= 0 ? _pads[vessel.HomePad] : null;

    // Where a vessel is to land.
    public LandingSpot? Target(Vessel vessel) => vessel.Spot >= 0 && vessel.Spot < _spots.Count ? _spots[vessel.Spot] : HomePad(vessel);

    private void Follow(Vessel vessel, double time, double deltaTime) {

        if (!vessel.IsDebris) {

            Mind(vessel);
            Watch(vessel, time);

        }

        ref var state = ref vessel.Guide;

        if (vessel.Wild || vessel.Phase is not { } phase || vessel.Fate != VesselFate.Flying) {

            return;

        }

        var alone = Autopilot && vessel != Focus;

        state.Engaged |= alone;

        if (alone) {

            vessel.Controls.Input = Brutal.Numerics.double3.Zero;

        }

        if (!Programs.TryGetValue(phase.Program, out var program)) {

            throw new InvalidDataException($"{vessel.Vehicle.Id}: phase '{phase.Id}' asks for an unknown program '{phase.Program}'.");

        }

        // The last step of a phase ends it, once what it set going has run.
        if (phase.Steps.Count > 0 && state.Step >= phase.Steps.Count) {

            if (vessel.Pending.TrueForAll(p => p.Action.Do == "pad")) {

                EnterPhase(vessel, phase.Next, time);

                if (vessel.Phase is not { } next) {

                    return;

                }

                phase = next;
                program = Programs[phase.Program];

            }

        }

        if (phase.Mode is { } mode && !state.EngineOverride) {

            vessel.AskMode(vessel.ActiveStage, mode);

        }

        Choose(vessel, phase, alone);
        state.Away = state.Aborted || state.Choice == CatchChoice.Divert || state.Choice == CatchChoice.Open && phase.Get("offshore", 0) > 0;
        _guide.Guest = Guest(vessel);
        _guide.Set(vessel, phase, _system, HomePad(vessel), Target(vessel), Mate(vessel, phase), time, deltaTime);

        state.Loose = false;
        state.Fixed = false;
        state.Until = 0;
        state.Shove = Brutal.Numerics.double3.Zero;

        var aborted = state.Aborted;
        var done = program.Update(_guide, ref state);

        if (state.Aborted && !aborted) {

            Note($"{vessel.Name} aborts the catch.");

        }

        var stage = _guide.Stage;

        state.Ready = state.Step < phase.Steps.Count && vessel.Pending.Count == 0 && (phase.Steps[state.Step].When is { } when ? Holds(vessel, when) : program.Ready(_guide, state));

        if (!state.EngineOverride) {

            vessel.AskEngines(stage, state.Engines);

        }

        vessel.Loose = state.Engaged && (state.Loose || state.Done);
        vessel.Shove = state.Engaged && state.Shove != Brutal.Numerics.double3.Zero ? Brutal.Numerics.doubleQuat.Conjugate(vessel.Rotation) * state.Shove : state.Engaged ? Brutal.Numerics.double3.Zero : vessel.Controls.Translate * HandPush;

        if (state.Fixed && state.Engaged) {

            Point(vessel, state.Attitude, deltaTime);

        }

        if (state.Contact && _guide.Mate is { } mate) {

            Dock(vessel, mate, phase);

            return;

        }

        if (!state.Engaged) {

            vessel.TurnLimit = 0;
            vessel.Stiffness = 0;

        } else {

            vessel.Swing = state.Fixed ? Brutal.Numerics.double3.Zero : state.Spin;

            if (state.HasAttitude) {

                // Programs speak of the way it is pushed; a lopsided craft holds its nose off that.
                vessel.SasTarget = phase.Get("line", 0) > 0 ? doubleQuat.Normalize(state.Attitude * SpaceMath.FromTo(_guide.PushLine(), double3.UnitY)) : state.Attitude;
                vessel.TurnLimit = phase.Get("turnRate", 6) * Math.PI / 180;
                vessel.Stiffness = phase.Get("grip", 0);
                vessel.Controls.Sas = true;
                vessel.Controls.Rcs = !Wings.Steers(vessel);
                vessel.Adrift = false;

            }

            vessel.Controls.Throttle = state.Throttle;

            if (state.Throttle > 0 && vessel.Situation == VesselSituation.Flying && (!vessel.StageLit[stage] || vessel.EnginesRunning(stage) == 0)) {

                SetLit(vessel, stage, true);

            }

            if (state.Ready && time - state.StepTime >= phase.Steps[state.Step].After) {

                Stage(vessel);

            }

        }

        state.Done = done && phase.Next is null;

        if (done && phase.Next is not null) {

            EnterPhase(vessel, phase.Next, time + deltaTime);

        }

    }

    // Radians a second at which a craft held by its flywheels comes round, and radians from which it is simply there.
    private const double SwingRate = 0.004;
    private const double SwingDone = 1e-4;

    // Turns a craft whose attitude its flywheels and its crew see to, with no thought for how.
    private static void Point(Vessel vessel, doubleQuat attitude, double deltaTime) {

        var turn = doubleQuat.Normalize(attitude * doubleQuat.Conjugate(vessel.Rotation));
        var angle = 2 * Math.Acos(Math.Clamp(Math.Abs(turn.W), 0, 1));
        var middle = vessel.CenterOfMass;
        var next = angle < SwingDone || deltaTime <= 0 ? attitude : doubleQuat.Slerp(vessel.Rotation, turn.W < 0 ? new doubleQuat(-attitude.X, -attitude.Y, -attitude.Z, -attitude.W) : attitude, Math.Min(SwingRate * deltaTime / angle, 1));

        vessel.Rotation = doubleQuat.Normalize(next);
        vessel.Position = middle - vessel.Rotation * vessel.Mass.CenterOfMass;
        vessel.AngularVelocity = vessel.Guide.Spin;
        vessel.SasTarget = attitude;
        vessel.StateDirty = true;

    }

    // Whether something waited for has come true for a vessel.
    private bool Holds(Vessel vessel, ConditionData condition) {

        var stage = condition.Stage is null ? Math.Max(vessel.ActiveStage, vessel.LowestStage) : vessel.Vehicle.StageIndex(condition.Stage);

        if (stage < 0 || !vessel.Stages[stage]) {

            return false;

        }

        var value = condition.Of switch {

            "propellant" => vessel.Propellant(stage),
            "altitude" => vessel.Environment.Altitude,
            "height" => vessel.Environment.GroundAltitude,
            "apogee" => Peak(vessel),
            "speed" => vessel.Environment.AirSpeed,
            "time" => Time - vessel.LiftoffTime,
            "pressure" => vessel.Environment.DynamicPressure,
            "load" => vessel.Load / EngineDefinition.StandardGravity,
            "arrival" => vessel.Guide.EventTime > Time ? vessel.Guide.EventTime - Time : double.PositiveInfinity,
            "engines" => vessel.Vehicle.Stages[stage].Engines.Count(e => vessel.Engines[e].Failed),
            _ => throw new InvalidDataException($"{vessel.Vehicle.Id}: unknown condition '{condition.Of}'."),

        };

        return condition.Above ? value > condition.Value : value <= condition.Value;

    }

    // Height its path tops out at if nothing pushes it any more.
    private double Peak(Vessel vessel) {

        var body = _system[vessel.Environment.Body];
        var frame = _system.StateAt(body.Index, Time);

        return OrbitalElements.FromState(new StateVector(vessel.CenterOfMass - frame.Position, vessel.Velocity - frame.Velocity), body.GravitationalParameter).Apoapsis - body.Radius;

    }

    // Carries out the pilot's rules as they come true, once the vehicle is off the pad.
    private void Mind(Vessel vessel) {

        var rules = vessel.Vehicle.Data.Rules;

        for (var r = 0; r < rules.Count; r++) {

            if (!Minds(vessel, r) || !Holds(vessel, rules[r].When)) {

                continue;

            }

            vessel.RulesRun[r] = true;
            Note(rules[r].Name);

            foreach (var action in rules[r].Then) {

                Run(vessel, action);

            }

        }

    }

    // Whether a rule may still come true for a vessel.
    private static bool Minds(Vessel vessel, int rule) {

        var data = vessel.Vehicle.Data.Rules[rule];

        return !vessel.RulesRun[rule] && vessel.Situation is VesselSituation.Flying or VesselSituation.Rails && vessel.Fate == VesselFate.Flying && vessel.Stages[vessel.Vehicle.StageIndex(data.Stage)] && (data.Phase is not { } phase || vessel.Phase?.Id == phase);

    }

    // Unless told otherwise a stage stays clear of the tower; one flying itself goes for the arms if everything is in order.
    private void Choose(Vessel vessel, PhaseData phase, bool alone) {

        ref var state = ref vessel.Guide;
        var below = phase.Get("decideAbove", 0);

        if (below <= 0 || state.Choice != CatchChoice.Open || Target(vessel) is not { Open: true }) {

            return;

        }

        if (phase.Decide == "never") {

            state.Choice = CatchChoice.Divert;

        } else if (phase.Decide == "always" || (alone || phase.Decide == "checks") && Checks(vessel).All) {

            state.Choice = CatchChoice.Catch;

        } else if (vessel.Environment.Altitude < below && Brutal.Numerics.double3.Dot(vessel.Environment.AirVelocity, vessel.Environment.Gravity) > 0) {

            state.Choice = CatchChoice.Divert;

        }

    }

    public bool CanChoose(Vessel vessel) => vessel.Guide.Choice == CatchChoice.Open && vessel.Phase?.Get("decideAbove", 0) > 0 && Target(vessel) is { Open: true };

    // Once diverting there is no going back: the arms stay open.
    public void Choose(Vessel vessel, CatchChoice choice) {

        var landing = vessel.Phase?.Program == "landing";

        if (choice == CatchChoice.Catch && !CanChoose(vessel) || choice == CatchChoice.Divert && (landing || vessel.Phase?.Get("decideAbove", 0) is not > 0)) {

            return;

        }

        vessel.Guide.Choice = choice;
        vessel.Guide.HasImpact = false;

    }

    public CatchChecks Checks(Vessel vessel) {

        var landing = vessel.Vehicle.Data.Phases.Find(p => p.Program == "landing" && Leads(vessel, p));
        var stage = vessel.ActiveStage;

        if (landing is null || stage < 0 || Target(vessel) is not { Open: true } spot) {

            return default;

        }

        var sound = 0;

        foreach (var e in vessel.Vehicle.Stages[stage].Engines) {

            sound += vessel.Engines[e].Failed || !vessel.Vehicle.Engines[e].Gimbal ? 0 : 1;

        }

        var clear = spot.Ready && !_vessels.Exists(v => v != vessel && (v.Catcher >= 0 && _spots[v.Catcher] == spot || spot is LandingDeck && v.Fate == VesselFate.Landed && Target(v) == spot));

        // On the way back the burn itself still settles the path, and takes its share of the propellant.
        var returning = vessel.Phase?.Get("offshore", 0) > 0;
        var spent = returning ? vessel.Mass.Mass * vessel.Guide.ToGo / ReturnExhaust : 0;
        var miss = Math.Sqrt(vessel.Guide.MissAlong * vessel.Guide.MissAlong + vessel.Guide.MissAcross * vessel.Guide.MissAcross);

        return new CatchChecks(vessel.Propellant(stage) - spent >= landing.Get("propellant", 0), sound >= (landing.Get("mostLost", 0) is > 0 and var lost ? landing.Engines[0] - lost : landing.Engines[^1] + (landing.Engines.Count > 1 ? 1 : 0)), clear, returning || vessel.Guide.HasImpact && miss < landing.Get("reach", 3000));

    }

    // Whether a phase lies ahead of the one the vessel is in.
    private static bool Leads(Vessel vessel, PhaseData phase) {

        var phases = vessel.Vehicle.Data.Phases;
        var at = vessel.Guide.Phase;

        for (var i = 0; i < phases.Count && at >= 0; i++) {

            if (phases[at] == phase) {

                return true;

            }

            at = vessel.Vehicle.PhaseIndex(phases[at].Next);

        }

        return false;

    }

    private void EnterPhase(Vessel vessel, string? id, double time) {

        var old = vessel.Guide;
        var index = vessel.Vehicle.PhaseIndex(id);

        vessel.Guide = new GuideState {

            Phase = index,
            PhaseStart = time,
            StepTime = time,

            Engaged = old.Engaged,
            Choice = old.Choice,

            Impact = old.Impact,
            ImpactTime = old.ImpactTime,
            HasImpact = old.HasImpact,
            Shape = old.Shape,
            MissAlong = old.MissAlong,
            MissAcross = old.MissAcross,

            EventTime = old.EventTime,
            Arrive = old.Arrive,
            Mark = old.Mark,
            Far = old.Far,
            PlaneNormal = old.PlaneNormal,
            Offset = old.Offset,
            HasOffset = old.HasOffset,

            Glide = old.Glide,

            Abort = old.Abort,
            Lost = old.Lost,
            LostAt = old.LostAt,
            LostSeen = old.LostSeen,

        };

        if (index < 0) {

            return;

        }

        var phase = vessel.Vehicle.Data.Phases[index];

        if (phase.Spot is { } spot) {

            vessel.Spot = _spots.FindIndex(s => s.Name == spot);

            if (vessel.Spot < 0) {

                throw new InvalidDataException($"{vessel.Vehicle.Id}: phase '{phase.Id}' makes for an unknown landing site '{spot}'.");

            }

        }

        if (old.Abort != Guidance.AbortMode.None && phase.Program == "glide-entry" && phase.Spot is null) {

            PickEnd(vessel);

        }

        if (old.Choice == CatchChoice.Open && old.Phase >= 0 && vessel.Vehicle.Data.Phases[old.Phase].Get("offshore", 0) > 0 && phase.Get("offshore", 0) <= 0) {

            vessel.Guide.Choice = CatchChoice.Divert;

        }

        if (phase.Checkpoint) {

            _checkpointsDue.Add((vessel, phase.Name));

        }

    }

    // Flies on by itself to a moment, coasting where nothing needs simulating, and returns the time it reached.
    public double FlyTo(double until, double step) {

        const double Margin = 20;

        while (Time < until && _vessels.Exists(v => v.Fate == VesselFate.Flying && !v.IsDebris)) {

            var limit = WarpLimit;

            if (double.IsFinite(limit) && limit - Time > Margin * 1.5 && until - Time > Margin) {

                Coast(Math.Min(Time + Margin / 2, Math.Min(limit - Margin, until)));

                continue;

            }

            Step(step, Time + step);

        }

        return Time;

    }

    // Hands the controls to the assist, or takes them back.
    public void Engage(Vessel vessel, bool engaged) {

        if (vessel.Phase is null || vessel.Guide.Engaged == engaged) {

            return;

        }

        if (engaged && vessel.Winged && vessel.Gliding && vessel.Environment.GroundAltitude < Wings.LowestAssist) {

            Note($"{vessel.Name} is too low for the assist.");

            return;

        }

        vessel.Guide.Engaged = engaged;
        vessel.Guide.EngineOverride &= !engaged;
        vessel.TurnLimit = 0;
        vessel.Stiffness = 0;
        vessel.Loose = false;

        if (!engaged) {

            vessel.SasTarget = vessel.Rotation;

        }

    }

    // The pilot's own choice of engine count, among the sets the stage has, until the next phase.
    public void StepEngines(Vessel vessel, int direction) {

        var stage = vessel.ActiveStage;

        if (stage < 0) {

            return;

        }

        var counts = vessel.Vehicle.Stages[stage].Data.EngineModes.Select(m => EngineSelector.Count(vessel.Vehicle, stage, m)).Append(vessel.Vehicle.Stages[stage].Engines.Length).Distinct().Order().ToArray();
        var next = direction > 0 ? Array.Find(counts, c => c > vessel.EngineCount[stage]) : Array.FindLast(counts, c => c < vessel.EngineCount[stage]);

        if (next > 0) {

            vessel.AskEngines(stage, next);
            vessel.Guide.EngineOverride = true;

        }

    }

    public string? NextStepName(Vessel vessel) {

        return vessel.Phase is { } phase && vessel.Guide.Step < phase.Steps.Count ? phase.Steps[vessel.Guide.Step].Name : null;

    }

    // Runs the next step of the phase.
    public bool Stage(Vessel vessel) {

        // The pad's own plumbing holds up no one still clamped to it.
        if (vessel.Pending.Exists(p => p.Action.Do != "pad" || vessel.Situation != VesselSituation.Held) || vessel.Phase is not { } phase) {

            return false;

        }

        // The last phase's final step may have just run without a tick since.
        if (phase.Steps.Count > 0 && vessel.Guide.Step >= phase.Steps.Count) {

            EnterPhase(vessel, phase.Next, Time);

            if (vessel.Phase is not { } next) {

                return false;

            }

            phase = next;

        }

        if (vessel.Guide.Step >= phase.Steps.Count) {

            return false;

        }

        var step = phase.Steps[vessel.Guide.Step];

        foreach (var action in step.Actions) {

            if (action.Do is "separate" or "jettison" && vessel.Situation == VesselSituation.Held && !vessel.Flown) {

                Note($"{step.Name}: not while clamped to the pad.");

                return false;

            }

        }

        vessel.Guide.Step++;
        vessel.Guide.StepTime = Time;
        Note(step.Name);

        foreach (var action in step.Actions) {

            if (action.Delay > 0) {

                vessel.Pending.Add((Time + action.Delay, action));

            } else {

                Run(vessel, action);

            }

        }

        return true;

    }

}
