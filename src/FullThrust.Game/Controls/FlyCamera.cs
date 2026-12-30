using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Space;
using FullThrust.Core.Terrain;
using FullThrust.Game.Platform;

namespace FullThrust.Game.Controls;

// A camera flown freely over a body: held in the body-fixed frame so the ground stays put under it as the body turns.
public sealed class FlyCamera {

    // Metres kept between the eye and the ground.
    private const double Clearance = 1.5;

    private readonly CelestialSystem _system;

    private int _body;
    private double3 _position;

    public FlyCamera(CelestialSystem system) {

        _system = system;

    }

    // Radians from north towards east, and above the horizon.
    public double Heading { get; set; }

    public double Pitch { get; set; }

    // Scales the altitude-proportional speed; the wheel steps it.
    public double SpeedScale { get; set; } = 1;

    public double LookSensitivity { get; set; } = 0.0035;

    public int Body => _body;

    // Latitude and longitude in degrees, height in metres above the ground.
    public void Place(CelestialBody body, double latitude, double longitude, double height) {

        _body = body.Index;

        var direction = CelestialSystem.BodyFixedPoint(body, latitude * Math.PI / 180, longitude * Math.PI / 180, 0) / body.Radius;
        var ground = body.Terrain?.GroundHeight(direction) ?? 0;

        _position = direction * (body.Radius + ground + height);

    }

    // Starts where another camera is, looking the same way.
    public void Take(Camera camera, double universalTime) {

        var body = _system.DominantBodyAt(camera.Position, universalTime);

        _body = body.Index;
        _position = _system.WorldToBodyFixed(_body, camera.Position, universalTime);

        var forward = doubleQuat.Conjugate(body.RotationAt(universalTime)) * camera.Forward;
        var up = double3.Normalize(_position);
        var east = East(up);

        Heading = Math.Atan2(double3.Dot(forward, east), double3.Dot(forward, double3.Cross(up, east)));
        Pitch = Math.Clamp(Math.Asin(Math.Clamp(double3.Dot(forward, up), -1, 1)), -1.55, 1.55);

    }

    public void Update(InputState input, Camera camera, double seconds, double universalTime) {

        var looking = input.IsDown(GlfwMouseButton.Right);

        input.SetMouseCaptured(looking);

        if (looking) {

            var delta = input.MouseDelta;

            Heading += delta.X * LookSensitivity;
            Pitch = Math.Clamp(Pitch - delta.Y * LookSensitivity, -1.55, 1.55);

        }

        if (input.Scroll != 0) {

            SpeedScale = Math.Clamp(SpeedScale * Math.Pow(1.25, input.Scroll), 0.01, 100);

        }

        var body = _system[_body];
        var up = double3.Normalize(_position);
        var east = East(up);
        var north = double3.Cross(up, east);
        var level = north * Math.Cos(Heading) + east * Math.Sin(Heading);
        var forward = level * Math.Cos(Pitch) + up * Math.Sin(Pitch);
        var right = double3.Cross(level, up);

        var altitude = Altitude(body);
        // Speed grows with height, so a few seconds always cover about what is in view.
        var speed = Math.Clamp(altitude, 4, 5e6) * SpeedScale * (input.IsDown(GlfwKey.LeftShift) ? 5 : 1) * (input.IsDown(GlfwKey.LeftControl) ? 0.2 : 1);
        var move = forward * input.Axis(GlfwKey.S, GlfwKey.W) + right * input.Axis(GlfwKey.A, GlfwKey.D) + up * input.Axis(GlfwKey.Q, GlfwKey.E);

        if (move != double3.Zero) {

            _position += double3.Normalize(move) * (speed * seconds);

        }

        KeepAboveGround(body);
        Rebase(universalTime);

        body = _system[_body];

        var state = _system.BodyFixedToWorld(_body, _position, universalTime);
        var rotation = body.RotationAt(universalTime);

        up = double3.Normalize(_position);
        east = East(up);
        north = double3.Cross(up, east);
        forward = (north * Math.Cos(Heading) + east * Math.Sin(Heading)) * Math.Cos(Pitch) + up * Math.Sin(Pitch);

        camera.Position = state.Position;
        camera.Rotation = OrbitCameraRig.LookRotation(rotation * forward, rotation * up);

    }

    private double Altitude(CelestialBody body) {

        var direction = double3.Normalize(_position);

        return _position.Length() - body.Radius - (body.Terrain?.GroundHeight(direction) ?? 0);

    }

    private void KeepAboveGround(CelestialBody body) {

        var altitude = Altitude(body);

        if (altitude < Clearance) {

            _position += double3.Normalize(_position) * (Clearance - altitude);

        }

    }

    // Hands the camera to whichever body's sphere of influence it has flown into.
    private void Rebase(double universalTime) {

        var world = _system.BodyFixedToWorld(_body, _position, universalTime).Position;
        var dominant = _system.DominantBodyAt(world, universalTime);

        if (dominant.Index == _body) {

            return;

        }

        _body = dominant.Index;
        _position = _system.WorldToBodyFixed(_body, world, universalTime);

    }

    // Body-fixed east; at the poles any horizontal direction will do.
    private static double3 East(double3 up) {

        var east = double3.Cross(double3.UnitY, up);

        return east.LengthSquared() > 1e-12 ? double3.Normalize(east) : double3.UnitX;

    }

}
