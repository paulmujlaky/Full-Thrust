using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Game.Flight;

namespace FullThrust.Game.Controls;

// Carries the camera over from one way of looking to the next, whatever the distance between the two.
public sealed class CameraGlide(FlightController flight, CelestialSystem system) {

    // Real seconds it takes at least and at most, and what each factor of e between the distances adds.
    private const double ShortestTime = 0.8;
    private const double LongestTime = 1.5;
    private const double ScaleTime = 0.08;

    // What the camera is placed by; another of any of these moves it all at once.
    private readonly record struct Aim(int Target, bool Middle, FlightView View, Vessel? Vessel, double Reach, bool Lost);

    private readonly record struct Pose(double3 Position, doubleQuat Rotation, double Fov);

    private Aim? _aim;

    // As last shown, from the vessel's origin and from the ground.
    private Pose _byVessel;
    private (int Body, double3 Position) _byGround;

    private Pose _from;
    private double _elapsed;
    private double _time;

    // Moves the camera to where it is on its way to where it was just placed; returns whether it is under way.
    public bool Update(CameraController controller, FlightView view, bool hidden, double seconds, double time) {

        var camera = controller.Camera;
        var vessel = flight.Simulation.Focus;
        var point = flight.FocusPoint;
        var aim = new Aim(controller.TargetIndex, controller.Middle is not null, view, vessel, vessel?.Reach ?? 0, flight.Lost is not null);

        if (_aim is { } last && last != aim && !hidden) {

            var shown = last.Vessel is { } old && flight.Simulation.Vessels.Contains(old) ? old.Position + _byVessel.Position
                : system.BodyFixedToWorld(_byGround.Body, _byGround.Position, time).Position;

            _from = _byVessel with { Position = shown - point };
            _elapsed = 0;
            _time = Math.Clamp(ShortestTime + ScaleTime * Math.Abs(Math.Log(Far(camera.Position - point) / Far(_from.Position))), ShortestTime, LongestTime);

        } else if (hidden) {

            _elapsed = _time;

        }

        _aim = aim;
        _elapsed = Math.Min(_elapsed + Math.Min(seconds, 0.05), _time);

        var gliding = _elapsed < _time;

        if (gliding) {

            Blend(camera, point, _elapsed / _time);

        }

        Keep(camera, time);

        return gliding;

    }

    // Takes it as shown after all, once something else has moved it.
    public void Keep(Camera camera, double time) {

        var body = system.DominantBodyAt(camera.Position, time).Index;

        _byVessel = new Pose(camera.Position - (flight.Simulation.Focus?.Position ?? double3.Zero), camera.Rotation, camera.VerticalFov);
        _byGround = (body, system.WorldToBodyFixed(body, camera.Position, time));

    }

    // Round the point and out from it by equal shares, so that what was in the middle stays there.
    private void Blend(Camera camera, double3 point, double share) {

        share = share * share * share * (share * (share * 6 - 15) + 10);

        var to = camera.Position - point;
        var (near, far) = (Far(_from.Position), Far(to));
        var turn = SpaceMath.FromTo(double3.Normalize(_from.Position), double3.Normalize(to));
        var turned = Between(doubleQuat.Identity, turn, share);
        var rotation = Between(_from.Rotation, doubleQuat.Normalize(doubleQuat.Conjugate(turn) * camera.Rotation), share);

        camera.Position = point + turned * double3.Normalize(_from.Position) * (near * Math.Pow(far / near, share));
        camera.Rotation = doubleQuat.Normalize(turned * rotation);
        camera.VerticalFov = (float)(_from.Fov * Math.Pow(camera.VerticalFov / _from.Fov, share));

    }

    private static double Far(double3 offset) => Math.Max(offset.Length(), 0.1);

    // The short way round.
    private static doubleQuat Between(doubleQuat from, doubleQuat to, double share) {

        var along = from.X * to.X + from.Y * to.Y + from.Z * to.Z + from.W * to.W;

        return doubleQuat.Normalize(doubleQuat.Slerp(from, along < 0 ? new doubleQuat(-to.X, -to.Y, -to.Z, -to.W) : to, share));

    }

}
