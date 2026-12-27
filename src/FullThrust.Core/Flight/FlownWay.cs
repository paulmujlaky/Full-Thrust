using System.Runtime.InteropServices;
using Brutal.Numerics;
using FullThrust.Core.Bodies;

namespace FullThrust.Core.Flight;

// The way a vessel came as seen from the middle of a body that does not turn: at most once round it, oldest first.
public sealed class FlownWay {

    private readonly List<double3> _points = [];

    private FlownPoint? _head;
    private int _body = -1;
    private int _start;

    public ReadOnlySpan<double3> Points => CollectionsMarshal.AsSpan(_points)[_start..];

    // Works out only what has been added since the last time.
    public void Update(CelestialSystem system, FlownPoint? head, int body) {

        if (head == _head && body == _body) {

            return;

        }

        var fresh = new List<double3>();
        var point = head;

        for (; point is not null && (point != _head || body != _body); point = point.Before) {

            var place = system[point.Body].RotationAt(point.Time) * point.Position;

            fresh.Add(point.Body == body ? place : place + system.StateAt(point.Body, point.Time).Position - system.StateAt(body, point.Time).Position);

        }

        if (point is null) {

            _points.Clear();

        }

        fresh.Reverse();
        _points.AddRange(fresh);
        (_head, _body) = (head, body);

        var turned = 0.0;

        for (_start = Math.Max(_points.Count - 1, 0); _start > 0 && turned < 2 * Math.PI; _start--) {

            var (one, two) = (_points[_start], _points[_start - 1]);

            turned += Math.Atan2(double3.Cross(one, two).Length(), double3.Dot(one, two));

        }

    }

}
