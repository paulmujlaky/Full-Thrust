using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// A fixed chance per cell four radii wide gives N(>D) ~ D^-2, the equilibrium slope of saturated lunar surfaces.
public sealed class CraterField {

    private readonly double _radius;
    private readonly double _largest;
    private readonly double _smallest;
    private readonly double _density;
    private readonly int _seed;

    public CraterField(double bodyRadius, double largest, double smallest, double density, int seed) {

        _radius = bodyRadius;
        _largest = largest;
        _smallest = smallest;
        _density = density;
        _seed = seed;

    }

    // Deepest a crater can cut and highest its rim can stand, for height bounds.
    public double MaxDepth => 0.42 * _largest;

    public double MaxRim => 0.08 * _largest;

    // mare thins the population (younger surface); the eight nearest cells cover every overlap at each scale.
    public void Apply(double3 d, double resolution, double mare, ref double height, ref double feature) {

        var radius = _largest;
        var scale = 0;
        var point = d * _radius;

        while (radius >= _smallest && radius >= resolution * 1.5) {

            var cell = radius * 4;
            var q = point / cell;
            var bx = Math.Floor(q.X - 0.5);
            var by = Math.Floor(q.Y - 0.5);
            var bz = Math.Floor(q.Z - 0.5);
            // Doubled because only about half the candidate centres lie near enough the surface to be kept.
            var density = 2 * _density * (1 - 0.6 * mare);
            // Craters near the mesh resolution fade in rather than pop as the camera approaches.
            var lod = SmoothStep(1.5, 4, radius / resolution);

            for (var corner = 0; corner < 8; corner++) {

                var cx = bx + (corner & 1);
                var cy = by + ((corner >> 1) & 1);
                var cz = bz + ((corner >> 2) & 1);

                var h0 = Hash(cx, cy, cz, scale, 0);

                // Density follows the mare under each point, so a crater on a shore fades out across it rather than ending in a cliff.
                var presence = SmoothStep(0, 0.08, density - h0);

                if (presence <= 0) {

                    continue;

                }

                var centre = new double3(cx + 0.25 + 0.5 * Hash(cx, cy, cz, scale, 1), cy + 0.25 + 0.5 * Hash(cx, cy, cz, scale, 2), cz + 0.25 + 0.5 * Hash(cx, cy, cz, scale, 3)) * cell;

                // Projecting a centre onto the sphere moves it; past a quarter cell the eight-cell search could miss it and cut the crater off.
                if (Math.Abs(centre.Length() - _radius) > 0.25 * cell) {

                    continue;

                }

                var surface = double3.Normalize(centre) * _radius;
                var r = radius * (0.5 + 0.5 * Hash(cx, cy, cz, scale, 4));
                var distance = (point - surface).Length() / r;

                if (distance >= 3) {

                    continue;

                }

                var fresh = Hash(cx, cy, cz, scale, 5);
                // Degradation is skewed: impacts keep softening old craters, so fresh ones are rare at every size.
                var state = fresh * fresh;
                var depth = r * (0.08 + 0.32 * state) * presence * lod;
                var rim = r * (0.012 + 0.06 * state) * presence * lod;

                height += Profile(distance, depth, rim, state);

                var normal = surface / _radius;
                var tangent = double3.Normalize(double3.Cross(Math.Abs(normal.Y) < 0.9 ? double3.UnitY : double3.UnitX, normal));
                var delta = point - surface;
                var angle = Math.Atan2(double3.Dot(delta, double3.Cross(normal, tangent)), double3.Dot(delta, tangent));
                // Only the youngest craters keep bright walls and rays; older ones have weathered into the regolith around them.
                var young = SmoothStep(0.72, 0.97, fresh);
                var spokes = 5 + Math.Floor(13 * Hash(cx, cy, cz, scale, 6));
                var sharpness = 3 + 9 * Hash(cx, cy, cz, scale, 7);
                var reach = 1.3 + 1.2 * Hash(cx, cy, cz, scale, 8);
                var rays = Math.Pow(0.5 + 0.5 * Math.Cos(angle * spokes + 2.4 * Math.Sin(angle * 3 + fresh * 17)), sharpness);
                var walls = SmoothStep(0.45, 0.98, distance) * (1 - SmoothStep(1.0, 1.35, distance));
                var blanket = (0.25 + 0.75 * rays) * SmoothStep(0.82, 1.05, distance) * (1 - SmoothStep(1.0, reach, distance)) * young;

                feature = Math.Max(feature, presence * lod * fresh * (0.2 * (1 - SmoothStep(0.5, 1.0, distance)) + 0.72 * walls * (0.25 + 0.75 * young) + blanket));

            }

            radius *= 0.5;
            scale++;

        }

    }

    // Parabolic bowl with a raised rim; ejecta thins as (r / R)^-3 outside. Degraded craters round off both rim and floor.
    private static double Profile(double x, double depth, double rim, double state) {

        if (x < 1) {

            var bowl = depth * (x * x - 1) + rim * Math.Pow(x, 4 + 8 * state);
            // Infilled floors flatten old bowls.
            var floor = -depth * (0.55 + 0.4 * state);

            return Math.Max(bowl, floor + (bowl - floor) * 0.15);

        }

        var outside = rim * Math.Pow(x, -3 - 2 * state);
        var end = 1 - SmoothStep(2, 3, x);

        return outside * end;

    }

    private double Hash(double x, double y, double z, int scale, int channel) {

        unchecked {

            var h = (ulong)(long)x * 0x9E3779B97F4A7C15UL ^ (ulong)(long)y * 0xC2B2AE3D27D4EB4FUL ^ (ulong)(long)z * 0x165667B19E3779F9UL;

            h ^= (ulong)(scale * 0x27D4EB2F + channel * 0x61C88647 + _seed * 0x3C6EF372);
            h ^= h >> 33;
            h *= 0xFF51AFD7ED558CCDUL;
            h ^= h >> 33;
            h *= 0xC4CEB9FE1A85EC53UL;
            h ^= h >> 33;

            return (h >> 11) * (1.0 / (1UL << 53));

        }

    }

    private static double SmoothStep(double edge0, double edge1, double x) {

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);

        return t * t * (3 - 2 * t);

    }

}
