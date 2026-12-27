using Brutal.Numerics;

namespace FullThrust.Core.Orbits;

// The conic from one place to another in a given time.
public static class Lambert {

    // Velocities at both ends, going round the way `normal` points; null where the two lie on one line through the middle or no such way is found.
    public static (double3 Leave, double3 Arrive)? Solve(double3 from, double3 to, double seconds, double mu, double3 normal) {

        var r1 = from.Length();
        var r2 = to.Length();
        var cosine = Math.Clamp(double3.Dot(from, to) / (r1 * r2), -1, 1);
        var angle = Math.Acos(cosine);

        if (double3.Dot(double3.Cross(from, to), normal) < 0) {

            angle = 2 * Math.PI - angle;

        }

        var a = Math.Sin(angle) * Math.Sqrt(r1 * r2 / (1 - Math.Cos(angle)));

        if (Math.Abs(a) < 1e-3 * Math.Sqrt(r1 * r2) || seconds <= 0) {

            return null;

        }

        var low = -4 * Math.PI * Math.PI * 4;
        var high = 4 * Math.PI * Math.PI;
        var y = 0.0;

        for (var i = 0; i < 100; i++) {

            var z = (low + high) / 2;

            KeplerPropagator.Stumpff(z, out var c, out var s);
            y = r1 + r2 + a * (z * s - 1) / Math.Sqrt(c);

            if (y < 0) {

                low = z;

                continue;

            }

            var chi = Math.Sqrt(y / c);
            var time = (chi * chi * chi * s + a * Math.Sqrt(y)) / Math.Sqrt(mu);

            if (time < seconds) {

                low = z;

            } else {

                high = z;

            }

        }

        if (y <= 0 || high - low > 1e-6) {

            return null;

        }

        var f = 1 - y / r1;
        var g = a * Math.Sqrt(y / mu);
        var gDot = 1 - y / r2;

        return ((to - from * f) / g, (to * gDot - from) / g);

    }

}
