using System.Numerics;

namespace FullThrust.ModelGen.Vehicles;

// The orbiter's outline across one station, by the angle round the payload bay's middle from straight up to starboard.
public sealed class HullProfile {

    private const int Bins = 360;

    private const float Middle = -0.5f;

    // The wings are left out.
    private const float Half = 2.75f;

    private readonly float[] _radii = new float[Bins];

    public HullProfile(Scan scan, float y) {

        for (var i = 0; i < scan.Corners.Length; i++) {

            var (a, b) = (scan.Points[scan.Corners[i]], scan.Points[scan.Corners[i % 3 == 2 ? i - 2 : i + 1]]);

            if (a.Y < y == b.Y < y) {

                continue;

            }

            var p = Vector3.Lerp(a, b, (y - a.Y) / (b.Y - a.Y));

            if (MathF.Abs(p.Z) > Half) {

                continue;

            }

            var (angle, radius) = Around(p);
            var bin = Slot((int)MathF.Floor(angle * Bins / MathF.Tau));

            _radii[bin] = MathF.Max(_radii[bin], radius);

        }

        var known = Enumerable.Range(0, Bins).Where(i => _radii[i] > 0).ToArray();
        var filled = new float[Bins];

        for (var i = 0; i < Bins; i++) {

            var before = known.LastOrDefault(k => k <= i, known[^1] - Bins);
            var after = known.FirstOrDefault(k => k >= i, known[0] + Bins);

            filled[i] = float.Lerp(_radii[Slot(before)], _radii[Slot(after)], after == before ? 0 : (float)(i - before) / (after - before));

        }

        _radii = filled;

    }

    private static int Slot(int bin) => (bin % Bins + Bins) % Bins;

    public float Radius(float angle) {

        var at = angle * Bins / MathF.Tau - 0.5f;
        var low = (int)MathF.Floor(at);

        return float.Lerp(_radii[Slot(low)], _radii[Slot(low + 1)], at - low);

    }

    public static (float Angle, float Radius) Around(Vector3 p) => (MathF.Atan2(p.Z, Middle - p.X), new Vector2(p.X - Middle, p.Z).Length());

    public static Vector3 Around(float angle, float radius, float y) => new(Middle - radius * MathF.Cos(angle), y, radius * MathF.Sin(angle));

}
