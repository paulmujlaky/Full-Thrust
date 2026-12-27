using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Core.Orbits;
using FullThrust.Core.Physics;
using FullThrust.Core.Simulation;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

// Every vessel in flight. Rigid bodies live in a single-precision world that coasts with the focused vessel; this class keeps the
// double-precision truth, feeds the bodies their forces each fixed step, and takes over with conics while time is warped.
public sealed partial class FlightSimulation : IWarpConstraint {

    // Height-field patch laid under the focused vessel while it is low.
    private const int GroundSamples = 33;
    private const double GroundSpacing = 16;
    private const double GroundCeiling = 2500;
    private const double GroundRebuildDistance = 150;

    // Half of what a foot's pad is high, in metres.
    private const double FootHeight = 0.3;

    // How far a pad's grounds reach from its centre.
    private const double PadRange = 700;

    // A vessel this far under the ground has crashed where no patch was laid.
    private const double LostDepth = -30;

    // Past this from the focus the rigid-body world's single precision tells, so a vessel is moved in doubles instead.
    private const double BodyRange = 2500;

    private const double RestingAltitude = 100;
    private const double RestingSpeed = 2;

    // Seconds between two looks at the way a vessel goes, in flight and at least on rails.
    private const double TraceStep = 0.25;
    private const double TraceRailsStep = 10;

    private const int LogLength = 8;

    // Exhausts of its own that can hold off another's.
    private const int MaxShields = 4;

    private readonly CelestialSystem _system;
    private readonly IRigidBodyWorld _bodies;

    private readonly List<Vessel> _vessels = [];
    private readonly List<Vessel> _removed = [];
    private readonly List<string> _log = [];
    private readonly List<(Vessel Source, int Stage, ExhaustColumn Column)> _exhausts = [];

    private readonly float[] _heights = new float[GroundSamples * GroundSamples];

    private readonly List<LaunchPad> _pads = [];

    // Everywhere a stage can come down: the pads, then landing pads on the ground, then this flight's ships.
    private readonly List<LandingSpot> _spots = [];
    private readonly int _ashore;
    private readonly int[] _padBodies;

    // Two to a pad: the arms of its tower, which slide along a hull more than they grip it.
    private readonly int[] _armBodies;
    private const double ArmFriction = 0.1;

    private int _ground = -1;
    private int _groundBody;
    private double3 _groundOrigin;
    private doubleQuat _groundRotation;

    private int _nextSpawn;
    private int _nextId;

    public FlightSimulation(CelestialSystem system, IRigidBodyWorld bodies) {

        _system = system;
        _bodies = bodies;

        foreach (var body in system.Bodies) {

            if (body.Terrain is not { } terrain || body.TerrainData is not { } data) {

                continue;

            }

            for (var s = 0; s < Math.Min(terrain.Sites.Count, data.Sites.Count); s++) {

                if (data.Sites[s].Mount is { } mount) {

                    _pads.Add(new LaunchPad(body, terrain.Sites[s], mount) { InsteadOf = data.Sites[s].InsteadOf, Standing = data.Sites[s].InsteadOf.Length == 0 });

                }

            }

        }

        _spots.AddRange(_pads);

        foreach (var body in system.Bodies) {

            for (var s = 0; body.TerrainData is { } data && body.Terrain is { } terrain && s < Math.Min(terrain.Sites.Count, data.Sites.Count); s++) {

                if (data.Sites[s].Landing is { } zone) {

                    _spots.Add(LandingDeck.Pad(body, terrain.Sites[s], zone));

                }

                if (data.Sites[s].Runway is { } strip) {

                    _spots.Add(new Runway(body, terrain.Sites[s], strip, false));
                    _spots.Add(new Runway(body, terrain.Sites[s], strip, true));

                }

            }

        }

        _ashore = _spots.Count;
        _padBodies = new int[_pads.Count];
        Array.Fill(_padBodies, -1);
        _armBodies = new int[_pads.Count * 2];
        Array.Fill(_armBodies, -1);

    }

    public IReadOnlyList<LaunchPad> Pads => _pads;

    public IReadOnlyList<LandingSpot> Spots => _spots;

    // Puts up what vehicles from a site need, and back what stood there before where they no longer do.
    public void Raise(string site) {

        foreach (var pad in _pads) {

            var standing = pad.InsteadOf.Length > 0 ? pad.Name == site : !_pads.Exists(p => p.InsteadOf == pad.Name && p.Name == site);

            if (standing != pad.Standing) {

                pad.Standing = standing;
                pad.Reset();

            }

        }

    }

    // Sends a ship, or a patch of sea to aim for, somewhere else.
    public void Moor(int body, ShipData ship) {

        var at = _spots.FindIndex(_ashore, s => s.Name == ship.Name);

        if (at >= 0) {

            _spots[at] = LandingDeck.Ship(_system[body], ship);

        }

    }

    public PhysicsFrame Frame { get; } = new();

    public IReadOnlyList<Vessel> Vessels => _vessels;

    // Vessels destroyed since the list was last cleared, for whoever draws them.
    public List<Vessel> Removed => _removed;

    public IReadOnlyList<string> Log => _log;

    public Vessel? Focus { get; set; }

    public double Time { get; private set; }

    // Of the air near the ground, in metres per second along the world's axes. Only what hangs from parachutes or flies on wings gives way to it.
    public double3 Wind { get; set; }

    // Stands a fuelled vehicle on its launch mount, clamped to a point fixed to the body.
    public Vessel Spawn(VehicleDefinition vehicle, int body, double3 anchorPosition, doubleQuat anchorRotation, double time) {

        Raise(vehicle.Data.Site);
        PadAt(body, anchorPosition)?.Reset();
        _spots.RemoveRange(_ashore, _spots.Count - _ashore);
        _spots.AddRange(vehicle.Data.Ships.Select(s => LandingDeck.Ship(_system[body], s)));

        var vessel = new Vessel(vehicle, _nextSpawn++, _nextId++, vehicle.Name) {

            AnchorBody = body,
            AnchorPosition = anchorPosition,
            AnchorRotation = anchorRotation,
            HomePad = PadAt(body, anchorPosition) is { } home ? _pads.IndexOf(home) : -1,

        };

        for (var s = 0; s < vessel.Stages.Length; s++) {

            vessel.Stages[s] = vehicle.Stages[s].Data.Abroad is null;

        }

        for (var p = 0; p < vessel.Parts.Length; p++) {

            vessel.Parts[p] = vessel.Stages[vehicle.Parts[p].Stage];

        }

        for (var t = 0; t < vessel.Tanks.Length; t++) {

            vessel.Tanks[t] = vehicle.Tanks[t].Bottle ? 0 : vehicle.Tanks[t].Capacity;

            // Loading took long enough for ice to build up.
            vessel.Frost[t] = new FrostState { Amount = vehicle.Tanks[t].Reserve || !vehicle.Tanks[t].Contents.Cold ? 0 : 1, Line = vessel.LiquidTop(t) };

        }

        GasSystem.Fill(vessel);
        vessel.UpdatePoses(0);
        vessel.UpdateMass();
        FollowAnchor(vessel, time);
        FlightDynamics.UpdateEnvironment(vessel, _system, time);
        vessel.SasTarget = vessel.Rotation;

        _vessels.Add(vessel);
        Focus ??= vessel;
        Time = time;
        EnterPhase(vessel, vehicle.Data.Phases.FirstOrDefault()?.Id, time);
        Station(vessel, time);

        return vessel;

    }

    // Puts what a flight goes to into its orbit, as it has to be there for a liftoff after the countdown.
    private void Station(Vessel vessel, double time) {

        var vehicle = vessel.Vehicle;

        foreach (var stage in vehicle.Stages) {

            if (stage.Data.Abroad is not { } abroad) {

                continue;

            }

            var liftoff = time + vehicle.Data.Phases[0].Steps.Sum(s => s.After);
            var orbit = StationOrbit.At(_system[vessel.AnchorBody], vessel.AnchorPosition, abroad, liftoff, time);
            var frame = _system.StateAt(vessel.AnchorBody, time);
            var there = new Vessel(vehicle, vessel.Spawn, _nextId++, stage.Data.Name) { Situation = VesselSituation.Flying, Flown = true };

            there.Stages[stage.Index] = true;

            foreach (var p in stage.Parts) {

                there.Parts[p] = true;

            }

            Array.Fill(there.GroupTarget, 0);
            there.UpdatePoses(0);
            there.UpdateMass();
            there.Rotation = StationProgram.Facing(orbit.Position, orbit.Velocity);
            there.Position = frame.Position + orbit.Position - there.Rotation * there.Mass.CenterOfMass;
            there.Velocity = frame.Velocity + orbit.Velocity;
            FlightDynamics.UpdateEnvironment(there, _system, time);
            _vessels.Add(there);
            EnterPhase(there, vehicle.Data.Phases.Find(p => p.Program == "station")?.Id, time);
            there.Guide.Engaged = true;

        }

    }

    public void Remove(Vessel vessel) {

        if (!_vessels.Remove(vessel)) {

            return;

        }

        if (vessel.Body >= 0) {

            _bodies.Destroy(vessel.Body);
            vessel.Body = -1;

        }

        _removed.Add(vessel);

        if (Focus == vessel) {

            Focus = _vessels.Find(v => v.Spawn == vessel.Spawn && !v.IsDebris) ?? _vessels.FirstOrDefault();

        }

    }

    public void RemoveSpawn(int spawn) {

        for (var i = _vessels.Count - 1; i >= 0; i--) {

            if (_vessels[i].Spawn == spawn) {

                Remove(_vessels[i]);

            }

        }

    }

    // One fixed step ending at `time`.
    public void Step(double deltaTime, double time) {

        var start = time - deltaTime;

        RunPending(start);

        var focus = Focus ?? (_vessels.Count > 0 ? _vessels[0] : null);

        if (focus is null) {

            // The pads finish what the last vessel left them doing.
            foreach (var pad in _pads) {

                pad.Update(deltaTime);

            }

            Recover(time, deltaTime);
            Time = time;

            return;

        }

        if (_bodies.BodyCount == 0) {

            Frame.Reset(focus.CenterOfMass, focus.Velocity);

        } else {

            Frame.Recenter(focus.CenterOfMass, focus.Velocity, _bodies);

        }

        // A separation adds a vessel to the list, so it is walked by index.
        for (var i = 0; i < _vessels.Count; i++) {

            var vessel = _vessels[i];
            var push = false;

            vessel.Force = double3.Zero;
            vessel.Torque = double3.Zero;

            if (vessel.Situation == VesselSituation.Rails) {

                vessel.Situation = VesselSituation.Flying;
                push = true;

            }

            if (vessel.Situation == VesselSituation.Held) {

                FollowAnchor(vessel, start);

            }

            if (vessel.Situation == VesselSituation.Docked) {

                Carry(vessel, deltaTime, start);

                continue;

            }

            Load(vessel);
            Vent(vessel, deltaTime);
            vessel.UpdatePoses(deltaTime);
            vessel.UpdateMass();
            FlightDynamics.UpdateEnvironment(vessel, _system, start, vessel.Winged ? Wings.Drift(vessel, _system, Wind, start) : double3.Zero);
            FlightDynamics.UpdateGlide(vessel);
            Follow(vessel, start, deltaTime);
            Parachutes.Update(vessel, _system, Wind, start, deltaTime);

            if (Failures.Update(vessel, deltaTime) is > 0 and var failed) {

                Note($"{vessel.Name} lost {(failed == 1 ? "an engine" : $"{failed} engines")}.");

            }

            FlightDynamics.UpdateEngines(vessel, deltaTime);
            FlightDynamics.UpdateControl(vessel, deltaTime);

            if (vessel.Situation != VesselSituation.Flying) {

                continue;

            }

            if (vessel == focus || (vessel.CenterOfMass - focus.CenterOfMass).Length() < BodyRange) {

                SyncBody(vessel, push);

            } else if (vessel.Body >= 0) {

                _bodies.Destroy(vessel.Body);
                vessel.Body = -1;

            }

            FlightDynamics.Accumulate(vessel, out vessel.Force, out vessel.Torque);
            Roll(vessel, start, deltaTime);

        }

        Wash();

        foreach (var vessel in _vessels) {

            FlightDynamics.UpdateSkin(vessel, deltaTime);
            Heating.Update(vessel, deltaTime);

            if (vessel.Situation == VesselSituation.Flying && vessel.Body >= 0) {

                _bodies.AddForceAndTorque(vessel.Body, vessel.Force, vessel.Torque);

            }

        }

        UpdatePads(focus, start, deltaTime);
        UpdateGround(focus, start, deltaTime);

        _bodies.Step(deltaTime);
        Frame.Advance(deltaTime);

        for (var i = _vessels.Count - 1; i >= 0; i--) {

            var vessel = _vessels[i];

            if (vessel.Situation == VesselSituation.Held) {

                FollowAnchor(vessel, time);

                continue;

            }

            if (vessel.Situation == VesselSituation.Docked) {

                continue;

            }

            if (vessel.Body < 0) {

                Integrate(vessel, deltaTime);

            } else {

                var state = _bodies.GetState(vessel.Body);

                vessel.Position = Frame.ToWorldPosition(state.Position);
                vessel.Rotation = state.Rotation;
                vessel.Velocity = Frame.ToWorldVelocity(state.LinearVelocity);
                vessel.AngularVelocity = state.AngularVelocity;

            }

            Trace(vessel, time);

            if (vessel.Environment.GroundAltitude < LostDepth) {

                Lose(vessel, "crashed", time);

            }

        }

        Touch();
        FollowHosts();
        Recover(time, deltaTime);
        Time = time;
        KeepDue();

    }

    // Moves a vessel out of the rigid-body world's reach by its forces alone.
    private static void Integrate(Vessel vessel, double deltaTime) {

        var center = vessel.CenterOfMass;
        var toLocal = doubleQuat.Conjugate(vessel.Rotation);
        var inertia = vessel.Mass.Inertia.Diagonal;
        var spin = toLocal * vessel.AngularVelocity;
        var torque = toLocal * vessel.Torque - double3.Cross(spin, spin * inertia);

        vessel.Velocity += vessel.Force * (deltaTime / vessel.Mass.Mass);
        vessel.AngularVelocity = vessel.Rotation * (spin + torque / inertia * deltaTime);
        vessel.Rotation = SpaceMath.Integrate(vessel.Rotation, vessel.AngularVelocity, deltaTime);
        vessel.Position = center + vessel.Velocity * deltaTime - vessel.Rotation * vessel.Mass.CenterOfMass;

    }

    // Every exhaust bears on whatever flies in it. On its own vessel it only heats the stages below: the push there is internal.
    private void Wash() {

        foreach (var vessel in _vessels) {

            for (var s = 0; s < vessel.Wash.Length; s++) {

                vessel.Wash[s].Fore = 0;
                vessel.Wash[s].Aft = 0;

            }

        }

        _exhausts.Clear();

        foreach (var source in _vessels) {

            for (var s = 0; s < source.Stages.Length; s++) {

                if (source.Thrust > 0 && ExhaustColumn.TryFrom(source, s, out var column)) {

                    _exhausts.Add((source, s, column));

                }

            }

        }

        Span<ExhaustColumn> shields = stackalloc ExhaustColumn[MaxShields];

        foreach (var target in _vessels) {

            var count = 0;

            foreach (var exhaust in _exhausts) {

                if (exhaust.Source == target && count < MaxShields) {

                    shields[count++] = exhaust.Column;

                }

            }

            foreach (var (source, stage, column) in _exhausts) {

                if ((target.CenterOfMass - column.Exit).Length() > ExhaustColumn.Range) {

                    continue;

                }

                var own = target == source;

                column.Wash(target, own ? stage : target.Stages.Length, own ? [] : shields[..count], out var force, out var torque);

                if (!own && target.Situation == VesselSituation.Flying) {

                    target.Force += force;
                    target.Torque += torque;

                }

            }

        }

    }

    private void Vent(Vessel vessel, double deltaTime) {

        GasSystem.Update(vessel, deltaTime);

        if (GasSystem.Dump(vessel, deltaTime) || !vessel.Venting) {

            return;

        }

        vessel.Venting = false;
        Note($"{vessel.Name}: main tanks empty.");

    }

    public void ToggleVent(Vessel vessel) {

        vessel.Venting = !vessel.Venting;
        Note($"{vessel.Name}: {(vessel.Venting ? "venting main tanks" : "vents closed")}.");

    }

    // Keeps the rigid body's shape, mass and, after a jump, its state in step with the vessel.
    private void SyncBody(Vessel vessel, bool pushState) {

        var state = new RigidBodyState {

            Position = Frame.ToLocalPosition(vessel.Position),
            Rotation = vessel.Rotation,
            LinearVelocity = Frame.ToLocalVelocity(vessel.Velocity),
            AngularVelocity = vessel.AngularVelocity,

        };

        if (vessel.Body < 0) {

            Span<ShapeElement> shape = stackalloc ShapeElement[32];

            vessel.Body = _bodies.CreateDynamic(shape[..BuildShape(vessel, shape)], vessel.Mass, state);
            vessel.ShapeDirty = false;
            vessel.StateDirty = false;

            return;

        }

        if (vessel.ShapeDirty) {

            Span<ShapeElement> shape = stackalloc ShapeElement[32];

            _bodies.SetShape(vessel.Body, shape[..BuildShape(vessel, shape)], vessel.Mass.CenterOfMass);
            vessel.ShapeDirty = false;

        }

        _bodies.SetMass(vessel.Body, vessel.Mass);

        if (pushState || vessel.StateDirty) {

            _bodies.SetState(vessel.Body, state);
            vessel.StateDirty = false;

        }

    }

    // A cylinder per stage, a pad per deployed foot; lone debris is a single drum.
    private static int BuildShape(Vessel vessel, Span<ShapeElement> shape) {

        var vehicle = vessel.Vehicle;
        var count = 0;

        for (var s = 0; s < vessel.Stages.Length; s++) {

            if (vessel.Stages[s]) {

                var stage = vehicle.Stages[s];

                shape[count++] = ShapeElement.Cylinder(stage.Axis + new double3(0, stage.Base + stage.Data.Length * 0.5, 0), stage.Radius, stage.Data.Length * 0.5);

            }

        }

        if (vessel.Crown is { } crown) {

            shape[count++] = ShapeElement.Cylinder(vehicle.Stages[vessel.HighestStage].Axis + new double3(0, crown.Foot + crown.Length * 0.5, 0), crown.Radius, crown.Length * 0.5);

        }

        for (var p = 0; p < vessel.Parts.Length && count < shape.Length; p++) {

            if (!vessel.Parts[p]) {

                continue;

            }

            if (vessel.IsDebris) {

                shape[count++] = new ShapeElement(ShapePrimitive.Cylinder, vessel.PartCenter(p), vessel.PartPoses[p].Rotation, new double3(1.2, 2.5, 1.2));

            } else if (vehicle.Parts[p].Data.Foot is { } foot && vessel.GroupDeployed(vehicle.GroupIndex(foot.Requires)) >= 0.99) {

                var point = vessel.PartPoses[p].Position + vessel.PartPoses[p].Rotation * VehicleDefinition.Vector(foot.Point, "foot point");

                // On top of the point it stands on, or it would hold the vessel up before it has met the ground.
                shape[count++] = ShapeElement.Cylinder(point + double3.UnitY * FootHeight, foot.Radius, FootHeight);

            }

        }

        return count;

    }

    private void FollowAnchor(Vessel vessel, double time) {

        var body = _system[vessel.AnchorBody];
        var state = _system.BodyFixedToWorld(vessel.AnchorBody, vessel.AnchorPosition, time);

        vessel.Rotation = doubleQuat.Normalize(body.RotationAt(time) * vessel.AnchorRotation);
        vessel.Position = state.Position;
        vessel.AngularVelocity = body.AngularVelocity;

        // The anchor is the frame's origin; the centre of mass rides the turning body a little faster or slower than it.
        vessel.Velocity = state.Velocity + double3.Cross(body.AngularVelocity, vessel.Rotation * vessel.Mass.CenterOfMass);

    }

    // The pad a point fixed to the body lies on.
    public LaunchPad? PadAt(int body, double3 bodyFixed) {

        foreach (var pad in _pads) {

            if (pad.Standing && pad.Body == body && (pad.Center - bodyFixed).Length() < PadRange) {

                return pad;

            }

        }

        return null;

    }

    // The landing pad or ship a point fixed to the body is over, or close to.
    private LandingSpot? DeckAt(int body, double3 bodyFixed) {

        var nearest = (LandingSpot?)null;
        var least = PadRange;

        for (var i = _pads.Count; i < _spots.Count; i++) {

            var distance = (_spots[i].Center - bodyFixed).Length();

            if (_spots[i].Body == body && distance < least) {

                nearest = _spots[i];
                least = distance;

            }

        }

        return nearest;

    }

    private void UpdatePads(Vessel focus, double time, double deltaTime) {

        for (var i = 0; i < _pads.Count; i++) {

            var pad = _pads[i];
            var near = false;

            if (!pad.Standing) {

                DropPad(i);

                continue;

            }

            pad.Update(deltaTime);

            foreach (var vessel in _vessels) {

                if (vessel.Environment.Body != pad.Body) {

                    continue;

                }

                var place = pad.ToPad(_system.WorldToBodyFixed(pad.Body, vessel.Position, time));

                if (vessel.Thrust > 0 && Math.Max(Math.Abs(place.X), Math.Abs(place.Z)) < 40 && place.Y > 0) {

                    pad.Burn(vessel.Thrust, place.Y - pad.Data.Height, deltaTime);

                }

                near |= vessel == focus && place.Length() < GroundCeiling;

            }

            if (!near || pad.Data.Solids.Count == 0) {

                DropPad(i);

                continue;

            }

            var rotation = doubleQuat.Normalize(_system[pad.Body].RotationAt(time) * pad.Frame);

            if (_padBodies[i] < 0) {

                _padBodies[i] = _bodies.CreateKinematic(pad.Shape(), Frame.ToLocalPosition(_system.BodyFixedToWorld(pad.Body, pad.Center, time).Position), rotation);

            }

            CarryKinematic(_padBodies[i], pad.Body, pad.Center, pad.Frame, time + deltaTime, deltaTime);

            if (pad.Data.Catch is not { Beams.Count: > 0 }) {

                continue;

            }

            for (var arm = 0; arm < 2; arm++) {

                var side = 1 - 2 * arm;
                var (hinge, turn) = pad.Arm(side);
                ref var handle = ref _armBodies[i * 2 + arm];

                if (handle < 0) {

                    handle = _bodies.CreateKinematic(pad.ArmShape(side), Frame.ToLocalPosition(_system.BodyFixedToWorld(pad.Body, pad.FromPad(hinge), time).Position), doubleQuat.Normalize(rotation * turn), ArmFriction);

                }

                CarryKinematic(handle, pad.Body, pad.FromPad(hinge), pad.Frame * turn, time + deltaTime, deltaTime);

            }

        }

    }

    // Takes a pad's solid parts out of the rigid-body world.
    private void DropPad(int index) {

        if (_padBodies[index] >= 0) {

            _bodies.Destroy(_padBodies[index]);
            _padBodies[index] = -1;

        }

        for (var arm = index * 2; arm < index * 2 + 2; arm++) {

            if (_armBodies[arm] >= 0) {

                _bodies.Destroy(_armBodies[arm]);
                _armBodies[arm] = -1;

            }

        }

    }

    // Carried by the turning body through this step, so contacts see the surface's own velocity.
    private void CarryKinematic(int kinematic, int body, double3 position, doubleQuat rotation, double end, double deltaTime) {

        var target = _system.BodyFixedToWorld(body, position, end).Position - (Frame.Origin + Frame.Velocity * deltaTime);

        _bodies.MoveKinematic(kinematic, target, doubleQuat.Normalize(_system[body].RotationAt(end) * rotation), deltaTime);

    }

    private void UpdateGround(Vessel focus, double time, double deltaTime) {

        var body = _system[focus.Environment.Body];

        if (focus.Environment.GroundAltitude > GroundCeiling) {

            if (_ground >= 0) {

                _bodies.Destroy(_ground);
                _ground = -1;

            }

            return;

        }

        var up = double3.Normalize(_system.WorldToBodyFixed(body.Index, focus.CenterOfMass, time));

        if (_ground < 0 || _groundBody != body.Index || (up * _groundOrigin.Length() - _groundOrigin).Length() > GroundRebuildDistance + focus.Environment.GroundAltitude) {

            if (_ground >= 0) {

                _bodies.Destroy(_ground);

            }

            var east = double3.NormalizeOrZero(double3.Cross(double3.UnitY, up));

            if (east == double3.Zero) {

                east = double3.UnitX;

            }

            var south = double3.Cross(east, up);
            var half = (GroundSamples - 1) * GroundSpacing * 0.5;

            _groundBody = body.Index;
            _groundOrigin = up * (body.Radius + body.GroundHeight(up));

            double4x4 basis;

            basis.X = new double4(east, 0);
            basis.Y = new double4(up, 0);
            basis.Z = new double4(south, 0);
            basis.W = new double4(0, 0, 0, 1);

            _groundRotation = doubleQuat.Normalize(doubleQuat.CreateFromRotationMatrix(basis));

            for (var j = 0; j < GroundSamples; j++) {

                for (var i = 0; i < GroundSamples; i++) {

                    var direction = double3.Normalize(_groundOrigin + east * (i * GroundSpacing - half) + south * (j * GroundSpacing - half));
                    var surface = direction * (body.Radius + body.GroundHeight(direction));

                    _heights[j * GroundSamples + i] = (float)double3.Dot(surface - _groundOrigin, up);

                }

            }

            var placed = _system.BodyFixedToWorld(body.Index, _groundOrigin, time);

            _ground = _bodies.CreateKinematicHeightField(new HeightGrid(_heights, GroundSamples, GroundSpacing, new double3(-half, 0, -half)), Frame.ToLocalPosition(placed.Position), doubleQuat.Normalize(body.RotationAt(time) * _groundRotation));

        }

        CarryKinematic(_ground, body.Index, _groundOrigin, _groundRotation, time + deltaTime, deltaTime);

    }

    // Carries every vessel along while time is warped and no fixed steps run.
    public void Coast(double time) {

        foreach (var pad in _pads) {

            pad.Update(time - Time);

        }

        foreach (var vessel in _vessels) {

            if (vessel.Situation == VesselSituation.Flying) {

                var body = _system[vessel.Environment.Body];

                vessel.Situation = VesselSituation.Rails;
                vessel.RailsOrbit = !Resting(vessel);

                if (vessel.RailsOrbit) {

                    var frame = _system.StateAt(body.Index, Time);

                    vessel.RailsBody = body.Index;
                    vessel.RailsState = new StateVector(vessel.CenterOfMass - frame.Position, vessel.Velocity - frame.Velocity);
                    vessel.RailsTime = Time;

                } else {

                    vessel.AnchorBody = body.Index;
                    vessel.AnchorPosition = _system.WorldToBodyFixed(body.Index, vessel.Position, Time);
                    vessel.AnchorRotation = doubleQuat.Normalize(doubleQuat.Conjugate(body.RotationAt(Time)) * vessel.Rotation);

                }

            }

            Load(vessel);
            EngineCycle.Rest(vessel, time - Time);
            Vent(vessel, time - Time);
            Thrusters.Shut(vessel, time - Time);
            Parachutes.Update(vessel, _system, Wind, Time, time - Time);
            vessel.UpdatePoses(time - Time);
            vessel.UpdateMass();
            FlightDynamics.UpdateSkin(vessel, time - Time);
            Heating.Update(vessel, time - Time);

            if (vessel.Situation == VesselSituation.Docked) {

                FollowHost(vessel);

            } else if (vessel.Situation == VesselSituation.Held || !vessel.RailsOrbit) {

                FollowAnchor(vessel, time);

            } else {

                var state = Fall(vessel, time);
                var frame = _system.StateAt(vessel.RailsBody, time);
                var center = frame.Position + state.Position;
                var dominant = _system.DominantBodyAt(center, time);

                TraceRails(vessel, time);

                vessel.Velocity = frame.Velocity + state.Velocity;
                vessel.Position = center - vessel.Rotation * vessel.Mass.CenterOfMass;
                vessel.AngularVelocity = double3.Zero;

                if (vessel.Guide.Fixed) {

                    vessel.Rotation = StationProgram.Facing(vessel, Guest(vessel), state.Position, state.Velocity);
                    vessel.Position = center - vessel.Rotation * vessel.Mass.CenterOfMass;

                }

                if (dominant.Index != vessel.RailsBody) {

                    vessel.RailsState = _system.Rebase(state, vessel.RailsBody, dominant.Index, time);
                    vessel.RailsBody = dominant.Index;
                    vessel.RailsTime = time;

                }

            }

            FlightDynamics.UpdateEnvironment(vessel, _system, time);

        }

        FollowHosts();
        Recover(time, time - Time);
        Time = time;

    }

    // Seen from the body it is on rails about, at a time: along its conic, or under every body at once where that would not do.
    private StateVector Fall(Vessel vessel, double time) {

        var body = _system[vessel.RailsBody];

        if (SpacePath.Plain(body, OrbitalElements.FromState(vessel.RailsState, body.GravitationalParameter))) {

            return _system.Propagator.Propagate(vessel.RailsState, body.GravitationalParameter, time - vessel.RailsTime);

        }

        var frame = _system.StateAt(body.Index, vessel.RailsTime);
        var state = SpacePath.Advance(_system, new StateVector(vessel.RailsState.Position + frame.Position, vessel.RailsState.Velocity + frame.Velocity), vessel.RailsTime, time);

        return SpacePath.From(_system, body, state, time);

    }

    // Leaves a mark on the way a vessel goes; often enough for the eye, not every step.
    private void Trace(Vessel vessel, double time) {

        if (vessel.IsDebris || vessel.Fate != VesselFate.Flying || vessel.Trail is { } last && Math.Abs(time - last.Time) < TraceStep) {

            return;

        }

        var body = vessel.Environment.Body;

        vessel.Trail = FlownPoint.Extend(vessel.Trail, body, _system.WorldToBodyFixed(body, vessel.CenterOfMass, time), time);

    }

    // A single step of fast time may go a long way round; no more than the last orbit of it is worth keeping.
    private void TraceRails(Vessel vessel, double time) {

        if (vessel.IsDebris) {

            return;

        }

        var body = _system[vessel.RailsBody];
        var orbit = OrbitalElements.FromState(vessel.RailsState, body.GravitationalParameter);
        var period = orbit.Period(body.GravitationalParameter);

        if (!SpacePath.Plain(body, orbit)) {

            // Out there the way is long and all but straight, and one mark a step is plenty.
            var away = vessel.RailsState.Position.Length() / Math.Max(vessel.RailsState.Velocity.Length(), 1);

            if (vessel.Trail is not { } mark || time - mark.Time > away / 60) {

                vessel.Trail = FlownPoint.Extend(vessel.Trail, body.Index, doubleQuat.Conjugate(body.RotationAt(Time)) * (vessel.CenterOfMass - _system.StateAt(body.Index, Time).Position), Time);

            }

            return;

        }

        var step = Math.Clamp(period / 720, TraceRailsStep, TraceRailsStep * 6);

        for (var t = Math.Max(Time + Math.Min(step, time - Time), time - period); ; t = Math.Min(t + step, time)) {

            var state = _system.Propagator.Propagate(vessel.RailsState, body.GravitationalParameter, t - vessel.RailsTime);

            vessel.Trail = FlownPoint.Extend(vessel.Trail, body.Index, doubleQuat.Conjugate(body.RotationAt(t)) * state.Position, t);

            if (t >= time) {

                return;

            }

        }

    }

    // Universal time warp must stop at for a vessel whose guidance is about to act, or infinity.
    public double WarpLimit {

        get {

            var limit = double.PositiveInfinity;

            foreach (var vessel in _vessels) {

                if (vessel.Guide.Engaged && vessel.Fate == VesselFate.Flying && vessel.Situation != VesselSituation.Docked && vessel.Phase is { } phase && vessel.Guide.EventTime > Time) {

                    limit = Math.Min(limit, vessel.Guide.EventTime - phase.Get("lead", 0));

                }

            }

            return limit;

        }

    }

    // Pushed by its thrusters, or told to light its engines, which are only waiting for their propellant.
    private static bool About(Vessel vessel) => vessel.Shove != double3.Zero || vessel.Controls.Throttle > 0.005 && Array.Exists(vessel.Vehicle.Engines, e => vessel.Stages[e.Stage] && vessel.StageLit[e.Stage] && vessel.EngineOn[e.Index] && !vessel.Engines[e.Index].Failed && !vessel.Engines[e.Index].Starved);

    private static bool Resting(Vessel vessel) => vessel.Environment.GroundAltitude < RestingAltitude && vessel.Environment.AirSpeed < RestingSpeed;

    public bool Allows(TimeWarpMode mode, double rate, out string reason) {

        reason = "";

        if (mode != TimeWarpMode.Rails || rate <= 1) {

            return true;

        }

        foreach (var vessel in _vessels) {

            if (vessel.UnderPower || vessel.Settle > 0 || About(vessel)) {

                reason = "A vessel is under thrust.";

                return false;

            }

            if (vessel.Situation is not (VesselSituation.Held or VesselSituation.Docked) && !vessel.IsDebris && !Resting(vessel) && _system[vessel.Environment.Body].InAtmosphere(vessel.Environment.Altitude)) {

                reason = "A vessel is flying in the atmosphere.";

                return false;

            }

        }

        return true;

    }

    // The conic the vessel is on about the body that holds it.
    public OrbitalElements Orbit(Vessel vessel) {

        var body = _system[vessel.Environment.Body];
        var frame = _system.StateAt(body.Index, Time);

        return OrbitalElements.FromState(new StateVector(vessel.CenterOfMass - frame.Position, vessel.Velocity - frame.Velocity), body.GravitationalParameter);

    }

    private void RunPending(double time) {

        // A separation adds a vessel to the list, so it is walked by index.
        for (var v = 0; v < _vessels.Count; v++) {

            var vessel = _vessels[v];

            for (var i = 0; i < vessel.Pending.Count;) {

                if (vessel.Pending[i].Time > time) {

                    i++;

                    continue;

                }

                var action = vessel.Pending[i].Action;

                vessel.Pending.RemoveAt(i);
                Run(vessel, action);

            }

        }

    }

    private void Run(Vessel vessel, SequenceActionData action) {

        var stage = action.Stage is null ? -1 : vessel.Vehicle.StageIndex(action.Stage);

        switch (action.Do) {

            case "ignite":
                SetLit(vessel, stage, true);
                break;

            case "shutdown":
                SetLit(vessel, stage, false);
                break;

            case "release":
                Release(vessel);
                break;

            case "separate":
                var focused = Focus == vessel;

                if (Separate(vessel, stage, action.Phase) is { } lower && focused && action.FocusLower) {

                    Focus = lower;

                }

                break;

            case "jettison":
                Jettison(vessel, action.Group ?? "");
                break;

            case "undock":
                if (Guest(vessel) is { } guest) {

                    var watched = Focus == vessel;

                    Undock(guest, action.Phase);

                    if (watched && action.FocusLower) {

                        Focus = guest;

                    }

                }

                break;

            case "part":
                if (Guest(vessel) is { } carried) {

                    Separate(carried, stage, action.Phase);

                }

                break;

            case "deploy" or "stow":
                if (vessel.Vehicle.GroupIndex(action.Group) is >= 0 and var group) {

                    vessel.GroupTarget[group] = action.Do == "deploy" ? action.To : 0;

                }

                break;

            case "engines":
                vessel.AskEngines(stage, (int)action.To);
                vessel.Guide.EngineOverride = true;
                break;

            case "next":
                if (vessel.Phase?.Next is { } next) {

                    EnterPhase(vessel, next, Time);

                }

                break;

            case "step":
                Stage(vessel);
                break;

            case "manual":
                Engage(vessel, false);
                break;

            case "throttle":
                if (stage >= 0) {

                    vessel.StageThrottle[stage] = Math.Clamp(action.To, 0, 1);

                }

                break;

            case "mode":
                if (stage >= 0 && vessel.Vehicle.Stages[stage].Data.EngineModes.Find(m => m.Name == action.Group) is { } mode) {

                    vessel.AskEngines(stage, EngineSelector.Count(vessel.Vehicle, stage, mode));

                    // Holds until the next phase, whatever the guidance would run.
                    vessel.Guide.EngineOverride = true;

                }

                break;

            case "pad":
                if (PadAt(vessel.AnchorBody, vessel.AnchorPosition) is { } pad) {

                    pad.Set(pad.Channel(action.Group ?? ""), action.To);

                }

                break;

            default:
                throw new InvalidDataException($"{vessel.Vehicle.Id}: unknown sequence action '{action.Do}'.");

        }

    }

    public void SetLit(Vessel vessel, int stage, bool lit) {

        if (stage < 0 || !vessel.Stages[stage]) {

            return;

        }

        var relit = lit && !vessel.StageLit[stage];

        vessel.StageLit[stage] = lit;

        if (!lit) {

            return;

        }

        // Afloat in its tanks, the propellant is first pushed down to the engines, which wait for it.
        if (relit && vessel.Controls.Rcs && vessel.Situation == VesselSituation.Flying && vessel.Thrust <= 0 && vessel.Load < Thrusters.FreeFall) {

            vessel.Settle = Math.Max(vessel.Settle, Thrusters.SettleSeconds);

        }

        var tanks = vessel.Vehicle.Tanks;

        // Engines relit after the main tanks ran dry burn what was held back for landing.
        vessel.ReserveOpen[stage] = Array.Exists(vessel.Vehicle.Stages[stage].Tanks, t => !tanks[t].Reserve && vessel.Tanks[t] <= 1e-6);

        foreach (var e in vessel.Vehicle.Stages[stage].Engines) {

            vessel.Engines[e].Starved = false;

        }

    }

    public void Release(Vessel vessel) {

        if (vessel.Situation == VesselSituation.Held) {

            vessel.Situation = VesselSituation.Flying;
            vessel.SasTarget = vessel.Rotation;
            vessel.LiftoffTime = Time;

        }

    }

    public void ToggleGroup(Vessel vessel, string group) {

        var index = vessel.Vehicle.GroupIndex(group);

        if (index >= 0) {

            vessel.GroupTarget[index] = vessel.GroupTarget[index] > 0.5 ? 0 : 1;

        }

    }

    // Parts the stack above `stage`: that stage and everything under it fly on as a new vessel. One strapped to the side leaves alone.
    public Vessel? Separate(Vessel vessel, int stage, string? phase = null) {

        // Off the ground of another world it leaves the lower half standing there.
        var standing = vessel.Situation == VesselSituation.Held && vessel.Flown;

        if (stage < 0 || !vessel.Stages[stage] || vessel.HighestStage <= stage || vessel.Situation == VesselSituation.Held && !standing) {

            return null;

        }

        var vehicle = vessel.Vehicle;
        var aside = vessel.Aside(stage);

        bool Leaves(int s) => aside ? s == stage : s <= stage;
        var lower = new Vessel(vehicle, vessel.Spawn, _nextId++, vehicle.Stages[stage].Data.Name) { Situation = VesselSituation.Flying, Controls = vessel.Controls, Trail = vessel.Trail };

        lower.Controls.Throttle = Math.Min(vessel.Controls.Throttle, vehicle.Stages[stage].Data.SeparationThrottle);
        lower.Controls.Input = double3.Zero;
        lower.Adrift = vehicle.Stages[stage].Data.BlastOffset > 0;
        lower.Venting = vessel.Venting;
        vessel.Venting = false;
        vessel.Controls.Input = double3.Zero;

        for (var s = 0; s <= stage; s++) {

            if (!Leaves(s)) {

                continue;

            }

            lower.Stages[s] = vessel.Stages[s];
            lower.StageLit[s] = vessel.StageLit[s];
            lower.EngineCount[s] = vessel.EngineCount[s];
            lower.StageMode[s] = vessel.StageMode[s];
            lower.StageThrottle[s] = 1;
            lower.ReserveOpen[s] = vessel.ReserveOpen[s];
            lower.Wash[s] = vessel.Wash[s];
            lower.StageHeat[s] = vessel.StageHeat[s];
            vessel.Stages[s] = false;
            vessel.StageLit[s] = false;

        }

        for (var p = 0; p < vessel.Parts.Length; p++) {

            if (vessel.Parts[p] && Leaves(vehicle.Parts[p].Stage)) {

                lower.Parts[p] = true;
                lower.Steer[p] = vessel.Steer[p];
                lower.PartHeat[p] = vessel.PartHeat[p];
                lower.Canopies[p] = vessel.Canopies[p];
                vessel.Canopies[p] = default;
                vessel.Parts[p] = false;

            }

        }

        for (var t = 0; t < vessel.Tanks.Length; t++) {

            if (Leaves(vehicle.Tanks[t].Stage)) {

                lower.Tanks[t] = vessel.Tanks[t];
                lower.Gas[t] = vessel.Gas[t];
                lower.Frost[t] = vessel.Frost[t];
                vessel.Tanks[t] = 0;
                vessel.Gas[t] = default;

            }

        }

        for (var p = 0; p < vessel.Valves.Length; p++) {

            if (Leaves(vehicle.Ports[p].Stage)) {

                lower.Valves[p] = vessel.Valves[p];
                vessel.Valves[p] = default;

            }

        }

        for (var e = 0; e < vessel.Engines.Length; e++) {

            if (Leaves(vehicle.Engines[e].Stage)) {

                lower.Engines[e] = vessel.Engines[e];
                lower.EngineOn[e] = vessel.EngineOn[e];
                vessel.Engines[e] = default;

            }

        }

        vessel.GroupTarget.CopyTo(lower.GroupTarget, 0);
        vessel.GroupFraction.CopyTo(lower.GroupFraction, 0);

        // What rides on the side of a stage leaves it that way.
        var way = aside ? -double3.Normalize(vehicle.Stages[stage].Axis) : vehicle.Stages[vessel.HighestStage] is { Data.Rides: true } rider ? double3.Normalize(rider.Axis - vehicle.Stages[stage].Axis) : double3.UnitY;

        Split(vessel, vessel, lower, vessel.Rotation * way * (standing ? 0 : vehicle.Stages[stage].Data.SeparationSpeed));

        if (standing) {

            lower.Situation = VesselSituation.Held;
            lower.Fate = VesselFate.Landed;
            (lower.AnchorBody, lower.AnchorPosition, lower.AnchorRotation) = (vessel.AnchorBody, vessel.AnchorPosition, vessel.AnchorRotation);
            vessel.Situation = VesselSituation.Flying;
            vessel.Flown = false;
            lower.Flown = true;

        }

        vessel.Name = vessel.HighestStage == vessel.LowestStage ? vehicle.Stages[vessel.LowestStage].Data.Name : vessel.Name;
        _vessels.Add(lower);
        lower.HomePad = vessel.HomePad;
        lower.Spot = vessel.Spot;
        lower.Flown |= vessel.Flown;
        lower.LiftoffTime = vessel.LiftoffTime;
        lower.Guide.PlaneNormal = vessel.Guide.PlaneNormal;
        lower.Guide.Engaged = vessel.Guide.Engaged;
        vessel.RulesRun.CopyTo(lower.RulesRun, 0);

        if ((phase ?? vessel.Phase?.Lower) is { } next) {

            EnterPhase(lower, next, Time);

        }

        return lower;

    }

    // Releases every part of a group to fly on its own.
    public void Jettison(Vessel vessel, string group) {

        var vehicle = vessel.Vehicle;

        for (var p = 0; p < vessel.Parts.Length; p++) {

            if (!vessel.Parts[p] || vehicle.Parts[p].Data.Jettison != group || vehicle.Parts[p].On is >= 0 and var carrier && vehicle.Parts[carrier].Data.Jettison == group && vessel.Parts[carrier] || vessel.Situation == VesselSituation.Held && !vessel.Flown) {

                continue;

            }

            var data = vehicle.Parts[p].Data;
            var debris = new Vessel(vehicle, vessel.Spawn, _nextId++, data.Name.Length > 0 ? data.Name : vehicle.Parts[p].Name) { Situation = VesselSituation.Flying };

            debris.Controls.Sas = false;
            debris.Parts[p] = true;
            debris.PartHeat[p] = vessel.PartHeat[p];
            vessel.Parts[p] = false;

            // What sits on it goes along, as far out as it was.
            for (var on = p + 1; on < vessel.Parts.Length; on++) {

                if (vessel.Parts[on] && vehicle.Parts[on].On is >= 0 and var under && debris.Parts[under]) {

                    debris.Parts[on] = true;
                    vessel.Parts[on] = false;

                }

            }

            if (data.Payload) {

                vessel.GroupTarget.CopyTo(debris.GroupTarget, 0);
                vessel.GroupFraction.CopyTo(debris.GroupFraction, 0);

            }

            var turn = vessel.Rotation * VehicleDefinition.AboutAxis(vehicle.Parts[p].Azimuth);

            if (vehicle.Parts[p].Motor is not null) {

                debris.MotorPart = p;
                Split(vessel, debris, vessel, double3.Zero);

            } else {

                Split(vessel, debris, vessel, turn * VehicleDefinition.Vector(data.Push, "push"));
                debris.AngularVelocity += turn * VehicleDefinition.Vector(data.SpinDeg, "spinDeg") * (Math.PI / 180);

            }

            _vessels.Add(debris);

            if (data.Payload) {

                Deliver(debris, debris.Name);

            }

        }

    }

    // Gives two halves of what was one body their own states: each keeps the motion its centre of mass had, and they part at `speed` (the first along it), sharing it by mass.
    private static void Split(Vessel original, Vessel first, Vessel second, double3 speed) {

        var center = original.CenterOfMass;
        var velocity = original.Velocity;
        var spin = original.AngularVelocity;

        foreach (var half in (ReadOnlySpan<Vessel>)[first, second]) {

            half.Position = original.Position;
            half.Rotation = original.Rotation;
            half.AngularVelocity = spin;
            half.SasTarget = original.Rotation;
            half.Environment = original.Environment;
            half.UpdatePoses(0);
            half.UpdateMass();
            half.ShapeDirty = true;
            half.StateDirty = true;

        }

        var total = first.Mass.Mass + second.Mass.Mass;

        first.Velocity = velocity + double3.Cross(spin, first.CenterOfMass - center) + speed * (second.Mass.Mass / total);
        second.Velocity = velocity + double3.Cross(spin, second.CenterOfMass - center) - speed * (first.Mass.Mass / total);

    }

    private void Note(string message) {

        if (_log.Count == LogLength) {

            _log.RemoveAt(0);

        }

        _log.Add(message);

    }

}
