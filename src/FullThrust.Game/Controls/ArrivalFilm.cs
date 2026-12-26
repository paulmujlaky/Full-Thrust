using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Space;

namespace FullThrust.Game.Controls;

// The way down behind the home page: out of the night in orbit, over the sunrise and on to the launch site.
public sealed class ArrivalFilm {

    private const double Length = 42;

    // The most of a slow frame that is made up for, so that a hitch never shows as a leap.
    private const double LongestStep = 0.05;

    private const double StartHeight = 1_400_000;
    private const double EndHeight = 1000;

    // Metres it stops short of the site, and degrees from north to the site from there.
    private const double EndDistance = 2800;
    private const double EndBearing = 92;

    // Degrees from north that it looks at the end: a little left of the site, which leaves the menu's side of the picture calm.
    private const double EndHeading = 84;

    // Degrees from north and above the horizon at the site: an early morning, so that the night is never far behind.
    private const double SunAzimuth = 108;
    private const double SunHeight = 11;

    // Degrees the sun is behind the Earth as it starts: where the last twilight is too dim for the exposure to open any further.
    private const double Night = 15;

    // How much of the way round the Earth is an orbit's own motion, which dies away; the rest closes in step with the height.
    private const double Drift = 0.5;

    // Degrees it looks below the horizon at the start and at the end, and how much further in between.
    private const double StartBelow = 4;
    private const double EndBelow = 9;
    private const double DipBelow = 8;

    private readonly CelestialSystem _system;
    private readonly CelestialBody _body;

    // All turn with the body: towards the sun, the place it ends over, and the level way it looks there.
    private readonly double3 _sun;
    private readonly double3 _end;
    private readonly double3 _heading;

    // The way round the body from the end back to the start.
    private double3 _axis;
    private double _angle;

    private double _elapsed;

    public ArrivalFilm(CelestialSystem system, CelestialBody body, double latitudeDeg, double longitudeDeg, Random random) {

        _system = system;
        _body = body;

        var site = double3.Normalize(CelestialSystem.BodyFixedPoint(body, Radians(latitudeDeg), Radians(longitudeDeg), 0));
        var ahead = EndDistance / body.Radius;

        _sun = Heading(site, SunAzimuth) * Math.Cos(Radians(SunHeight)) + site * Math.Sin(Radians(SunHeight));
        _end = site * Math.Cos(ahead) - Heading(site, EndBearing) * Math.Sin(ahead);
        _heading = Heading(_end, EndHeading);

        Restart(random);

    }

    // From anywhere along the edge of the night before dawn, so that the night only ever gets shorter.
    public void Restart(Random random) {

        var away = Math.PI / 2 - Horizon(StartHeight) - Radians(Night);
        var side = (random.NextDouble() - 0.5) * Math.PI;

        var midnight = -_sun;
        var toward = double3.Normalize(_end - midnight * double3.Dot(_end, midnight));
        var start = midnight * Math.Cos(away) + (toward * Math.Cos(side) + double3.Cross(midnight, toward) * Math.Sin(side)) * Math.Sin(away);

        _axis = double3.Normalize(double3.Cross(_end, start));
        _angle = Math.Acos(Math.Clamp(double3.Dot(_end, start), -1, 1));
        _elapsed = 0;

    }

    public void Advance(double realSeconds) => _elapsed = Math.Min(_elapsed + Math.Min(realSeconds, LongestStep), Length);

    // Towards the sun of the film, which rises over the site whatever the time is, or a share of the way there from the real one.
    public double3 SunAt(double time, double share) {

        var real = double3.Normalize(_system.Sun.DirectionAt(time));
        var turn = SpaceMath.FromTo(real, _body.RotationAt(time) * _sun);

        return doubleQuat.Slerp(doubleQuat.Identity, turn, share) * real;

    }

    public void Place(Camera camera, double time) {

        var share = _elapsed / Length;
        var eased = share * share * share * (share * (share * 6 - 15) + 10);

        // By equal factors, so that the ground nears at an even pace from any height.
        var height = StartHeight * Math.Pow(EndHeight / StartHeight, eased);
        var left = (1 - Drift) * (height - EndHeight) / (StartHeight - EndHeight) + Drift * Math.Pow(1 - share, 5);
        var turn = _body.RotationAt(time) * doubleQuat.CreateFromAxisAngle(_axis, _angle * left);

        var up = turn * _end;
        var below = Horizon(height) + Radians(StartBelow + (EndBelow - StartBelow) * eased + DipBelow * Math.Sin(Math.PI * eased));

        camera.Position = _system.StateAt(_body.Index, time).Position + up * (_body.Radius + height);
        camera.Rotation = OrbitCameraRig.LookRotation(turn * _heading * Math.Cos(below) - up * Math.Sin(below), up);
        camera.VerticalFov = FlightCameras.ChaseFov;

    }

    // Radians the horizon lies below level.
    private double Horizon(double height) => Math.Acos(_body.Radius / (_body.Radius + height));

    // The level way over a place on the body that lies these degrees from north.
    private static double3 Heading(double3 up, double degrees) {

        var east = double3.Normalize(double3.Cross(double3.UnitY, up));

        return double3.Cross(up, east) * Math.Cos(Radians(degrees)) + east * Math.Sin(Radians(degrees));

    }

    private static double Radians(double degrees) => degrees * Math.PI / 180;

}
