using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Flight;

// A strip seen from the end it is landed on: its middle is that end's threshold, x along the way a craft rolls, y up, z to the right.
public sealed class Runway : LandingSpot {

    private readonly double _radius;

    public Runway(CelestialBody body, TerrainSite site, RunwayData data, bool reverse) : this(body.Index, body.Radius + site.Height + data.Height, data, reverse) { }

    private Runway(int body, double radius, RunwayData data, bool reverse) : this(body, radius, data, reverse, Place(radius, data, reverse)) { }

    private Runway(int body, double radius, RunwayData data, bool reverse, (double3 Center, doubleQuat Frame) place) : base(reverse ? data.Other : data.Name, body, place.Center, place.Frame) {

        _radius = radius;
        Data = data;
        Reverse = reverse;

    }

    public RunwayData Data { get; }

    // Landed on against the strip's own heading.
    public bool Reverse { get; }

    public double Length => Data.Length;

    public double Width => Data.Width;

    public override double RestHeight => 0;

    public override double3 Divert => double3.Zero;

    public override bool Open => true;

    public override double Reach => Data.Length;

    private static (double3 Center, doubleQuat Frame) Place(double radius, RunwayData data, bool reverse) {

        var up = TerrainSites.Direction(data.LatitudeDeg * Math.PI / 180, data.LongitudeDeg * Math.PI / 180);
        var east = double3.Normalize(double3.Cross(double3.UnitY, up));
        var north = double3.Cross(up, east);
        var heading = data.HeadingDeg * Math.PI / 180;
        var ahead = north * Math.Cos(heading) + east * Math.Sin(heading);

        if (reverse) {

            var angle = data.Length / radius;

            (up, ahead) = (up * Math.Cos(angle) + ahead * Math.Sin(angle), up * Math.Sin(angle) - ahead * Math.Cos(angle));

        }

        double4x4 basis;

        basis.X = new double4(ahead, 0);
        basis.Y = new double4(up, 0);
        basis.Z = new double4(double3.Cross(ahead, up), 0);
        basis.W = new double4(0, 0, 0, 1);

        return (up * radius, doubleQuat.Normalize(doubleQuat.CreateFromRotationMatrix(basis)));

    }

    // Of its middle, along its axes.
    public override double3 Offset(Vessel vessel, CelestialSystem system, double time) => Along(system.WorldToBodyFixed(Body, vessel.CenterOfMass, time));

    // Metres down the strip from its threshold and right of its centreline, both along the curved ground, and up from its face.
    public double3 Along(double3 bodyFixed) {

        var local = ToPad(bodyFixed);
        var distance = Math.Sqrt(local.X * local.X + local.Z * local.Z);
        var stretch = distance > 1 ? Math.Atan2(distance, local.Y + _radius) * _radius / distance : 1;

        return new double3(local.X * stretch, bodyFixed.Length() - _radius, local.Z * stretch);

    }

    // A place given like that, fixed to the body.
    public double3 At(double along, double up, double right) {

        var distance = Math.Sqrt(along * along + right * right);
        var angle = distance / _radius;
        var way = distance > 1e-9 ? Frame * new double3(along / distance, 0, right / distance) : Frame * double3.UnitX;

        return (double3.Normalize(Center) * Math.Cos(angle) + way * Math.Sin(angle)) * (_radius + up);

    }

    // Whether a place counts as on it, by its distance along and across.
    public bool Holds(double3 along) => along.X > -Data.Overrun && along.X < Data.Length + Data.Overrun && Math.Abs(along.Z) < Data.Width / 2 + Data.Shoulder;

    public override double? SurfaceBelow(double3 local) => Holds(local) ? -(local.X * local.X + local.Z * local.Z) / (2 * _radius) : null;

}
