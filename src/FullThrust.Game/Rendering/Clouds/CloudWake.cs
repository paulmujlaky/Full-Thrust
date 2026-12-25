using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Bodies;
using FullThrust.Game.Rendering.Weather;

namespace FullThrust.Game.Rendering.Clouds;

// The tunnels that craft and their hot exhaust dry out through cloud until it closes in again, and the trails of ice they leave along them in cold air.
public sealed class CloudWake {

    private const double Lowest = 150;
    private const double Highest = 17000;
    private const double SlowestCut = 25;

    // Between nodes, which are joined by straight tunnels.
    private const double Spacing = 260;

    private const double Lifetime = 420;
    private const double Closing = 180;

    // Craft whose trails may reach right up to them at once.
    private const int Heads = 4;

    // Seconds after which the first of the exhaust freezes, and all of it.
    private const double Cooling = 0.3;
    private const double Freezing = 1.1;

    // Metres a second the air slides over itself from one sheet to the next, and the height of a sheet over a radian.
    private const double Shear = 4.5;
    private const double SheetHeight = 520;

    // Ice says for what share of the longest life a trail lasts here, 0 for none; path is how far along the way it lies.
    private readonly record struct Node(int Craft, double3 Position, double Time, double Size, double Altitude, double Ice, double Path, bool Starts);

    private readonly List<Node> _nodes = new(WakeVectors.Count);
    private readonly List<Node> _heads = new(Heads);

    public void Clear() {

        _nodes.Clear();
        _heads.Clear();

    }

    // position from the centre of the turning body; size is the craft's own width in metres.
    public void Follow(int craft, double3 position, double altitude, double airSpeed, double size, double ice, double time) {

        if (altitude is < Lowest or > Highest || airSpeed < SlowestCut) {

            return;

        }

        var last = _nodes.FindLastIndex(n => n.Craft == craft);
        var gap = last < 0 ? double.MaxValue : (position - _nodes[last].Position).Length();
        var starts = gap > 8 * Spacing;
        var node = new Node(craft, position, time, size, altitude, ice, starts ? 0 : _nodes[last].Path + gap, starts);

        if (gap < Spacing) {

            var behind = airSpeed * Cooling;

            // Its trail reaches up to where the exhaust begins to freeze, clear of the flame.
            if (_nodes[last].Ice > 0 && gap > behind && _heads.Count < Heads) {

                _heads.Add(node with { Position = double3.Lerp(position, _nodes[last].Position, behind / gap), Time = time - Cooling, Path = node.Path - behind });

            }

            return;

        }

        if (_nodes.Count == WakeVectors.Count - Heads) {

            _nodes.RemoveAt(0);

        }

        _nodes.Add(node);

    }

    // Carries the tunnels with the clouds and the trails with the wind of their own height, and drops those that have closed.
    public void Drift(double3 wind, double3 low, double3 high, double seconds, double time) {

        _heads.Clear();
        _nodes.RemoveAll(n => time - n.Time > Lifetime || time < n.Time);

        for (var i = 0; i < _nodes.Count; i++) {

            var node = _nodes[i];
            var carried = wind;

            if (node.Ice > 0) {

                var aside = double3.NormalizeOrZero(double3.Cross(node.Position, high - low));
                var slide = Shear * (Math.Sin(node.Altitude / SheetHeight) + 0.6 * Math.Sin(node.Altitude / SheetHeight * 2.3 + 1));

                carried = double3.Lerp(low, high, AirPhysics.SmoothStep(1000, 11000, node.Altitude)) + aside * slide;

            }

            _nodes[i] = node with { Position = node.Position + carried * seconds };

        }

    }

    public int Fill(ref WakeVectors wake, ref WakeVectors trail, Func<double3, float3> toLocal, double time) {

        var count = 0;

        for (var i = 0; i < _nodes.Count; i++) {

            var node = _nodes[i];

            Put(node, i > 0 && !node.Starts && _nodes[i - 1].Craft == node.Craft, ref wake, ref trail);

            foreach (var head in _heads) {

                if (head.Craft == node.Craft && IsNewest(i)) {

                    Put(head, true, ref wake, ref trail);

                }

            }

        }

        return count;

        void Put(in Node node, bool joined, ref WakeVectors wake, ref WakeVectors trail) {

            var age = time - node.Time;

            // A turbulent plume widens as the cube root of time, from several widths of the craft.
            var spread = Math.Cbrt(age);
            var radius = (3 * node.Size + 26 * spread) * Math.Clamp((Lifetime - age) / Closing, 0, 1);
            var width = node.Size + 14 * spread;

            // Its ice thins as it spreads, and the dry air it takes in eats the rest.
            var left = node.Ice > 0 ? Math.Clamp(1 - age / (Lifetime * node.Ice), 0, 1) : 0;
            var depth = (3 + 11 * Math.Exp(-age / 70)) * Math.Sqrt(left) * AirPhysics.SmoothStep(Cooling, Freezing, age);

            wake[count] = new float4(toLocal(node.Position), (float)Math.Max(radius, 1) * (joined ? 1 : -1));
            trail[count] = new float4((float)width, (float)(depth / (2 * width)), (float)node.Path, 0);

            if (depth > 0) {

                trail[0].W = 1;

            }

            count++;

        }

    }

    // Whether a node is the last its craft has left.
    private bool IsNewest(int index) {

        for (var i = index + 1; i < _nodes.Count; i++) {

            if (_nodes[i].Craft == _nodes[index].Craft) {

                return false;

            }

        }

        return true;

    }

}
