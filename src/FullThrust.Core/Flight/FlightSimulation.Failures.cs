using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

// Things that can be made to go wrong by hand.
public enum Mishap {

    Shutdown,
    Green,
    Engine,
    Fire,
    Tank,
    Pad,
    Joint,
    Case,
    Terminate,

}

// What goes wrong with a vessel beyond an engine that stops, and what becomes of the rest of it.
public sealed partial class FlightSimulation {

    private const int MostScars = 16;

    // Seconds from a valve letting go under the engines until what it spilt goes up.
    private const double PadFuse = 1.1;

    // Most seconds of the way down before tanks that lose their pressure show it.
    private const double SlackMost = 60;

    // Seconds a jet from a solid motor's joint plays on what it is strapped to.
    private const double JointSeconds = 13;

    // Seconds range safety lets a stray fly on.
    private const double StrayLeast = 9;
    private const double StrayMost = 30;

    // Radians off its course, and for how long, before the charges go by themselves; not over this height.
    private const double AstrayTurn = 0.9;
    private const double AstraySeconds = 4;
    private const double RangeCeiling = 120_000;

    // How much faster than it is built for a stage may come down and not go up at once.
    private const double RoughLanding = 1.8;

    // Kilograms of gas and dregs still in tanks that are called empty.
    private const double Dregs = 900;

    // Pascals of air a fire needs to spread.
    private const double Breathes = 3000;

    // Share of a fireball's width in which nothing else stands it.
    private const double Reaches = 0.55;

    private readonly List<Blast> _blasts = [];
    private readonly List<Scar> _scars = [];
    private readonly Dictionary<int, string> _why = [];

    // What burst since whoever draws it last looked.
    public List<Blast> Blasts => _blasts;

    public IReadOnlyList<Scar> Scars => _scars;

    // Before its engines are worked out for this step.
    private void Suffer(Vessel vessel, double time, double deltaTime) {

        if (Failures.Update(vessel, deltaTime) is > 0 and var failed) {

            Note($"{vessel.Name} lost {(failed == 1 ? "an engine" : $"{failed} engines")}.");

            foreach (var e in Failures.Torn) {

                Shatter(vessel, e, time);

            }

        }

        if (vessel.IsDebris) {

            return;

        }

        Chance(vessel);
        ChanceBack(vessel);

        for (var s = 0; s < vessel.Stages.Length; s++) {

            if (vessel.Stages[s]) {

                Burn(vessel, s, deltaTime);

            }

        }

        Range(vessel, deltaTime);

    }

    // Each stage has its one chance to let go as the first engines light.
    private void Chance(Vessel vessel) {

        if (Failures.Rate == FailureRate.Off || vessel.Thrust <= 0) {

            return;

        }

        for (var s = 0; s < vessel.Stages.Length; s++) {

            ref var trouble = ref vessel.Troubles[s];

            if (!vessel.Stages[s] || trouble.Rolled) {

                continue;

            }

            trouble.Rolled = true;

            if (vessel.Vehicle.Stages[s].Data.Hazard is not { } hazard || trouble.Kind != Trouble.None) {

                continue;

            }

            trouble.Kind = vessel.Situation == VesselSituation.Held && !vessel.Flown && Failures.Strikes(hazard.Pad) ? Trouble.Pad
                : Failures.Strikes(hazard.Tank) ? Trouble.Tank
                : Failures.Strikes(hazard.Leak) ? Trouble.Leak
                : Failures.Strikes(hazard.Joint) ? Trouble.Joint
                : Failures.Strikes(hazard.Case) ? Trouble.Case
                : Trouble.None;
            trouble.Fuse = trouble.Kind == Trouble.Pad ? Failures.Roll(0.3, 2.2) : Failures.Roll(hazard.From, hazard.Until);

        }

    }

    // And one more on its way back.
    private void ChanceBack(Vessel vessel) {

        var s = vessel.LowestStage;

        if (s < 0 || vessel.Situation != VesselSituation.Flying || vessel.Phase?.Program is not ("boostback" or "descent" or "entry") || vessel.Troubles[s] is { Returned: true } or { Kind: not Trouble.None }) {

            return;

        }

        ref var trouble = ref vessel.Troubles[s];

        trouble.Returned = true;

        if (vessel.Vehicle.Stages[s].Data.Hazard is { } hazard && Failures.Strikes(hazard.Back)) {

            trouble.Kind = Trouble.Slack;
            trouble.Fuse = Failures.Roll(1, SlackMost);

        }

    }

    // With time left it comes down clear of the pad; too late for that, its engines starve and burn.
    private void Slacken(Vessel vessel, int stage) {

        Note($"{vessel.Name} is losing tank pressure.");
        Choose(vessel, CatchChoice.Divert);

        if (vessel.Guide.Choice != CatchChoice.Divert) {

            Ignite(vessel, stage, 0.3, Failures.Roll(0.03, 0.12));

        }

    }

    // Takes a stage's troubles and its fire one step on.
    private void Burn(Vessel vessel, int stage, double deltaTime) {

        ref var fire = ref vessel.Fires[stage];

        if (fire.Heat > 0) {

            var breath = Math.Min(vessel.Environment.Air.Pressure / Breathes, 1);

            fire.Heat = Math.Min(fire.Heat + (fire.Growth * breath - 0.12 * (1 - breath)) * deltaTime, 1);

            if (fire.Heat <= 0) {

                fire = default;

            } else if (fire.Heat >= 1 && vessel.Troubles[stage].Kind == Trouble.None) {

                Doom(vessel, stage, Failures.Roll(0.4, 3), "burned through and blew up");

            }

            foreach (var e in vessel.Vehicle.Stages[stage].Engines) {

                if (vessel.Engines[e] is { Failed: false, Level: > 0 } && fire.Growth > 0 && Failures.Roll(0, 1) < fire.Heat * 0.06 * deltaTime) {

                    EngineFailures.Fail(vessel, e);

                }

            }

        }

        ref var trouble = ref vessel.Troubles[stage];

        if (trouble.Kind == Trouble.None) {

            return;

        }

        trouble.Fuse -= deltaTime;
        trouble.Clock += trouble.Way != double3.Zero ? deltaTime : 0;

        if (trouble.Fuse > 0) {

            return;

        }

        switch (trouble.Kind) {

            case Trouble.Pad:
                Ignite(vessel, stage, 0.7, 0.3);
                Doom(vessel, stage, PadFuse * Failures.Roll(0.7, 1.3), "blew up on the pad");
                break;

            case Trouble.Leak:
                trouble.Kind = Trouble.None;
                Ignite(vessel, stage, 0.12, Failures.Roll(0.03, 0.12));
                Note($"{vessel.Name}: fire in the {vessel.Vehicle.Stages[stage].Data.Name}'s engine bay.");
                break;

            case Trouble.Slack:
                trouble.Kind = Trouble.None;
                Slacken(vessel, stage);
                break;

            case Trouble.Joint when trouble.Way == double3.Zero:
                Breach(vessel, stage);
                break;

            default:
                trouble.Fuse = 0;
                break;

        }

    }

    // Whether anything on a vessel has come to its end in this step; walked over once every vessel has moved.
    private void Reap(Vessel vessel, double time) {

        for (var s = 0; s < vessel.Stages.Length; s++) {

            var trouble = vessel.Troubles[s];

            if (!vessel.Stages[s] || trouble.Fuse > 0) {

                continue;

            }

            var name = vessel.Vehicle.Stages[s].Data.Name;

            switch (trouble.Kind) {

                case Trouble.Tank:
                    Rupture(vessel, s, $"burst a tank in the {name}", time);
                    return;

                case Trouble.Joint:
                    Rupture(vessel, s, $"was burned through by the {name}", time);
                    return;

                case Trouble.Case:
                    Rupture(vessel, s, "burst its motor case", time);
                    return;

                case Trouble.Doomed:
                    Rupture(vessel, s, _why.GetValueOrDefault(vessel.Id, "blew up"), time);
                    return;

                case Trouble.Terminated:
                    Terminate(vessel, _why.GetValueOrDefault(vessel.Id, "was destroyed by range safety"));
                    return;

            }

        }

    }

    private void Doom(Vessel vessel, int stage, double seconds, string why) {

        ref var trouble = ref vessel.Troubles[stage];

        if (trouble.Kind == Trouble.Doomed && trouble.Fuse < seconds) {

            return;

        }

        trouble.Kind = Trouble.Doomed;
        trouble.Fuse = Math.Max(seconds, 1e-3);
        _why.TryAdd(vessel.Id, why);

    }

    // Where fire comes out beside one of the engines: at the lip of the skirt, or at the root of an engine that hangs below it.
    private double3 Aft(VehicleDefinition vehicle, StageDefinition stage) {

        if (stage.Engines.Length == 0) {

            return stage.Origin;

        }

        var engine = vehicle.Engines[stage.Engines[(int)Shake(0, stage.Engines.Length - 1e-6)]].Position;
        var lowest = stage.Engines.Min(e => vehicle.Engines[e].Position.Y);

        return new double3(double.Lerp(stage.Origin.X, engine.X, 0.8), Math.Min(stage.Base, lowest), double.Lerp(stage.Origin.Z, engine.Z, 0.8));

    }

    // Fire out of the engine bay, or round the foot of a stage without engines.
    private void Ignite(Vessel vessel, int stage, double heat, double growth) {

        ref var fire = ref vessel.Fires[stage];

        if (fire.Heat <= 0) {

            fire.Place = Aft(vessel.Vehicle, vessel.Vehicle.Stages[stage]);

        }

        fire.Heat = Math.Max(fire.Heat, heat);
        fire.Growth = Math.Max(fire.Growth, growth);

    }

    // Opens a joint of a solid motor low on its case, on the side of what it is strapped to.
    private void Breach(Vessel vessel, int stage) {

        var definition = vessel.Vehicle.Stages[stage];
        var inward = double3.NormalizeOrZero(-definition.Axis);

        if (inward == double3.Zero) {

            inward = double3.UnitX;

        }

        ref var trouble = ref vessel.Troubles[stage];

        // Not straight at the tank, but past its side.
        trouble.Way = double3.Normalize(inward + double3.Cross(inward, double3.UnitY) * 0.8 - double3.UnitY * 0.35);
        trouble.Place = definition.Origin + double3.UnitY * (definition.Data.Length * 0.24) + double3.Normalize(trouble.Way * new double3(1, 0, 1)) * definition.Radius;
        trouble.Fuse = JointSeconds * Failures.Roll(0.8, 1.4);
        Note($"{vessel.Name}: a joint of the {definition.Data.Name} burns through.");

    }

    // One engine flies to pieces, and may take its neighbours or the skirt round them along.
    private void Shatter(Vessel vessel, int engine, double time) {

        var slot = vessel.Vehicle.Engines[engine];
        var stage = slot.Stage;
        var definition = vessel.Vehicle.Stages[stage];
        var size = slot.Engine.Data.ExitDiameter;

        Blow(vessel, BlastKind.Engine, vessel.EnginePoses[engine].Position, slot.Engine.MassFlow * 0.4, Fuel.Of(slot.Engine.Data.Fuel), size * 2.4, time);

        foreach (var e in definition.Engines) {

            if (e != engine && !vessel.Engines[e].Failed && (vessel.Vehicle.Engines[e].Position - slot.Position).Length() < size * 1.7 && Failures.Roll(0, 1) < 0.3) {

                EngineFailures.Fail(vessel, e);

            }

        }

        if (Failures.Roll(0, 1) < 0.55) {

            Ignite(vessel, stage, 0.25, Failures.Roll(0, 1) < 0.3 ? Failures.Roll(0.03, 0.12) : -0.03);

        }

        if (Failures.Roll(0, 1) < 0.5) {

            OpenSkirt(vessel, stage, slot.Azimuth, time);

        }

    }

    // Blows out the panel of the skirt that an azimuth looks through.
    private void OpenSkirt(Vessel vessel, int stage, double azimuth, double time) {

        var shell = HullShell.Cells(vessel.Vehicle.Stages[stage]);

        for (var c = 0; c < HullShell.Skirt && c < shell.Length; c++) {

            var into = (azimuth - shell[c].From) % (2 * Math.PI);

            if ((into < 0 ? into + 2 * Math.PI : into) < shell[c].To - shell[c].From) {

                Tear(vessel, stage, 1ul << c, 14, 20, time);
                vessel.Torn[stage] |= 1ul << c;

            }

        }

    }

    // One stage goes; what stood on it or hung on its sides is thrown free, for as long as that lasts.
    private void Rupture(Vessel vessel, int stage, string why, double time) {

        if (vessel.Situation is VesselSituation.Docked or VesselSituation.Rails || vessel.Catcher >= 0) {

            Lose(vessel, why, time);

            return;

        }

        if (vessel.Situation == VesselSituation.Held) {

            Release(vessel);
            vessel.Flown = true;

        }

        var solid = vessel.Aside(stage);
        var jet = vessel.Troubles[stage].Kind == Trouble.Joint;

        // A jet cuts what the motor hangs on; the motor itself flies on.
        if (jet && solid) {

            do {

                stage++;

            } while (stage < vessel.HighestStage && (!vessel.Stages[stage] || vessel.Aside(stage)));

        }

        for (var s = 0; s < vessel.Stages.Length; s++) {

            if (s != stage && vessel.Aside(s) && Separate(vessel, s) is { } side) {

                Loosen(side);
                side.Troubles[s] = new StageTrouble { Rolled = true, Kind = Trouble.Terminated, Fuse = Failures.Roll(StrayLeast, StrayMost) };

            }

        }

        // The core does not outlive a motor that bursts at its side.
        if (vessel.Aside(stage)) {

            if (Separate(vessel, stage) is { } motor) {

                Lose(motor, why, time);

            }

            Doom(vessel, vessel.LowestStage, Failures.Roll(0.15, 0.6), $"was torn open by the {vessel.Vehicle.Stages[stage].Data.Name}");

            return;

        }

        var lost = vessel;

        if (vessel.HighestStage > stage && Separate(vessel, stage) is { } lower) {

            Loosen(vessel);
            Drag(vessel, "was caught in the explosion");
            lost = lower;

        } else if (vessel.LowestStage < stage && Separate(vessel, stage - 1) is { } below) {

            Loosen(below);
            Drag(below, "was caught in the explosion");

            if (Focus == vessel) {

                Focus = below;

            }

        }

        Lose(lost, why, time);

    }

    // What was next to a stage that went goes too, soon after, if there is enough in it.
    private void Drag(Vessel vessel, string why) {

        var stage = vessel.LowestStage;

        if (stage >= 0 && vessel.Propellant(stage) > vessel.Vehicle.Stages[stage].Data.DryMass * 0.3) {

            Doom(vessel, stage, Failures.Roll(0.5, 2.4), why);

        }

    }

    // Nobody flies it any more.
    private static void Loosen(Vessel vessel) {

        vessel.Wild = true;
        vessel.Pending.Clear();
        vessel.Controls = new VesselControls();
        vessel.Adrift = true;
        vessel.Venting = false;
        Array.Fill(vessel.StageLit, false);
        vessel.AngularVelocity += vessel.Rotation * new double3(0.12, 0.03, -0.08);
        vessel.StateDirty = true;

    }

    // Watches for whatever flies where it should not.
    private void Range(Vessel vessel, double deltaTime) {

        if (Failures.Rate == FailureRate.Off || vessel.Wild || vessel.Winged || vessel.Situation != VesselSituation.Flying || vessel.Fate != VesselFate.Flying || vessel.Phase?.Program is not ("ascent" or "boostback") || vessel.Environment.Altitude > RangeCeiling) {

            vessel.Astray = 0;

            return;

        }

        // A stage on its way back turns right round, and only counts as lost once it spins.
        var turn = doubleQuat.Conjugate(vessel.Rotation) * vessel.SasTarget;
        var off = 2 * Math.Acos(Math.Clamp(Math.Sqrt(turn.W * turn.W + turn.Y * turn.Y), 0, 1));
        var stray = vessel.Guide.Engaged && (vessel.Phase!.Program == "ascent" ? off > AstrayTurn : vessel.AngularVelocity.Length() > 1.2);

        vessel.Astray = stray ? vessel.Astray + deltaTime : 0;

        if (vessel.Astray > AstraySeconds) {

            vessel.Troubles[vessel.LowestStage] = new StageTrouble { Rolled = true, Kind = Trouble.Terminated, Fuse = 1e-3 };
            _why.TryAdd(vessel.Id, "strayed and was destroyed by range safety");

        }

    }

    // Fires the charges along every stage of a vessel.
    public void Terminate(Vessel vessel, string why = "was destroyed by its termination system") {

        if (vessel.IsDebris || !_vessels.Contains(vessel)) {

            return;

        }

        for (var s = 0; s < vessel.Stages.Length; s++) {

            if (vessel.Stages[s]) {

                var stage = vessel.Vehicle.Stages[s];

                Blow(vessel, BlastKind.Charge, stage.Origin + double3.UnitY * (stage.Data.Length * 0.55), 0, Fuel.Plain, stage.Radius * 1.6, Time);

            }

        }

        Lose(vessel, why, Time);

    }

    // Makes something go wrong at once.
    public void Cause(Vessel vessel, Mishap mishap) {

        var stage = vessel.ActiveStage >= 0 ? vessel.ActiveStage : vessel.LowestStage;

        if (vessel.IsDebris || stage < 0) {

            return;

        }

        var engines = Array.FindAll(vessel.Vehicle.Stages[stage].Engines, e => vessel.Engines[e] is { Failed: false, Level: > 0 });
        var engine = engines.Length > 0 ? engines[(int)Shake(0, engines.Length - 1e-6)] : -1;
        var motor = Array.FindIndex(vessel.Vehicle.Stages, s => vessel.Stages[s.Index] && Array.Exists(s.Engines, e => vessel.Vehicle.Engines[e].Engine.Solid));

        switch (mishap) {

            case Mishap.Shutdown when engine >= 0:
                EngineFailures.Fail(vessel, engine);
                break;

            case Mishap.Green when engine >= 0 && vessel.Vehicle.Engines[engine].Engine.Data.Copper:
                EngineFailures.Eat(ref vessel.Engines[engine], 7, true);
                break;

            case Mishap.Engine when engine >= 0:
                vessel.Engines[engine].Bursts = true;
                EngineFailures.Fail(vessel, engine);
                Shatter(vessel, engine, Time);
                break;

            case Mishap.Fire:
                Ignite(vessel, stage, 0.2, 0.06);
                break;

            case Mishap.Tank:
                vessel.Troubles[stage] = new StageTrouble { Rolled = true, Kind = Trouble.Tank, Fuse = 1e-3 };
                break;

            case Mishap.Pad:
                vessel.Troubles[stage] = new StageTrouble { Rolled = true, Kind = Trouble.Pad, Fuse = 1e-3 };
                break;

            case Mishap.Joint when motor >= 0:
                vessel.Troubles[motor] = new StageTrouble { Rolled = true, Kind = Trouble.Joint, Fuse = 1e-3 };
                break;

            case Mishap.Case when motor >= 0:
                vessel.Troubles[motor] = new StageTrouble { Rolled = true, Kind = Trouble.Case, Fuse = 1e-3 };
                break;

            case Mishap.Terminate:
                Terminate(vessel);
                break;

        }

    }

    // All that is left of a vessel goes up, and its pieces fly.
    private void Explode(Vessel vessel, double time) {

        if (vessel.IsDebris) {

            Blow(vessel, BlastKind.Rupture, vessel.Mass.CenterOfMass, 0, Fuel.Plain, 3, time);
            Scatter(vessel, 12, 0, time);

            return;

        }

        var liquid = 0.0;
        var solid = 0.0;
        var soot = 0.0;
        var pale = 0.0;
        var burned = 0.0;

        for (var t = 0; t < vessel.Tanks.Length; t++) {

            var tank = vessel.Vehicle.Tanks[t];
            var fuel = Fuel.Of(tank.Propellant);

            if (tank.Bottle || !vessel.Stages[tank.Stage]) {

                continue;

            }

            if (tank.Propellant is "Binder" or "Perchlorate") {

                solid += vessel.Tanks[t];

                continue;

            }

            liquid += vessel.Tanks[t];

            if (tank.Propellant is not ("LOX" or "NTO")) {

                // By the heat in it: a kilogram of hydrogen counts for more than twice one of kerosene.
                var heat = vessel.Tanks[t] * (tank.Propellant == "LH2" ? 2.6 : 1) + 1e-3;

                soot += fuel.Soot * heat;
                pale += fuel.Pale * heat;
                burned += heat;

            }

        }

        var lowest = vessel.Vehicle.Stages[vessel.LowestStage];
        var kind = burned > 0 ? new Fuel(soot / burned, pale / burned, false) : Fuel.Plain;
        var least = lowest.Radius * 2.5;
        var mass = liquid + (burned > 0 ? Dregs : 0);

        if (solid > 0) {

            Blow(vessel, BlastKind.Solid, vessel.Mass.CenterOfMass, solid * 0.12, Fuel.Of("Binder"), lowest.Radius * 5, time);

        }

        if (burned > 0) {

            Blow(vessel, BlastKind.Fireball, vessel.Mass.CenterOfMass, mass, kind, Math.Max(Blast.RadiusOf(mass), least), time);

        } else if (solid <= 0) {

            Blow(vessel, BlastKind.Rupture, vessel.Mass.CenterOfMass, 0, Fuel.Plain, least, time);

        }

        var radius = Blast.RadiusOf(mass);

        Scatter(vessel, 14 + Math.Min(radius * 0.55, 95), 25 + Math.Min(radius * 0.8, 160), time);

    }

    private void Blow(Vessel vessel, BlastKind kind, double3 place, double mass, Fuel fuel, double radius, double time) {

        var body = _system[vessel.Environment.Body];
        var point = _system.WorldToBodyFixed(body.Index, vessel.Position + vessel.Rotation * place, time);
        var velocity = doubleQuat.Conjugate(body.RotationAt(time)) * vessel.Environment.AirVelocity;
        var ground = body.GroundHeight(point);
        var height = Math.Max(point.Length() - body.Radius - ground, 0);
        var wet = ground - body.SurfaceHeight(point) > 0.5;
        var blast = new Blast(kind, body.Index, point, velocity, radius, mass, fuel, height, wet, (uint)(vessel.Id * 7919 + _blasts.Count * 131 + (int)(time * 50)), time);

        _blasts.Add(blast);

        if (kind is BlastKind.Charge or BlastKind.Engine) {

            return;

        }

        Mark(blast);
        Shock(vessel, blast, time);

    }

    // Burns the ground under it.
    private void Mark(in Blast blast) {

        var reach = blast.Radius * 1.3;

        if (blast.Height > reach || blast.Radius < 4) {

            return;

        }

        if (_scars.Count >= MostScars) {

            _scars.RemoveAt(0);

        }

        var burns = blast.Mass <= 0 ? 0 : blast.Wet ? 12 : 40 + 4 * Math.Cbrt(blast.Mass);
        var up = double3.Normalize(blast.Position);

        _scars.Add(new Scar(blast.Body, blast.Position - up * blast.Height, blast.Radius, 1 - blast.Height / reach, blast.Wet, blast.Time, burns));

    }

    // Whatever else stands inside the ball goes with it.
    private void Shock(Vessel source, in Blast blast, double time) {

        if (blast.Mass <= 0) {

            return;

        }

        foreach (var other in _vessels) {

            if (other == source || other.IsDebris || other.Fate == VesselFate.Lost || other.Environment.Body != blast.Body || other.Situation is VesselSituation.Docked or VesselSituation.Rails) {

                continue;

            }

            var gap = (_system.WorldToBodyFixed(blast.Body, other.CenterOfMass, time) - blast.Position).Length() - other.Reach * 0.4;

            if (gap < blast.Radius * Reaches && !other.Wild) {

                Doom(other, other.LowestStage, Failures.Roll(0.2, 1.2), "was caught in the explosion");

            }

        }

    }

}
