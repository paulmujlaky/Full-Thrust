using System.Text.Json.Serialization;
using System.Collections.Concurrent;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Orbits;
using FullThrust.Core.Physics;
using FullThrust.Core.Simulation;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// How a stage's flight ended, with the propellant it had left and how far from the pad, in kilograms and metres.
public sealed record StageReport(string Stage, string Name, VesselFate Fate, string Reason, double Left, double Range, bool Spent = true);

// What came of flying a mission through once.
public sealed class Rehearsal {

    public List<StageReport> Stages { get; } = [];

    public List<Delivery> Deliveries { get; } = [];

    // The orbit the last stage reached, and the propellant it had left then; null while it has not.
    public OrbitalElements? Orbit { get; set; }

    // Radians that orbit leans from the equator.
    public double Inclination { get; set; }

    // Where that was along the world's axes, and when, and what pushes it from there on.
    [JsonIgnore]
    public StateVector World { get; set; }

    public double Since { get; set; }

    [JsonIgnore]
    public Push Push { get; set; }

    public double Left { get; set; }

    // What it still had at the very end.
    public double Rest { get; set; }

    // Metres it got up to before any orbit.
    public double Height { get; set; }

    // Highest load in gravities, and highest air pressure in pascals.
    public double Load { get; set; }

    public double Pressure { get; set; }

    public double Duration { get; set; }

    // The part of the plan a flight to the Moon came to an end in too soon, or null if it brought its crew home.
    public string? Stuck { get; set; }

    // Where stages come down that aim for the sea, by their id.
    public Dictionary<string, ShipData> Ships { get; } = [];

    // Of those, the ones for whom that is dry land.
    public HashSet<string> Aground { get; } = [];

}

// The mission as planned: the vehicle to fly, how its rehearsal went, and what is wrong with it.
public sealed record MissionPlan(VehicleData Data, MissionTuning Tuning, Rehearsal Rehearsal, IReadOnlyList<string> Problems) {

    public bool Ready => Problems.Count == 0;

}

// Flies a mission over and over beside the game until its numbers fit: how steep to climb, what to keep for the way home, and where the drone ship waits.
public sealed class MissionPlanner(CelestialSystem system, DesignLibrary library) {

    // Seconds a tick; landings need the finer ones the game itself takes.
    private const double Step = 0.04;
    private const double FineTick = 0.02;

    // Metres over the ground at which something under parachutes is about to land.
    private const double Touch = 60;

    // Share of the height a flight that only goes up is to reach that will do.
    private const double HighEnough = 0.97;

    // Metres of water a drone ship needs under it.
    private const double Draught = 5;

    // Metres beyond which vessels do not touch one another any more.
    private const double Reach = 2_000;

    // Seconds passed over at once where nothing happens.
    private const double Leap = 60;

    // Before anything is to happen the last hour is gone through like that; all before it is passed over in one go.
    private const double Lull = 3_600;

    // Degrees the climb's end is tried at either side of the last best, first and last.
    private const double WideStep = 6;
    private const double FineStep = 1.5;
    private const double SaferStep = 3;

    // Degrees it may end up shallower or steeper than the kit's own: a flat climb pays until the boosters burn up on their way back.
    private const double Shallowest = 9;
    private const double Steepest = 15;

    // Flights spent on what each stage keeps for its landing.
    private const int Trims = 5;

    // Share of its dry mass a stage should have left in propellant once down, and how far off that will do.
    private const double Spare = 0.07;
    private const double Close = 0.03;

    // Of the whole work, what finding the climb and the landings makes up; the last flight is the rest.
    private const double ClimbShare = 0.4;
    private const double TrimShare = 0.4;

    // Longest flights worth following, in seconds, and how much of one to the Moon there is at most that cannot be passed over at once.
    private const double Longest = 3 * 86_400;
    private const double LongestAway = 30 * 86_400;
    private const double Attended = 12 * 3_600;

    // Seconds before something is to happen that passing over ends.
    private const double Heed = 20;

    // How much of a mission a flight is for; what the rest of it needs is left out.
    private enum Extent {

        // Up to its first orbit, without anything that has parted from it.
        Climb,

        // Until the boosters are down, one of the side boosters standing for all.
        Boosters,

        Whole,

    }

    // Flights it may have under way at once.
    public int Threads { get; init; } = Environment.ProcessorCount;

    public MissionPlan Plan(VehicleDesign design, MissionDesign mission, MissionTuning? start = null, IProgress<double>? progress = null, CancellationToken cancel = default) {

        var tuning = start ?? new MissionTuning();
        var made = VehicleCompiler.Compile(design, mission, library, tuning);

        if (made.Problems.Count > 0) {

            return new MissionPlan(made.Data, tuning, new Rehearsal(), made.Problems);

        }

        var fresh = start is null;

        if (mission.Lunar && tuning.Start is null) {

            tuning.Start = LaunchWindow.Find(system, mission, library.Site(mission.Site));
            made = VehicleCompiler.Compile(design, mission, library, tuning);

        }
        var style = MissionCompiler.Lean(mission.Climb.Style);
        var usual = made.Data.Phases.Find(p => p.Program == "ascent")!.Get("endPitch", 27);
        var orbits = made.Data.Phases.Exists(p => p.Program == "insertion");
        var pitch = fresh && orbits && !made.Data.Phases.Exists(p => p.Settings.ContainsKey("pitchSpeeds")) ? Climb(design, mission, tuning, usual - style, progress, cancel) + style : usual;

        // The climb itself turns the orbit a little, so liftoff is set right by the one it flew.
        if (fresh && tuning.Start is { } begin) {

            tuning.EndPitch = pitch;

            var up = Fly(design, VehicleCompiler.Compile(design, mission, library, tuning).Data, Extent.Climb, false, cancel);

            tuning.Start = begin + (up.Orbit is null ? 0 : made.Data.Phases.Find(p => p.Program == "to-moon") is { } leaving ? LaunchWindow.Later(system.Copy(), leaving, up.World, up.Since, up.Push) : LaunchWindow.Later(system, mission, double3.Normalize(double3.Cross(up.World.Position, up.World.Velocity)), up.Since));

        }

        Rehearsal last;

        while (true) {

            if (fresh) {

                tuning.EndPitch = pitch;
                Trim(design, mission, tuning, progress, cancel);
                made = VehicleCompiler.Compile(design, mission, library, tuning);

            }

            last = Fly(design, made.Data, Extent.Whole, fresh, cancel, progress);

            // The flattest climb is no good if a booster cannot come back from it. How the spacecraft fares has nothing to do with that.
            if (!fresh || pitch >= usual || !last.Stages.Exists(r => !IsCraft(design, r.Stage) && Missed(made.Data, mission, r))) {

                break;

            }

            pitch = Math.Min(pitch + SaferStep, usual);

        }

        // The ships wait where this last flight wanted them.
        if (last.Ships.Count > 0) {

            foreach (var (stage, ship) in last.Ships) {

                tuning.Ships[stage] = ship;

            }

            made = VehicleCompiler.Compile(design, mission, library, tuning);

        }

        progress?.Report(1);

        return new MissionPlan(made.Data, tuning, last, Judge(made.Data, design, mission, last));

    }

    // The angle to end the climb at that leaves the last stage the most propellant.
    private double Climb(VehicleDesign design, MissionDesign mission, MissionTuning tuning, double usual, IProgress<double>? progress, CancellationToken cancel) {

        var best = usual;
        var least = best - Shallowest;
        var most = best + Steepest;
        var scores = new ConcurrentDictionary<double, double>();

        void Try(params double[] pitches) {

            Parallel.ForEach(pitches.Where(p => !scores.ContainsKey(p)), new ParallelOptions { MaxDegreeOfParallelism = Threads }, pitch => {

                if (pitch < least || pitch > most) {

                    scores[pitch] = double.NegativeInfinity;

                    return;

                }

                var trial = new MissionTuning { Start = tuning.Start, EndPitch = pitch, Reserve = tuning.Reserve, Ships = tuning.Ships };
                var flown = Fly(design, VehicleCompiler.Compile(design, mission, library, trial).Data, Extent.Climb, false, cancel);

                // One too low to go round is worse the lower it is.
                scores[pitch] = flown.Orbit is null ? double.NegativeInfinity : flown.Left - Short(mission, flown);
                progress?.Report(ClimbShare * (1 - Math.Pow(0.85, scores.Count)));

            });

        }

        for (var step = WideStep; step >= FineStep; step /= 2) {

            while (true) {

                Try(best, best - step, best + step);

                var better = scores[best - step] > scores[best + step] ? best - step : best + step;

                if (scores[better] <= scores[best]) {

                    break;

                }

                best = better;

            }

        }

        return best;

    }

    // Metres that the low point of the orbit it reached lies too deep, if it was to get round at all.
    private double Short(MissionDesign mission, Rehearsal flown) => mission.Steps.Find(s => s.Do == "reach") is { Suborbital: false } && flown.Orbit is { } orbit ? Math.Max(system.Root.Radius + OrbitStepDesign.Atmosphere - orbit.Periapsis, 0) : 0;

    // What each stage that comes back has to keep, and where the ships wait for it.
    private void Trim(VehicleDesign design, MissionDesign mission, MissionTuning tuning, IProgress<double>? progress, CancellationToken cancel) {

        // The most a stage has crashed with, and the least it has landed with.
        var crashed = new Dictionary<string, double>();
        var landed = new Dictionary<string, double>();

        for (var flight = 0; flight < Trims; flight++) {

            var data = VehicleCompiler.Compile(design, mission, library, tuning).Data;

            // Nothing comes back.
            if (!data.Stages.Exists(s => Reserve(data, s.Id) is not null)) {

                return;

            }

            var flown = Fly(design, data, Extent.Boosters, true, cancel);
            var settled = true;

            progress?.Report(ClimbShare + TrimShare * (flight + 1) / Trims);

            foreach (var (stage, ship) in flown.Ships) {

                tuning.Ships[stage] = ship;

            }

            foreach (var report in flown.Stages) {

                if (Reserve(data, report.Stage) is not { } reserve || data.Stages.Find(s => s.Id == report.Stage) is not { } stage) {

                    continue;

                }

                var over = report.Left - stage.DryMass * Spare;
                var down = report.Fate is VesselFate.Landed or VesselFate.Caught or VesselFate.Splashed;

                if (down && Math.Abs(over) < stage.DryMass * Close) {

                    continue;

                }

                settled = false;

                // One that is lost with its tanks far from empty came down too heavy, not too dry.
                var dry = !down && over < stage.DryMass * Close;

                if (down) {

                    landed[report.Stage] = reserve;

                } else if (dry) {

                    crashed[report.Stage] = reserve;

                }

                var wanted = dry ? reserve * 1.2 : reserve - over;

                if (crashed.TryGetValue(report.Stage, out var least) && landed.TryGetValue(report.Stage, out var most) && (wanted <= least || dry)) {

                    wanted = (least + most) / 2;

                }

                foreach (var twin in data.Stages.Where(s => Twins(s, stage))) {

                    tuning.Reserve[twin.Id] = Math.Round(wanted / 100) * 100;

                }

            }

            if (settled) {

                return;

            }

        }

    }

    // Side boosters go together.
    private static bool Twins(StageData a, StageData b) => a == b || a.Axis[0] * a.Axis[0] + a.Axis[1] * a.Axis[1] > 0 && b.Axis[0] * b.Axis[0] + b.Axis[1] * b.Axis[1] > 0;

    // What a stage keeps as it stages, if it comes back at all.
    private static double? Reserve(VehicleData data, string stage) {

        foreach (var phase in data.Phases) {

            foreach (var step in phase.Steps) {

                if (step.Actions.Find(a => a.Do == "separate" && a.Stage == stage && a.Phase is not null) is { } parting) {

                    // Under parachutes it needs nothing to land with.
                    if (data.Phases.Find(p => p.Id == parting.Phase)?.Program == "parachute") {

                        return null;

                    }

                    return step.When switch {

                        { Of: "propellant" } level => level.Value,
                        null => phase.Get("reserve", 0),
                        _ => null,

                    };

                }

            }

        }

        return null;

    }

    // Flies a mission through once, or the part of it asked for, sending the ships to where they are needed if `moor`.
    private Rehearsal Fly(VehicleDesign design, VehicleData data, Extent extent, bool moor, CancellationToken cancel, IProgress<double>? progress = null) {

        using var bodies = new FreeRigidBodyWorld();

        var vehicle = VehicleDefinition.Build(data);
        var start = data.Start ?? 0;
        var crew = Array.FindLastIndex(vehicle.Stages, s => s.Data.Abroad is null);
        var winged = vehicle.Stages[crew].Data.Wing is not null;
        var away = data.Homeward || winged;
        var attended = 0.0;

        var own = system.Copy();
        var simulation = new FlightSimulation(own, bodies) { Autopilot = true };
        var pad = simulation.Pads.FirstOrDefault(p => p.Name == vehicle.Data.Site) ?? simulation.Pads[0];
        var vessel = simulation.Spawn(vehicle, pad.Body, pad.Mount, pad.Frame, start);
        var top = Array.FindLastIndex(vehicle.Stages, s => s.Data.Abroad is null && !IsCraft(design, s.Data.Id));
        var result = new Rehearsal();
        var phases = new Dictionary<int, int>();
        var tanks = new Dictionary<int, double>();
        var seen = 0;

        simulation.Engage(vessel, true);

        while (simulation.Time - start < (away ? LongestAway : Longest) && simulation.Vessels.Any(v => v.Fate == VesselFate.Flying && !v.IsDebris)) {

            cancel.ThrowIfCancellationRequested();

            var before = simulation.Time;

            var step = simulation.Vessels.Any(v => v.Fate == VesselFate.Flying && (v.Phase?.Program == "landing" || v.Phase?.Program == "parachute" && v.Environment.GroundAltitude < Touch)) ? FineTick : Step;

            if (away && Idle(simulation) && result.Orbit is not null) {

                simulation.Coast(simulation.WarpLimit - Heed);

            } else {

                simulation.FlyTo(simulation.Time + (Idle(simulation) ? Wait(simulation, vessel) : step * 0.5), step);
                attended += away ? simulation.Time - before : 0;

            }

            if (simulation.Time <= before) {

                break;

            }

            Thin(simulation, vessel, extent, top, away && result.Orbit is not null);

            result.Height = Math.Max(result.Height, result.Orbit is null ? vessel.Environment.Altitude : 0);
            result.Load = Math.Max(result.Load, vessel.Stages[top] && result.Orbit is null ? vessel.Load / EngineDefinition.StandardGravity : 0);
            result.Pressure = Math.Max(result.Pressure, vessel.Situation == VesselSituation.Flying && result.Orbit is null ? vessel.Environment.DynamicPressure : 0);

            foreach (var flying in simulation.Vessels) {

                if (flying.IsDebris) {

                    continue;

                }

                if (simulation.CanChoose(flying) && simulation.Checks(flying).All) {

                    simulation.Choose(flying, CatchChoice.Catch);

                }

                tanks[flying.Id] = flying.ActiveStage < 0 ? 0 : flying.Propellant(flying.ActiveStage);

                if (phases.TryGetValue(flying.Id, out var phase) && phase == flying.Guide.Phase) {

                    continue;

                }

                phases[flying.Id] = flying.Guide.Phase;

                if (flying == vessel) {

                    progress?.Report(1 - (1 - ClimbShare - TrimShare) * (1 - Math.Max(flying.Guide.Phase, 0) / (double)vehicle.Data.Phases.Count));

                }

                // Its ship goes to where it is falling now, before it starts to steer for it.
                if (moor && flying.Phase is { Program: "brake", Spot: { } spot } && simulation.Target(flying) is LandingDeck { Kind: not DeckKind.Pad } && flying.Guide.HasImpact) {

                    Moor(simulation, own[flying.Environment.Body], flying, spot, result);

                }

                if (flying == vessel && result.Orbit is null && phase >= 0 && Reached(vehicle, phase, flying, top)) {

                    var body = own[flying.Environment.Body];
                    var state = new StateVector(flying.CenterOfMass, flying.Velocity);

                    result.Orbit = OrbitalElements.FromState(state, body.GravitationalParameter);
                    result.Inclination = state.Inclination(body.AngularVelocity);
                    result.World = state;
                    result.Since = simulation.Time;
                    result.Push = Full(flying, top);
                    result.Left = flying.Propellant(top);

                    if (extent == Extent.Climb) {

                        return result;

                    }

                }

            }

            for (; seen < simulation.Records.Count; seen++) {

                var record = simulation.Records[seen];
                var stage = vehicle.Stages[record.Stage].Data;
                var place = simulation.Vessels.FirstOrDefault(v => v.Id == record.Vessel);
                var range = place is null ? 0 : Range(own, pad, place, simulation.Time);

                result.Stages.Add(new StageReport(stage.Id, stage.Name, record.Fate, record.Reason, tanks.GetValueOrDefault(record.Vessel), range, record.Spent));

            }

            // The crew is down, or part of its craft is lost, or nothing comes of waiting any longer.
            if (away && (result.Stages.Exists(r => r.Stage == vehicle.Stages[crew].Data.Id || IsCraft(design, r.Stage) && r is { Fate: VesselFate.Lost, Spent: false }) || attended > Attended)) {

                break;

            }

            // Out of propellant with somewhere still to go, it only falls from here on.
            if (vessel.Phase?.Program is "insertion" or "transfer" or "to-moon" or "capture" or "home" && vessel.LowestStage >= top && Array.TrueForAll(vehicle.Stages[vessel.LowestStage].Engines, e => vessel.Engines[e].Starved || !vessel.EngineOn[e])) {

                break;

            }

            // Nothing left to do for the one that stays up.
            if (vessel.Fate == VesselFate.Flying && vessel.Spent && !simulation.Vessels.Any(v => v != vessel && v.Fate == VesselFate.Flying && !v.IsDebris && v.Phase is not null)) {

                break;

            }

        }

        result.Rest = vessel.Stages[top] ? vessel.Propellant(top) : 0;
        result.Deliveries.AddRange(simulation.Deliveries);
        result.Duration = simulation.Time - start;

        if ((data.Homeward || data.Phases.Exists(p => p.Program == "glide-landing")) && !result.Stages.Exists(r => r.Stage == vehicle.Stages[crew].Data.Id && r.Fate is VesselFate.Landed or VesselFate.Splashed)) {

            result.Stuck = vessel.Phase?.Name ?? vehicle.Data.Phases[phases.GetValueOrDefault(vessel.Id)].Name;

        }

        return result;

    }

    private static Push Full(Vessel vessel, int stage) {

        var (thrust, flow) = (0.0, 0.0);

        foreach (var e in vessel.Vehicle.Stages[stage].Engines) {

            var engine = vessel.Vehicle.Engines[e].Engine;

            thrust += engine.ThrustAt(0) * vessel.StageThrottle[stage];
            flow += engine.MassFlow * vessel.StageThrottle[stage];

        }

        return new Push(thrust, flow, vessel.Mass.Mass);

    }

    // Whether a stage belongs to the spacecraft rather than to its launcher.
    private bool IsCraft(VehicleDesign design, string stage) => design.Stages.Find(s => s.Id == stage) is { } found && MissionChoices.IsCraft(found, library);

    // Whether every vessel only falls through empty space for a while.
    private static bool Idle(FlightSimulation simulation) => simulation.Allows(TimeWarpMode.Rails, 100, out _) && double.IsFinite(simulation.WarpLimit) && simulation.WarpLimit - simulation.Time > Leap * 1.5;

    // How far to pass over, with the vessel the mission is about waiting for something.
    private static double Wait(FlightSimulation simulation, Vessel vessel) => simulation.Vessels.All(v => v == vessel || v.IsDebris || v.Fate != VesselFate.Flying) ? Math.Max(simulation.WarpLimit - simulation.Time - Lull, Leap) : Leap;

    // Whether nothing else is close enough to feel a vessel's engines.
    private static bool Alone(FlightSimulation simulation, Vessel vessel) => simulation.Vessels.All(v => v == vessel || v.IsDebris || (v.Position - vessel.Position).Length() > Reach);

    // Leaves out what this flight is not about.
    private static void Thin(FlightSimulation simulation, Vessel vessel, Extent extent, int top, bool away) {

        for (var i = simulation.Vessels.Count - 1; i >= 0; i--) {

            var other = simulation.Vessels[i];

            var idle = other.IsDebris
                || extent == Extent.Climb && other != vessel
                || extent == Extent.Boosters && (other.LowestStage >= top || other.LowestStage > 0 && other.Vehicle.Stages[other.LowestStage].Side) && Alone(simulation, other)
                || away && other != vessel && other.Spent && other.Situation is VesselSituation.Flying or VesselSituation.Rails && Alone(simulation, other);

            if (idle) {

                simulation.Remove(other);

            }

        }

    }

    // Whether the last stage has just come out of the burn that takes it to its first orbit.
    private static bool Reached(VehicleDefinition vehicle, int before, Vessel vessel, int top) => vehicle.Data.Phases[before].Program == "insertion" && vessel.LowestStage == top && vessel.Phase?.Program != "insertion";

    private static void Moor(FlightSimulation simulation, CelestialBody body, Vessel vessel, string spot, Rehearsal result) {

        var stage = vessel.Vehicle.Stages[vessel.LowestStage].Data.Id;
        var place = double3.Normalize(vessel.Guide.Impact);
        var old = vessel.Vehicle.Data.Ships.Find(s => s.Name == spot)!;

        var ship = new ShipData {

            Name = spot,
            LatitudeDeg = Math.Asin(place.Y) * 180 / Math.PI,
            LongitudeDeg = Math.Atan2(-place.Z, place.X) * 180 / Math.PI,
            HeadingDeg = old.HeadingDeg,
            Empty = old.Empty,
            Deck = old.Deck,

        };

        simulation.Moor(vessel.Environment.Body, ship);
        result.Ships[stage] = ship;

        if (body.GroundHeight(vessel.Guide.Impact) - body.SurfaceHeight(vessel.Guide.Impact) < Draught) {

            result.Aground.Add(stage);

        } else {

            result.Aground.Remove(stage);

        }

    }

    // Metres over the ground from the pad.
    private static double Range(CelestialSystem system, LaunchPad pad, Vessel vessel, double time) {

        var here = double3.Normalize(system.WorldToBodyFixed(pad.Body, vessel.Position, time));

        return Math.Acos(Math.Clamp(double3.Dot(here, double3.Normalize(pad.Center)), -1, 1)) * pad.Center.Length();

    }

    // Whether a stage that was to come back did not.
    private static bool Missed(VehicleData data, MissionDesign mission, StageReport report) {

        var ending = data.Stages.Find(s => s.Id == report.Stage) is { } stage ? mission.Ending(stage.Axis[0] != 0 || stage.Axis[1] != 0 ? "side" : stage.Id).Do : Endings.Expend;

        return ending is not (Endings.Expend or Endings.Stay) && report.Fate == VesselFate.Lost;

    }

    // What a pilot ought to know before flying it.
    private List<string> Judge(VehicleData data, VehicleDesign design, MissionDesign mission, Rehearsal flown) {

        var problems = new List<string>();

        if ((flown.Orbit is null || Short(mission, flown) > 0) && data.Phases.Exists(p => p.Program == "insertion")) {

            problems.Add("The vehicle does not reach orbit.");

        }

        if (mission.Suborbital && flown.Height < mission.Steps[0].Apogee * HighEnough) {

            problems.Add($"The vehicle only reaches {flown.Height / 1000:F0} km.");

        }

        foreach (var stage in flown.Aground) {

            problems.Add($"{data.Stages.Find(s => s.Id == stage)!.Name} falls on land.");

        }

        if (mission.Steps.Exists(s => s.Do is "release" or "deploy") && flown.Deliveries.Count == 0) {

            problems.Add("The payload does not reach its orbit.");

        }

        // What is never let go of comes back down with the last stage.
        var kept = library.Kit(design.Stages[^1].Kit).Bay is not null || mission.Steps.Exists(s => s.Do == "release") ? 0 : design.Cargo?.Mass ?? 0;

        foreach (var report in flown.Stages) {

            if (Missed(data, mission, report)) {

                problems.Add(kept > 0 && report.Stage == data.Stages[^1].Id ? $"{report.Name} will not re-enter nominally with {kept / 1000:0.0} t still aboard." : $"{report.Name} {report.Reason}.");

            }

        }

        // Of a craft of more than one stage the last says it all.
        if (flown.Stages.FindLast(r => r is { Spent: false, Fate: VesselFate.Lost } && (IsCraft(design, r.Stage) || data.Stages.Find(s => s.Id == r.Stage)?.Wing is not null)) is { } lost && !Missed(data, mission, lost)) {

            problems.Add($"{lost.Name} {lost.Reason}.");

        }

        // Without an orbit, or with something lost, it is clear enough why.
        if (flown.Stuck is { } stuck && problems.Count == 0) {

            problems.Add($"The mission ends early, during {stuck.ToLowerInvariant()}.");

        }

        return problems;

    }

}
