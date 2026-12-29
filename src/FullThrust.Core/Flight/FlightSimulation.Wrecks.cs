using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

// The pieces of what came apart: thrown out, falling, and lying about until the flight is over.
public sealed partial class FlightSimulation {

    private const int MostWrecks = 220;

    // Engines and parts of one stage that are followed on their own.
    private const int MostEngines = 13;
    private const int MostParts = 24;

    private const double WreckDrag = 1.1;
    private const double SeaDrag = 40;

    // Share of its speed a piece keeps as it bounces, and how hard it drags along the ground.
    private const double Bounce = 0.22;
    private const double Scrape = 0.55;

    // Metres a piece goes before the ground under it is looked up again.
    private const double LookAgain = 4;

    // Metres a second a hull that is flooding goes down.
    private const double SinkRate = 0.05;

    private readonly List<Wreck> _wrecks = [];
    private int _nextWreck;
    private uint _shake = 1;

    // Whether anyone is there to see the pieces.
    public bool Scenic { get; set; }

    public IReadOnlyList<Wreck> Wrecks => _wrecks;

    // Apart from the dice of what fails, which rehearsals share.
    private double Shake(double from, double to) {

        _shake = _shake * 1664525 + 1013904223;

        return from + (to - from) * ((_shake >> 8) / (double)0x1000000);

    }

    private double3 ShakeWay() => double3.Normalize(new double3(Shake(-1, 1), Shake(-1, 1), Shake(-1, 1)) + double3.UnitY * 1e-6);

    // Lets go of the cells of a stage given by bits, thrown out at up to `speed`.
    private void Tear(Vessel vessel, int stage, ulong cells, double speed, double burns, double time) {

        if (!Scenic) {

            return;

        }

        var definition = vessel.Vehicle.Stages[stage];
        var shell = HullShell.Cells(definition);
        var share = definition.Data.DryMass / shell.Length;

        for (var c = 0; c < shell.Length; c++) {

            if ((cells >> c & 1) == 0 || (vessel.Torn[stage] >> c & 1) != 0) {

                continue;

            }

            var cell = shell[c];
            var turn = VehicleDefinition.AboutAxis(cell.Azimuth);
            var outward = cell.Whole ? ShakeWay() * 0.4 : turn * double3.UnitX;
            var half = cell.Half;

            Throw(vessel, new Wreck {

                Id = _nextWreck++,
                Vehicle = vessel.Vehicle,
                Kind = WreckKind.Shell,
                Index = stage,
                Cell = c,
                Body = vessel.Environment.Body,
                Mass = share * (cell.Whole ? 2 : 1),
                Half = half,
                Area = 2 * half.Y * half.Z,
                Born = time,

            }, definition.Origin + cell.Center, turn, outward, speed, burns, time);

        }

    }

    // Everything of a vessel, in pieces.
    private void Scatter(Vessel vessel, double speed, double burns, double time) {

        if (!Scenic) {

            return;

        }

        var vehicle = vessel.Vehicle;

        for (var s = 0; s < vessel.Stages.Length; s++) {

            if (!vessel.Stages[s]) {

                continue;

            }

            Tear(vessel, s, ulong.MaxValue, speed, burns, time);

            var engines = vehicle.Stages[s].Engines;

            for (var i = 0; i < engines.Length; i += Math.Max(engines.Length / MostEngines, 1)) {

                var e = engines[i];
                var data = vehicle.Engines[e].Engine.Data;

                if (vessel.Engines[e] is { Failed: true, Bursts: true }) {

                    continue;

                }

                Throw(vessel, new Wreck {

                    Id = _nextWreck++,
                    Vehicle = vehicle,
                    Kind = WreckKind.Engine,
                    Index = e,
                    Body = vessel.Environment.Body,
                    Mass = Math.Max(data.Mass, 200),
                    Half = new double3(data.ExitDiameter * 0.5, data.Length * 0.5, data.ExitDiameter * 0.5),
                    Area = data.Length * data.ExitDiameter,
                    Born = time,

                }, vessel.EnginePoses[e].Position, vessel.EnginePoses[e].Rotation, -double3.UnitY + ShakeWay(), speed * 0.7, 0, time);

            }

        }

        var parts = 0;

        for (var p = 0; p < vessel.Parts.Length && parts < MostParts; p++) {

            if (!vessel.Parts[p] || vehicle.Parts[p].Data.Parachute is not null) {

                continue;

            }

            var radius = vehicle.Stages[vehicle.Parts[p].Stage].Radius;

            parts++;

            Throw(vessel, new Wreck {

                Id = _nextWreck++,
                Vehicle = vehicle,
                Kind = WreckKind.Part,
                Index = p,
                Body = vessel.Environment.Body,
                Mass = Math.Max(vehicle.Parts[p].Data.Mass, 400),
                Half = new double3(radius * 0.25, radius * 0.7, radius * 0.4),
                Area = radius * radius,
                Born = time,

            }, vessel.PartPoses[p].Position, vessel.PartPoses[p].Rotation, VehicleDefinition.AboutAxis(vehicle.Parts[p].Azimuth) * double3.UnitX, speed, burns * 0.5, time);

        }

    }

    private void Throw(Vessel vessel, Wreck wreck, double3 place, doubleQuat turn, double3 outward, double speed, double burns, double time) {

        if (_wrecks.Count >= MostWrecks) {

            _wrecks.RemoveAt(0);

        }

        var body = _system[wreck.Body];
        var toBody = doubleQuat.Conjugate(body.RotationAt(time));
        var frame = _system.StateAt(body.Index, time);
        var arm = vessel.Rotation * (place - vessel.Mass.CenterOfMass);
        var drift = vessel.Velocity - frame.Velocity + double3.Cross(vessel.AngularVelocity, arm) - double3.Cross(body.AngularVelocity, vessel.CenterOfMass - frame.Position);

        // Few pieces go fast, most only tumble away.
        var pace = Shake(0.12, 1);

        wreck.Position = _system.WorldToBodyFixed(body.Index, vessel.Position + vessel.Rotation * place, time);
        wreck.Rotation = doubleQuat.Normalize(toBody * vessel.Rotation * turn);
        wreck.Velocity = toBody * (drift + vessel.Rotation * double3.Normalize(outward + ShakeWay() * 0.55) * (speed * pace * pace));
        wreck.Spin = ShakeWay() * Shake(0.4, 5) / Math.Max(Math.Sqrt(wreck.Size), 1);
        wreck.Burns = wreck.Burning = burns > 0 && Shake(0, 1) < 0.65 ? burns * Shake(0.3, 1.3) : 0;
        _wrecks.Add(wreck);

    }

    private void MoveWrecks(double time, double deltaTime) {

        // Through warped time nothing is followed on its way down.
        if (deltaTime > 0.2) {

            _wrecks.RemoveAll(w => !w.Resting);

        }

        for (var i = _wrecks.Count - 1; i >= 0; i--) {

            var wreck = _wrecks[i];

            wreck.Burning = Math.Max(wreck.Burning - deltaTime, 0);

            if (wreck.Resting) {

                continue;

            }

            if (wreck.Afloat) {

                Sink(wreck, deltaTime);

                if (wreck.Sunk > wreck.Size * 2 + 3) {

                    _wrecks.RemoveAt(i);

                }

                continue;

            }

            Fall(wreck, time, deltaTime);

        }

    }

    private void Fall(Wreck wreck, double time, double deltaTime) {

        var body = _system[wreck.Body];
        var toBody = doubleQuat.Conjugate(body.RotationAt(time));
        var spin = toBody * body.AngularVelocity;
        var distance = wreck.Position.Length();
        var up = wreck.Position / distance;
        var altitude = distance - body.Radius;
        var air = body.SampleAtmosphere(altitude);
        var stream = wreck.Velocity - toBody * Wind;
        var speed = stream.Length();

        // In steps so short nothing is ever stopped by the air more than dead.
        var held = air.Density * speed * wreck.Area * WreckDrag * 0.5 / wreck.Mass;

        wreck.Velocity += (up * (-body.GravitationalParameter / (distance * distance)) - 2 * double3.Cross(spin, wreck.Velocity) - double3.Cross(spin, double3.Cross(spin, wreck.Position))) * deltaTime;
        wreck.Velocity -= stream * (held * deltaTime / (1 + held * deltaTime));
        wreck.Position += wreck.Velocity * deltaTime;
        wreck.Spin *= Math.Exp(-0.12 * Math.Min(air.Density, 1.3) * deltaTime);
        wreck.Rotation = SpaceMath.Integrate(wreck.Rotation, wreck.Spin, deltaTime);

        if (altitude > 12_000) {

            return;

        }

        Look(wreck, body);

        var axes = doubleQuat.Conjugate(wreck.Rotation) * up;
        var reach = Math.Abs(axes.X) * wreck.Half.X + Math.Abs(axes.Y) * wreck.Half.Y + Math.Abs(axes.Z) * wreck.Half.Z;
        var under = wreck.Position.Length() - body.Radius - wreck.Ground - reach * 0.8;

        if (under > 0) {

            return;

        }

        var fall = -double3.Dot(wreck.Velocity, up);

        if (wreck.Struck <= 0) {

            wreck.Struck = Math.Max(wreck.Velocity.Length(), 0.1);
            wreck.StruckAt = time;

        }

        if (wreck.Wet) {

            wreck.Afloat = true;
            wreck.Burning = Math.Min(wreck.Burning, 1);

            return;

        }

        wreck.Position -= up * under;

        var along = wreck.Velocity + up * fall;

        if (fall > 0) {

            var drag = Math.Min(Scrape * fall * (1 + Bounce) + Scrape * 9.8 * deltaTime, along.Length());

            along -= double3.NormalizeOrZero(along) * drag;
            wreck.Velocity = along + up * (fall > 1.5 ? fall * Bounce : 0);

            // Rolls the way it slides.
            wreck.Spin = wreck.Spin * 0.55 + double3.Cross(up, along) / Math.Max(wreck.Size, 0.5) * 0.45;

        }

        // What stands on an edge falls over onto its flattest side.
        var flat = wreck.Half.X <= wreck.Half.Y && wreck.Half.X <= wreck.Half.Z ? double3.UnitX : wreck.Half.Y <= wreck.Half.Z ? double3.UnitY : double3.UnitZ;
        var face = wreck.Rotation * flat;

        face = double3.Dot(face, up) < 0 ? -face : face;

        var tip = double3.Cross(face, up);

        wreck.Spin += tip * (6 / Math.Max(Math.Sqrt(wreck.Size), 1) * deltaTime);
        wreck.Spin *= Math.Exp(-2.5 * deltaTime);
        wreck.Resting = wreck.Velocity.Length() < 0.4 && wreck.Spin.Length() < 0.12 && time - wreck.StruckAt > 1.5;

    }

    // The surface under a piece: the ground, the sea, or a pad.
    private void Look(Wreck wreck, CelestialBody body) {

        if ((wreck.Position - wreck.Looked).Length() < LookAgain) {

            return;

        }

        wreck.Looked = wreck.Position;

        var ground = body.GroundHeight(wreck.Position);

        wreck.Wet = ground - body.SurfaceHeight(wreck.Position) > 0.5;

        var spot = (LandingSpot?)PadAt(body.Index, wreck.Position) ?? DeckAt(body.Index, wreck.Position);

        if (spot?.SurfaceBelow(spot.ToPad(wreck.Position)) is { } level && level + spot.Center.Length() - body.Radius is var top && top > ground) {

            ground = top;
            wreck.Wet = false;

        }

        wreck.Ground = ground;

    }

    private static void Sink(Wreck wreck, double deltaTime) {

        var up = double3.Normalize(wreck.Position);
        var speed = wreck.Velocity.Length();
        var slow = 1 / (1 + SeaDrag / Math.Max(wreck.Size, 1) * deltaTime * 0.1 * Math.Max(speed, 1));

        // Whole rings hold air for a while; torn plates go straight down.
        var rate = wreck.Kind == WreckKind.Shell && wreck.Half.X > 1 ? SinkRate : SinkRate * 18;

        wreck.Velocity *= slow;
        wreck.Spin *= Math.Exp(-1.5 * deltaTime);
        wreck.Sunk += rate * deltaTime;
        wreck.Velocity -= up * (double3.Dot(wreck.Velocity, up) * (1 - slow));
        wreck.Position += (wreck.Velocity - up * rate) * deltaTime;
        wreck.Rotation = SpaceMath.Integrate(wreck.Rotation, wreck.Spin, deltaTime);

    }

}
