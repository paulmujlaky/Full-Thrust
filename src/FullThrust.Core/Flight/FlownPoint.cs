using Brutal.Numerics;

namespace FullThrust.Core.Flight;

// A place a vessel came by, over the turning body, and the one before it. Stages that part share the way they came together.
public sealed class FlownPoint {

    // Metres and seconds between two of them, the bend in radians that needs another sooner, and how many are kept.
    private const double Least = 10;
    private const double Longest = 10;
    private const double Bend = 0.01;
    private const int Most = 4096;

    private readonly int _count;

    private FlownPoint(int body, double3 position, double time, FlownPoint? before) {

        (Body, Position, Time, Before) = (body, position, time, before);
        _count = (before?._count ?? 0) + 1;

        if (_count % Most == 0) {

            Cut();

        }

    }

    public int Body { get; }

    public double3 Position { get; }

    public double Time { get; }

    public FlownPoint? Before { get; private set; }

    // The way as it is once the vessel has come to a place, which only counts if the line needs it.
    public static FlownPoint Extend(FlownPoint? last, int body, double3 position, double time) {

        if (last is null || last.Body != body) {

            return new FlownPoint(body, position, time, last);

        }

        var step = position - last.Position;
        var length = step.Length();

        if (length < Least) {

            return last;

        }

        if (time - last.Time < Longest && last.Before is { } before && before.Body == body) {

            var way = last.Position - before.Position;

            if (double3.Cross(way, step).Length() < Bend * way.Length() * length && double3.Dot(way, step) > 0) {

                return last;

            }

        }

        return new FlownPoint(body, position, time, last);

    }

    private void Cut() {

        var point = this;

        for (var i = 0; i < Most && point.Before is { } before; i++) {

            point = before;

        }

        point.Before = null;

    }

}
