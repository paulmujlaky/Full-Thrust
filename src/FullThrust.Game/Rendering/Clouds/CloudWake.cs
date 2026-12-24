using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Game.Rendering.Weather;

namespace FullThrust.Game.Rendering.Clouds;

// The tunnels craft leave through cloud: hot exhaust and the air dragged along dry them out, and turbulence widens them until cloud closes in again.
public sealed class CloudWake {

    private const double Lowest = 150;
    private const double Highest = 17000;
    private const double SlowestCut = 25;

    // Between nodes, which are joined by straight tunnels.
    private const double Spacing = 260;

    private const double Lifetime = 420;
    private const double Closing = 180;

    private readonly record struct Node(int Craft, double3 Position, double Time, double Size, bool Starts);

    private readonly List<Node> _nodes = new(WakeVectors.Count);

    public void Clear() => _nodes.Clear();

    // position from the centre of the turning body; size is the craft's own width in metres.
    public void Follow(int craft, double3 position, double altitude, double airSpeed, double size, double time) {

        if (altitude is < Lowest or > Highest || airSpeed < SlowestCut) {

            return;

        }

        var last = _nodes.FindLastIndex(n => n.Craft == craft);
        var gap = last < 0 ? double.MaxValue : (position - _nodes[last].Position).Length();

        if (gap < Spacing) {

            return;

        }

        if (_nodes.Count == WakeVectors.Count) {

            _nodes.RemoveAt(0);

        }

        _nodes.Add(new Node(craft, position, time, size, gap > 8 * Spacing));

    }

    // Carries the tunnels with the wind, and drops those that have closed.
    public void Drift(double3 wind, double seconds, double time) {

        _nodes.RemoveAll(n => time - n.Time > Lifetime || time < n.Time);

        for (var i = 0; i < _nodes.Count; i++) {

            _nodes[i] = _nodes[i] with { Position = _nodes[i].Position + wind * seconds };

        }

    }

    public int Fill(ref WakeVectors wake, Func<double3, float3> toLocal, double time) {

        for (var i = 0; i < _nodes.Count; i++) {

            var node = _nodes[i];
            var age = time - node.Time;

            // A turbulent plume widens as the cube root of time, from several widths of the craft.
            var radius = (3 * node.Size + 26 * Math.Cbrt(age)) * Math.Clamp((Lifetime - age) / Closing, 0, 1);
            var joined = i > 0 && !node.Starts && _nodes[i - 1].Craft == node.Craft;

            wake[i] = new float4(toLocal(node.Position), (float)Math.Max(radius, 1) * (joined ? 1 : -1));

        }

        return _nodes.Count;

    }

}
