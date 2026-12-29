using Brutal.Numerics;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Core.Orbits;
using FullThrust.Core.Space;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Flight;

// How one vessel's flight ended: `Miss` is metres off the middle of where it was to land, `Speed` how fast it came down, and `Spent` whether nothing more was asked of it.
public readonly record struct FlightRecord(int Vessel, int Stage, string Name, VesselFate Fate, double Time, string Reason, double Miss, double Speed, bool Spent);

// A payload let go, and the orbit it was left in.
public readonly record struct Delivery(int Vessel, string Name, int Body, OrbitalElements Orbit, double Time);

// How flights end: in the tower's arms, on the water, or in pieces.
public sealed partial class FlightSimulation {

    // The window a stage must be in as it settles on the arms.
    public const double CatchRadius = 3;
    public const double CatchDrift = 1.5;
    public const double CatchDescent = 3;
    public const double CatchTilt = 5 * Math.PI / 180;

    // Height over whatever is beneath that counts as having taken off, and below which contact is looked for.
    private const double FlownHeight = 15;
    private const double ContactHeight = 500;

    private const double UprightTilt = 15 * Math.PI / 180;

    // Metres per second lost in one step that engines and air never take off.
    private const double KnockSpeed = 5;

    // Metres from the tower's middle to that of a hull that leans against it or its arms.
    private const double TowerReach = 40;

    // Seconds a caught stage hangs before it is set down, and to come to rest in the arms.
    private const double HangSeconds = 6;
    private const double SettleSeconds = 1.5;

    // Seconds legs take up a landing in.
    private const double FeetSeconds = 0.4;

    // A stage left standing in the water topples from this lean at this rate, and is gone after a while.
    private const double ToppleLean = 0.035;
    private const double ToppleRate = 0.45;
    private const double AfloatSeconds = 30;

    private readonly List<FlightRecord> _records = [];
    private readonly List<Delivery> _deliveries = [];

    public IReadOnlyList<FlightRecord> Records => _records;

    public IReadOnlyList<Delivery> Deliveries => _deliveries;

    // A payload is on its own from here.
    private void Deliver(Vessel payload, string name) {

        FlightDynamics.UpdateEnvironment(payload, _system, Time);
        _deliveries.Add(new Delivery(payload.Id, name, payload.Environment.Body, Orbit(payload), Time));
        Note($"{name} released.");

    }

    private void Recover(double time, double deltaTime) {

        for (var i = _vessels.Count - 1; i >= 0; i--) {

            var vessel = _vessels[i];

            if (vessel.Situation == VesselSituation.Flying && !vessel.IsDebris) {

                Meet(vessel, time);

            } else if (vessel.IsDebris && Heating.Failure(vessel) is { } burned) {

                Lose(vessel, burned, time);

            } else if (vessel.Fate == VesselFate.Splashed) {

                Float(vessel, time);

            } else if (vessel.Settling) {

                Settle(vessel, deltaTime);

            }

        }

        for (var i = _vessels.Count - 1; i >= 0; i--) {

            if (i < _vessels.Count && _vessels[i].Situation is VesselSituation.Held or VesselSituation.Flying && !_vessels[i].IsDebris) {

                Reap(_vessels[i], time);

            }

        }

        MoveWrecks(time, deltaTime);

        for (var p = 0; p < _pads.Count; p++) {

            WorkArms(p, time, deltaTime);
            WaterCatch(p, time);

        }

    }

    // What the vessel met in the step just taken: the arms, the tower, the ground or the sea.
    private void Meet(Vessel vessel, double time) {

        if (vessel.Flown && FlightDynamics.Stress(vessel) is { } broken) {

            Lose(vessel, broken, time);

            return;

        }

        var environment = vessel.Environment;

        vessel.Guide.HasOffset = false;

        if (environment.GroundAltitude > ContactHeight) {

            vessel.Flown = true;

            return;

        }

        var body = _system[environment.Body];
        var up = double3.Normalize(vessel.CenterOfMass - _system.StateAt(body.Index, time).Position);
        var axis = vessel.Rotation * double3.UnitY;
        var tilt = Math.Acos(Math.Clamp(double3.Dot(axis, up), -1, 1));
        var stage = vessel.Vehicle.Stages[vessel.LowestStage];
        var pad = PadAt(body.Index, _system.WorldToBodyFixed(body.Index, vessel.CenterOfMass, time));

        if (vessel.Flown && pad is not null && Grab(vessel, pad, tilt, time)) {

            return;

        }

        if (Rolls(vessel, up, time)) {

            return;

        }

        var deck = pad ?? DeckAt(body.Index, _system.WorldToBodyFixed(body.Index, vessel.CenterOfMass, time));

        if (deck is LandingDeck && deck == Target(vessel)) {

            vessel.Guide.Offset = deck.Offset(vessel, _system, time);
            vessel.Guide.HasOffset = true;

        }

        var bottom = vessel.Sole;
        var top = vessel.Vehicle.Stages[vessel.HighestStage].Top;
        var wide = vessel.FeetDown > 0 ? stage.Stance : stage.Radius;
        var lowest = double.MaxValue;
        var wet = false;

        foreach (var end in (ReadOnlySpan<double>)[bottom, top]) {

            var point = _system.WorldToBodyFixed(body.Index, vessel.Position + vessel.Rotation * (stage.Axis + new double3(0, end, 0)), time);
            var ground = body.GroundHeight(point);
            var surface = deck?.SurfaceBelow(deck.ToPad(point)) is { } level ? Math.Max(level + deck.Center.Length() - body.Radius, ground) : ground;
            var height = point.Length() - body.Radius - surface - (end == bottom ? wide : stage.Radius) * Math.Sin(tilt);

            if (height < lowest) {

                lowest = height;
                wet = surface <= ground && ground - body.SurfaceHeight(point) > 0.5;

            }

        }

        if (lowest > FlownHeight) {

            vessel.Flown = true;

        }

        if (!vessel.Flown) {

            return;

        }

        // Whatever took this much speed off in one step was solid.
        var frame = _system.StateAt(body.Index, time);
        var after = vessel.Velocity - frame.Velocity - double3.Cross(body.AngularVelocity, vessel.CenterOfMass - frame.Position);

        // Legs crushed and a tank leaking, but on its feet for now.
        var rough = Failures.Rate != FailureRate.Off && !wet && lowest < 2 && tilt <= UprightTilt && (vessel.FeetDown > 0 || stage.Data.Limits.Stands) && !Parachutes.Hanging(vessel) && environment.AirSpeed > stage.Data.Limits.Touchdown && environment.AirSpeed < stage.Data.Limits.Touchdown * RoughLanding;

        // One that hangs from its parachutes meets the ground at what speed they leave it, and may be built for that.
        if (!rough && (environment.AirVelocity + environment.Wind - after).Length() > (Parachutes.Hanging(vessel) ? Math.Max(stage.Data.Limits.Touchdown, KnockSpeed) : KnockSpeed)) {

            Lose(vessel, wet ? "hit the water" : lowest > FlownHeight ? Struck(vessel, pad, time) : "crashed", time);

            return;

        }

        if (pad is not null) {

            var clear = stage.Radius * 2;

            // Down the hull, short of the end that is allowed to touch.
            for (var y = stage.Base + clear; y < top; y += clear) {

                if (pad.Strikes(pad.ToPad(_system.WorldToBodyFixed(body.Index, vessel.Position + vessel.Rotation * (stage.Axis + new double3(0, y, 0)), time)), stage.Radius)) {

                    Lose(vessel, Struck(vessel, pad, time), time);

                    return;

                }

            }

        }

        if (lowest > 0.1) {

            return;

        }

        var limits = stage.Data.Limits;

        // The speed it came down at, before the contact took any off.
        if (!rough && (environment.AirSpeed > (wet ? limits.Splashdown : limits.Touchdown) || tilt > UprightTilt)) {

            Lose(vessel, wet ? "hit the water" : "crashed", time);

            return;

        }

        var legs = !wet && vessel.FeetDown > 0;

        if (!wet && !legs && !limits.Stands || legs && GuideMath.Horizontal(environment.AirVelocity, up).Length() > limits.Slide) {

            Lose(vessel, "tipped over", time);

            return;

        }

        Anchor(vessel, time);

        // With a stay in its plan it only stops here for a while.
        var stays = legs && vessel.Phase?.Next is { } next && vessel.Vehicle.Data.Phases.Exists(p => p.Id == next && p.Program == "surface");

        if (legs) {

            // Both feet flat: upright over the spot between them.
            var rest = vessel.AnchorPosition + vessel.AnchorRotation * (stage.Axis + new double3(0, bottom, 0));
            var upright = doubleQuat.Normalize(SpaceMath.FromTo(vessel.AnchorRotation * double3.UnitY, double3.Normalize(rest)) * vessel.AnchorRotation);

            vessel.Settling = true;
            vessel.RestRotation = upright;
            vessel.RestPosition = rest - double3.Normalize(rest) * (lowest + wide * Math.Sin(tilt)) - upright * (stage.Axis + new double3(0, bottom, 0));

        }

        if (stays) {

            vessel.Controls.Throttle = 0;
            Array.Fill(vessel.StageLit, false);
            Note($"{vessel.Name} landed.");
            EnterPhase(vessel, vessel.Phase!.Next, time);

            return;

        }

        End(vessel, wet ? VesselFate.Splashed : VesselFate.Landed, wet ? "splashed down" : rough ? "landed hard" : "landed", time);

        if (rough) {

            vessel.RestRotation = doubleQuat.Normalize(vessel.RestRotation * doubleQuat.CreateFromAxisAngle(double3.Normalize(new double3(1, 0, 0.6)), Failures.Roll(0.02, 0.09)));
            Ignite(vessel, vessel.LowestStage, 0.2, 0);
            Doom(vessel, vessel.LowestStage, Failures.Roll(30, 480), "landed hard and blew up on its legs");

        }

    }

    // What of a pad a vessel has run into: the tower, or whatever stands lower down around it.
    private string Struck(Vessel vessel, LaunchPad? pad, double time) {

        if (pad?.Data.Catch is not { } tower) {

            return "hit the tower";

        }

        var place = pad.ToPad(_system.WorldToBodyFixed(pad.Body, vessel.CenterOfMass, time));
        var (x, z) = (place.X - tower.Hinge[0], place.Z - tower.Hinge[2]);

        return x * x + z * z < TowerReach * TowerReach ? "hit the tower" : "hit the pad";

    }

    // Whether the vessel has come to rest in the arms, or been broken by them.
    private bool Grab(Vessel vessel, LaunchPad pad, double tilt, double time) {

        var stage = vessel.Vehicle.Stages[vessel.LowestStage];

        if (stage.Data.Catch is null || vessel.LowestStage != vessel.HighestStage || pad.Data.Catch is not { } tower) {

            return false;

        }

        ref var state = ref vessel.Guide;
        var before = state.Offset.Y;
        var offset = pad.Offset(vessel, _system, time);
        var body = _system[pad.Body];
        var velocity = doubleQuat.Conjugate(doubleQuat.Normalize(body.RotationAt(time) * pad.Frame)) * vessel.Environment.AirVelocity;
        var off = Math.Sqrt(offset.X * offset.X + offset.Z * offset.Z);
        var drift = Math.Sqrt(velocity.X * velocity.X + velocity.Z * velocity.Z);

        state.Offset = offset;
        state.HasOffset = true;

        if (before <= 0 || offset.Y > 0 || before - offset.Y > 50 || !pad.ArmsClosed || off > tower.Reach) {

            return false;

        }

        if (off > CatchRadius || drift > CatchDrift || -velocity.Y > CatchDescent || tilt > CatchTilt) {

            Lose(vessel, "struck the arms", time);

            return true;

        }

        vessel.Catcher = _pads.IndexOf(pad);
        vessel.HangOffset = offset;
        Anchor(vessel, time);
        End(vessel, VesselFate.Caught, "caught", time);

        return true;

    }

    // Rocks a stage that has just landed onto all of its feet.
    private static void Settle(Vessel vessel, double deltaTime) {

        var share = 1 - Math.Exp(-deltaTime / FeetSeconds);

        vessel.AnchorPosition += (vessel.RestPosition - vessel.AnchorPosition) * share;
        vessel.AnchorRotation = doubleQuat.Normalize(doubleQuat.Slerp(vessel.AnchorRotation, vessel.RestRotation, share));
        vessel.Settling = (vessel.RestPosition - vessel.AnchorPosition).Length() > 1e-3;

    }

    // Holds the vessel where it is over the ground from here on.
    private void Anchor(Vessel vessel, double time) {

        var body = _system[vessel.Environment.Body];

        vessel.Situation = VesselSituation.Held;
        vessel.AnchorBody = body.Index;
        vessel.AnchorPosition = _system.WorldToBodyFixed(body.Index, vessel.Position, time);
        vessel.AnchorRotation = doubleQuat.Normalize(doubleQuat.Conjugate(body.RotationAt(time)) * vessel.Rotation);

        if (vessel.Body >= 0) {

            _bodies.Destroy(vessel.Body);
            vessel.Body = -1;

        }

    }

    private void End(Vessel vessel, VesselFate fate, string reason, double time) {

        vessel.Fate = fate;
        vessel.FateTime = time;
        vessel.Controls.Throttle = 0;
        vessel.Controls.Input = double3.Zero;
        FinishPad(vessel);
        vessel.Venting = false;
        Array.Fill(vessel.StageLit, false);
        Record(vessel, fate, reason, time);

    }

    private void Lose(Vessel vessel, string reason, double time) {

        Explode(vessel, time);
        vessel.Fate = VesselFate.Lost;
        FinishPad(vessel);
        Record(vessel, VesselFate.Lost, reason, time);

        if (Guest(vessel) is { } guest) {

            Lose(guest, reason, time);

        }

        Remove(vessel);

    }

    // A vessel whose flight is over takes its plans with it, but its pad still does what they had left for it, or water would run on for good.
    private void FinishPad(Vessel vessel) {

        foreach (var (_, action) in vessel.Pending.OrderBy(p => p.Time)) {

            if (action.Do == "pad") {

                Run(vessel, action);

            }

        }

        vessel.Pending.Clear();

    }

    private void Record(Vessel vessel, VesselFate fate, string reason, double time) {

        var offset = vessel.Guide.Offset;
        var miss = vessel.Guide.HasOffset ? Math.Sqrt(offset.X * offset.X + offset.Z * offset.Z) : 0;

        for (var s = 0; s < vessel.Stages.Length; s++) {

            if (vessel.Stages[s]) {

                Enter(new FlightRecord(vessel.Id, s, vessel.Vehicle.Stages[s].Data.Name, fate, time, reason, miss, vessel.Environment.AirSpeed, vessel.Spent));

            }

        }

        Note($"{vessel.Name} {reason}.");

    }

    // One that had come down in one piece after all is only counted once.
    private void Enter(FlightRecord record) {

        var at = _records.FindIndex(r => r.Vessel == record.Vessel && r.Stage == record.Stage);

        if (at >= 0) {

            _records[at] = record;

            return;

        }

        _records.Add(record);

    }

    // Falls over, floats for a while, and is gone.
    private void Float(Vessel vessel, double time) {

        var since = time - vessel.FateTime;
        var lean = Math.Min(ToppleLean * Math.Cosh(ToppleRate * since), Math.PI / 2);
        var before = Math.Min(ToppleLean * Math.Cosh(ToppleRate * Math.Max(since - (time - Time), 0)), Math.PI / 2);
        var up = double3.Normalize(vessel.AnchorPosition);
        var axis = double3.Normalize(double3.Cross(up, vessel.AnchorRotation * double3.UnitZ));

        vessel.AnchorRotation = doubleQuat.Normalize(doubleQuat.CreateFromAxisAngle(axis, lean - before) * vessel.AnchorRotation);

        var ends = vessel.Vehicle.Stages[Math.Max(vessel.LowestStage, 0)].Data.Termination;

        // Its own charges open it once it is down out at sea, and whatever slaps down on its side with fuel left goes up.
        if (ends?.Afloat is { } wait && since > wait || ends is { Topples: true } && lean >= Math.PI / 2 && before < Math.PI / 2) {

            Note($"{vessel.Name} {(ends.Topples ? "blew up as it fell over" : "was opened by its termination system")}.");

            if (!ends.Topples) {

                Blow(vessel, BlastKind.Charge, vessel.Mass.CenterOfMass, 0, Fuel.Plain, vessel.Vehicle.Stages[vessel.LowestStage].Radius * 1.6, time);

            }

            Explode(vessel, time);
            Remove(vessel);

            return;

        }

        if (since > AfloatSeconds) {

            Remove(vessel);

        }

    }

    // Opens and closes the tower's arms round whatever comes, and works a caught stage down onto the mount.
    private void WorkArms(int index, double time, double deltaTime) {

        var pad = _pads[index];

        if (pad.Data.Catch is not { } tower) {

            return;

        }

        var close = pad.Channel(tower.Close);
        var lower = pad.Channel(tower.Lower);
        Vessel? hanging = null;
        Vessel? coming = null;

        foreach (var vessel in _vessels) {

            hanging = vessel.Catcher == index ? vessel : hanging;
            coming = Target(vessel) == pad && vessel.Fate == VesselFate.Flying && vessel.Guide.Choice == CatchChoice.Catch && vessel.Phase?.Program is "landing" or "entry" ? vessel : coming;

        }

        if (hanging is not null) {

            Hang(hanging, pad, tower, time, deltaTime);

            return;

        }

        if (coming is not null) {

            Clear(coming, pad);

            var stage = coming.Vehicle.Stages[coming.LowestStage];
            var offset = coming.Guide.Offset;
            var near = coming.Guide.HasOffset && offset.Y < (stage.Data.Catch?.CloseBelow ?? 0) && Math.Abs(offset.X) < CatchRadius * 4 && Math.Abs(offset.Z) < CatchRadius * 2;

            var pace = near ? LaunchPad.ArmPace(pad.ArmGap(offset, stage.Radius)) : 1;

            pad.Set(lower, 0);
            pad.Set(close, near ? 1 : coming.Phase!.Program == "landing" ? tower.Waiting : 0, pace);

        } else if (_armsWorked && (pad.Target(close) > 0 || pad.Value(lower) > 0)) {

            // The arms let go before they rise, or they would lift the stage off the mount again.
            pad.Set(close, 0);

            if (pad.ArmsOpen) {

                pad.Set(lower, 0);

            }

        }

        _armsWorked |= coming is not null;

    }

    private void Hang(Vessel vessel, LaunchPad pad, TowerCatchData tower, double time, double deltaTime) {

        var data = vessel.Vehicle.Stages[vessel.LowestStage].Data;
        var catcher = data.Catch!;
        var lower = pad.Channel(tower.Lower);
        var turn = doubleQuat.Normalize(pad.Frame * doubleQuat.CreateFromAxisAngle(double3.UnitY, catcher.YawDeg * Math.PI / 180));
        var settle = 1 - Math.Exp(-deltaTime / SettleSeconds);
        var foot = catcher.Height + vessel.Vehicle.Stages[vessel.LowestStage].Base;

        vessel.AnchorRotation = doubleQuat.Normalize(doubleQuat.Slerp(vessel.AnchorRotation, turn, settle));

        // The arms finish closing round it and hold it between them.
        var play = Math.Max(pad.ArmClearance - vessel.Vehicle.Stages[vessel.LowestStage].Radius, 0);
        var hang = vessel.HangOffset;

        vessel.HangOffset = new double3(hang.X, hang.Y * (1 - settle), hang.Z + (Math.Clamp(hang.Z, -play, play) - hang.Z) * settle);

        if (catcher.SetDown && time - vessel.FateTime > HangSeconds) {

            var share = Unease((tower.Rail - pad.Data.Height - foot) / tower.Travel);

            pad.Set(lower, share);

            // Eased over the mount's middle on the way down.
            vessel.HangOffset *= Math.Exp(-deltaTime / 10);

            if (Math.Abs(pad.Value(lower) - share) < 1e-9) {

                vessel.Catcher = -1;
                vessel.SetDown = true;
                vessel.AnchorPosition = pad.Mount;
                vessel.AnchorRotation = turn;

                return;

            }

        }

        vessel.AnchorPosition = pad.FromPad(new double3(vessel.HangOffset.X, pad.RailHeight - foot + vessel.HangOffset.Y, vessel.HangOffset.Z));

    }

    // A stage left on the mount is taken away before the next one arrives.
    private void Clear(Vessel coming, LaunchPad pad) {

        for (var i = _vessels.Count - 1; i >= 0; i--) {

            if (_vessels[i] != coming && _vessels[i].SetDown && _pads[_vessels[i].HomePad] == pad) {

                Remove(_vessels[i]);

            }

        }

    }

    // The channel value whose eased travel is `share`.
    private static double Unease(double share) => 0.5 - Math.Sin(Math.Asin(1 - 2 * Math.Clamp(share, 0, 1)) / 3);

}
