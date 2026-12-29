using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;

namespace FullThrust.Game.Controls;

public enum FlightView {

    Chase,
    Onboard,
    Ground,

}

// Ways of looking at the vessel in flight: from round it, from a camera bolted to it, and from the ground by its pad.
public sealed class FlightCameras {

    public const float ChaseFov = MathF.PI / 3;

    // Heights of the vessel that fit in the ground camera's picture, and the limits of its lens in radians.
    private const double Framing = 2.6;
    private const double NarrowestFov = 0.004;
    private const double WidestFov = 1.1;

    // Radii of the ball at which one watches it go up.
    private const double StandOff = 7.5;

    // Seconds for which a ball counts as what took the vessel.
    private const double Recent = 6;

    private bool _lost;
    private double _ball;
    private double _burst = double.NegativeInfinity;

    // Metres past which it has lost sight of the vessel, and how far under the horizon that may be.
    private const double GroundSight = 400_000;
    private const double LowestSine = -0.01;

    private const double EyeHeight = 2;

    // Heights of the vessel the chase camera starts out from it.
    private const double Closeness = 1.15;

    private readonly FlightSimulation _simulation;
    private readonly CelestialSystem _system;

    private double _size;

    public FlightCameras(FlightSimulation simulation, CelestialSystem system) {

        _simulation = simulation;
        _system = system;

    }

    public FlightView View { get; private set; }

    // The one that is on, as the vessel may be out of sight of that which was chosen.
    public FlightView Seen { get; private set; }

    public double FitDistance => Math.Max(_size > 0 ? _size : _simulation.Focus?.Reach ?? 0, 10) * Closeness;

    // Moves on to the next view the vessel has.
    public void Cycle() {

        do {

            View = (FlightView)(((int)View + 1) % 3);

        } while (View == FlightView.Onboard && Mounted() is null || View == FlightView.Ground && Station() is null);

    }

    public void Reset() => View = FlightView.Chase;

    // Overrides the chase camera's placing if another view is on; `target` is the middle of the vessel.
    public bool Apply(CameraController controller, double3 target, bool lost, double time) {

        var camera = controller.Camera;

        Seen = FlightView.Chase;

        foreach (var blast in _simulation.Blasts) {

            _ball = time - _burst < Recent ? Math.Max(_ball, blast.Radius) : blast.Radius;
            _burst = time;

        }

        if (lost && !_lost && time - _burst < Recent) {

            controller.Rig.Distance = Math.Max(controller.Rig.Distance, _ball * StandOff);

        }

        _lost = lost;

        if (_simulation.Focus is not { } vessel) {

            return false;

        }

        if (!lost) {

            Fit(controller.Rig);

        }

        if (View == FlightView.Onboard && !lost && Mounted() is { } mount) {

            var stage = vessel.Vehicle.Stages[vessel.LowestStage];
            var foot = stage.Origin;
            var from = VehicleDefinition.Vector(mount.Position, "camera position") + foot;
            var to = VehicleDefinition.Vector(mount.Target, "camera target") + foot;

            camera.Position = vessel.Position + vessel.Rotation * from;
            camera.Rotation = OrbitCameraRig.LookRotation(double3.Normalize(vessel.Rotation * (to - from)), vessel.Rotation * VehicleDefinition.Vector(mount.Up, "camera up"));
            camera.VerticalFov = (float)(mount.FovDeg * Math.PI / 180);
            Seen = FlightView.Onboard;

            return true;

        }

        if (View == FlightView.Ground && Station() is { } station) {

            var eye = _system.BodyFixedToWorld(station.Body, station.Point, time).Position;
            var up = double3.Normalize(eye - _system.StateAt(station.Body, time).Position);
            var sight = target - eye;
            var distance = sight.Length();

            if (distance > GroundSight || double3.Dot(sight, up) < distance * LowestSine) {

                return false;

            }

            var zoom = controller.Rig.Distance / Math.Max(_size * Closeness, 1);

            camera.Position = eye;
            camera.Rotation = OrbitCameraRig.LookRotation(sight / distance, up);
            camera.VerticalFov = (float)Math.Clamp(2 * Math.Atan(_size * Framing * zoom * 0.5 / distance), NarrowestFov, WidestFov);
            Seen = FlightView.Ground;

            return true;

        }

        return false;

    }

    // Keeps the player's own zoom for a vessel of another size.
    public void Fit(OrbitCameraRig rig) {

        if (_simulation.Focus is not { IsDebris: false, Reach: > 0 } vessel) {

            return;

        }

        rig.Distance *= _size > 0 ? vessel.Reach / _size : 1;
        _size = vessel.Reach;

    }

    private OnboardCameraData? Mounted() => _simulation.Focus is { IsDebris: false } vessel ? vessel.Vehicle.Stages[vessel.LowestStage].Data.Camera : null;

    private (int Body, double3 Point)? Station() {

        if (_simulation.Focus is not { } vessel || _simulation.Target(vessel) is not { } pad) {

            return null;

        }

        var place = pad is LandingDeck deck ? deck.Lookout : pad is LaunchPad { Data.Camera: { } camera } ? VehicleDefinition.Vector(camera, "pad camera") : null;

        if (place is not { } spot) {

            return null;

        }

        var point = pad.FromPad(spot);
        var body = _system[pad.Body];
        var lowest = body.Radius + body.GroundHeight(point) + EyeHeight;

        return (pad.Body, point * (Math.Max(point.Length(), lowest) / point.Length()));

    }

}
