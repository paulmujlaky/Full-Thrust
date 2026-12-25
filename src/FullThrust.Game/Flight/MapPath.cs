using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Flight.Guidance;

namespace FullThrust.Game.Flight;

// The way ahead of a vessel with its engines off, laid over the ground as it is now, and what it takes to frame it from the side.
public sealed class MapPath {

    // Metres about the middle that are always in the picture, so a short hop is not looked at from inside it.
    private const double LeastReach = 5000;

    // Share of the reach it must run over the ground to have a side.
    private const double LeastRun = 0.5;

    private readonly double3[] _points = new double3[FallPredictor.PathPoints];

    private int _count;

    // In the world, from the vessel on.
    public ReadOnlySpan<double3> Points => _points.AsSpan(0, _count);

    public bool Lands { get; private set; }

    public double3 Middle { get; private set; }
    public double Reach { get; private set; }

    // Radians from east to north that it runs, or half a turn from that: a stage that turns back keeps its side.
    public double Heading { get; private set; }

    public void Update(CelestialSystem system, Vessel vessel, double time) {

        var body = system[vessel.Environment.Body];
        var frame = system.StateAt(body.Index, time);
        var shape = vessel.Guide.Shape.Mass > 0 ? vessel.Guide.Shape : FallPredictor.EndFirst(vessel);
        var fall = FallPredictor.Run(body, vessel.CenterOfMass - frame.Position, vessel.Velocity - frame.Velocity, time, 0, shape, _points);
        var turn = body.RotationAt(time);

        var least = new double3(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);
        var most = -least;

        _count = fall.Points;
        Lands = fall.Landed;

        for (var i = 0; i < _count; i++) {

            var point = turn * _points[i];

            least = double3.Min(least, point);
            most = double3.Max(most, point);

            _points[i] = frame.Position + point;

        }

        var middle = (least + most) * 0.5;

        Middle = frame.Position + middle;
        Reach = Math.Max((most - least).Length() * 0.5, LeastReach);

        var up = double3.Normalize(middle);
        var east = double3.Normalize(double3.Cross(double3.UnitY, up));
        var run = _points[_count - 1] - _points[0];
        var x = double3.Dot(run, east);
        var y = double3.Dot(run, double3.Cross(up, east));

        if (Math.Sqrt(x * x + y * y) > Reach * LeastRun) {

            Heading += Math.IEEERemainder(Math.Atan2(y, x) - Heading, Math.PI);

        }

    }

}
