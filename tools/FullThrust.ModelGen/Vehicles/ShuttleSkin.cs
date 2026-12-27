using System.Numerics;

namespace FullThrust.ModelGen.Vehicles;

// A stretch along y and across z, whose sides may draw in by `Taper` over its last metre.
public readonly record struct Stretch(float Aft, float Fore, float Left, float Right, float Taper = 0) {

    public Stretch Wider(float by) => new(Aft - by, Fore + by, Left - by, Right + by, Taper);

    public float Drawn(float y) => Taper * Math.Clamp(y - Fore + 1, 0, 1);

    // How far inside its nearest edge a spot lies.
    public float Inside(Vector3 p) => MathF.Min(MathF.Min(p.Y - Aft, Fore - p.Y), MathF.Min(p.Z - Left, Right - p.Z) - Drawn(p.Y));

}

// The belly's smooth shape over a stretch, by a surface of the fourth order through the scan about `hole`.
public sealed class SkinFit {

    private const int Order = 4;
    private const int Terms = (Order + 1) * (Order + 2) / 2;

    private readonly double[] _shares = new double[Terms];
    private readonly Vector2 _middle;
    private readonly Vector2 _size;

    public SkinFit(Scan scan, Stretch all, Stretch? hole) {

        _middle = new Vector2(all.Aft + all.Fore, all.Left + all.Right) / 2;
        _size = new Vector2(all.Fore - all.Aft, all.Right - all.Left) / 2;

        var near = new List<(Vector3 Middle, float Area)>();

        for (var i = 0; i < scan.Corners.Length; i += 3) {

            var (a, b, c) = (scan.Points[scan.Corners[i]], scan.Points[scan.Corners[i + 1]], scan.Points[scan.Corners[i + 2]]);
            var middle = (a + b + c) / 3;
            var normal = Vector3.Cross(b - a, c - a);
            var area = normal.Length();

            if (middle.X > 1.9f && all.Inside(middle) > 0 && !(hole?.Inside(middle) > 0) && normal.X > 0.7f * area) {

                near.Add((middle, area));

            }

        }

        // Hinges, frames and the other side of thin sheets fall out round by round.
        foreach (var limit in new[] { 9, 0.12f, 0.05f, 0.03f, 0.02f, 0.015f }) {

            Solve(near.Where(n => limit > 1 || MathF.Abs(Height(n.Middle.Y, n.Middle.Z) - n.Middle.X) < limit));

        }

    }

    public float Height(float y, float z) {

        Span<double> terms = stackalloc double[Terms];

        Fill(terms, y, z);

        var sum = 0.0;

        for (var i = 0; i < Terms; i++) {

            sum += terms[i] * _shares[i];

        }

        return (float)sum;

    }

    public Vector3 Normal(float y, float z) {

        const float Step = 0.02f;

        return Vector3.Normalize(new Vector3(1, (Height(y - Step, z) - Height(y + Step, z)) / (2 * Step), (Height(y, z - Step) - Height(y, z + Step)) / (2 * Step)));

    }

    private void Fill(Span<double> terms, float y, float z) {

        var (v, w) = ((y - _middle.X) / (double)_size.X, (z - _middle.Y) / (double)_size.Y);
        var at = 0;

        for (var i = 0; i <= Order; i++) {

            for (var j = 0; i + j <= Order; j++) {

                terms[at++] = Math.Pow(v, i) * Math.Pow(w, j);

            }

        }

    }

    private void Solve(IEnumerable<(Vector3 Middle, float Area)> near) {

        var rows = new double[Terms, Terms + 1];
        Span<double> terms = stackalloc double[Terms];

        foreach (var (p, area) in near) {

            Fill(terms, p.Y, p.Z);

            for (var i = 0; i < Terms; i++) {

                for (var j = 0; j < Terms; j++) {

                    rows[i, j] += area * terms[i] * terms[j];

                }

                rows[i, Terms] += area * terms[i] * p.X;

            }

        }

        for (var i = 0; i < Terms; i++) {

            var best = Enumerable.Range(i, Terms - i).MaxBy(r => Math.Abs(rows[r, i]));

            for (var j = 0; j <= Terms; j++) {

                (rows[i, j], rows[best, j]) = (rows[best, j], rows[i, j]);

            }

            for (var r = 0; r < Terms; r++) {

                var share = r == i ? 0 : rows[r, i] / rows[i, i];

                for (var j = i; share != 0 && j <= Terms; j++) {

                    rows[r, j] -= share * rows[i, j];

                }

            }

        }

        for (var i = 0; i < Terms; i++) {

            _shares[i] = rows[i, Terms] / rows[i, i];

        }

    }

}

// Where the museum's open doors spoiled the belly: the hole itself, the skin about it that is laid anew, and the clean skin `Shift` away that both are painted from.
public sealed class Opening {

    private const float Blend = 0.08f;

    public readonly Stretch Hole;
    public readonly Stretch Ring;

    private readonly Vector3 _shift;
    private readonly SkinFit _here;
    private readonly SkinFit _there;
    private readonly List<(Vector2 At, Vector3 Gain)> _gains = [];

    public Opening(Scan scan, SurfaceBaker baker, Stretch hole, Stretch ring, Vector3 shift) {

        (Hole, Ring, _shift) = (hole, ring, shift);
        _here = new SkinFit(scan, ring.Wider(0.5f), hole.Wider(0.05f));
        _there = new SkinFit(scan, new Stretch(ring.Aft + shift.Y, ring.Fore + shift.Y, ring.Left + shift.Z, ring.Right + shift.Z).Wider(0.1f), null);

        const int Steps = 12;

        // The two stretches do not lie in the same light, so the colour is matched all round.
        for (var i = 0; i <= Steps; i++) {

            var edge = ring.Wider(0.1f);
            var (y, z) = (float.Lerp(edge.Aft, edge.Fore, (float)i / Steps), float.Lerp(edge.Left, edge.Right, (float)i / Steps));

            foreach (var (atY, atZ) in new[] { (y, edge.Left), (y, edge.Right), (edge.Aft, z), (edge.Fore, z) }) {

                if (Mean(baker, _here, atY, atZ) is { } a && Mean(baker, _there, atY + shift.Y, atZ + shift.Z) is { } b) {

                    _gains.Add((new Vector2(atY, atZ), a / b));

                }

            }

        }

        // Shadows and seals by the edge would tint what is brought over.
        var middle = _gains.Select(g => g.Gain.Y).Order().ElementAt(_gains.Count / 2);

        _gains.RemoveAll(g => MathF.Abs(g.Gain.Y / middle - 1) > 0.25f || MathF.Abs(g.Gain.X / g.Gain.Z - 1) > 0.15f);

    }

    public Vector3 At(float y, float z, float inward) => new(_here.Height(y, z) - inward, y, z);

    // The scan's spot, how its slope turns into the one here, its colour's gain and its share against what is here.
    public (Vector3 At, Vector3 Normal, Quaternion Turn, Vector3 Gain, float Share)? Source(Vector3 p, Vector3 normal) {

        var inside = Ring.Inside(p) + Blend;

        if (inside <= 0 || normal.X < 0.7f || MathF.Abs(p.X - _here.Height(p.Y, p.Z)) > 0.04f) {

            return null;

        }

        var (y, z) = (p.Y + _shift.Y, p.Z + _shift.Z);
        var (from, to) = (_there.Normal(y, z), _here.Normal(p.Y, p.Z));
        var axis = Vector3.Cross(from, to);
        var turn = Quaternion.Normalize(new Quaternion(axis, 1 + Vector3.Dot(from, to)));
        var (gain, all) = (Vector3.Zero, 0f);

        foreach (var (at, value) in _gains) {

            var weight = 1 / (Vector2.DistanceSquared(at, new Vector2(p.Y, p.Z)) + 0.15f);

            gain += value * weight;
            all += weight;

        }

        return (new Vector3(_there.Height(y, z), y, z), from, turn, gain / all, Math.Min(inside / Blend, 1));

    }

    // The middle colour of a few about a spot, for single tiles differ much.
    private static Vector3? Mean(SurfaceBaker baker, SkinFit skin, float y, float z) {

        var found = new List<Vector3>();

        for (var i = -3; i <= 3; i++) {

            for (var j = -3; j <= 3; j++) {

                var (atY, atZ) = (y + i * 0.05f, z + j * 0.05f);

                if (baker.Color(new Vector3(skin.Height(atY, atZ), atY, atZ), Vector3.UnitX, 0.03f) is { Y: < 120 } color) {

                    found.Add(color);

                }

            }

        }

        if (found.Count < 20) {

            return null;

        }

        found.Sort((a, b) => a.Y.CompareTo(b.Y));

        var middle = found.GetRange(found.Count / 4, found.Count / 2);

        return middle.Aggregate(Vector3.Zero, (s, c) => s + c) / middle.Count;

    }

}
