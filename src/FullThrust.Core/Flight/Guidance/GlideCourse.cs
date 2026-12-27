using Brutal.Numerics;

namespace FullThrust.Core.Flight.Guidance;

// The cone a craft goes round to line up with a runway: a spiral that closes in until it runs along the strip. In the strip's own axes, x down it and z to the right.
public readonly record struct GlideCone(double End, double Hand, double Inner) {

    // Metres of radius at its end, the least it is drawn in to, and metres it is wider for every square degree still to turn (PUB).
    public const double Radius = 4267;
    public const double Least = 1524;
    private const double Spread = 0.02835;

    private const double Degree = Math.PI / 180;

    // Radians past its end that still count as on it.
    private const double Past = 0.26;

    public double RadiusAt(double turn) => Inner + Spread * turn * turn / (Degree * Degree);

    // Where it is with so many radians still to turn.
    public (double X, double Z) Point(double turn) {

        var radius = RadiusAt(turn);

        return (End - radius * Math.Sin(turn), Hand * (Inner - radius * Math.Cos(turn)));

    }

    // Way it runs there, in radians to the right of the strip's.
    public double Heading(double turn) {

        var radius = RadiusAt(turn);
        var closing = 2 * Spread * turn / (Degree * Degree);

        return -Hand * (turn - Math.Atan2(closing, radius));

    }

    // Metres along it from there to its end.
    public double Arc(double turn) {

        var degrees = turn / Degree;

        return (Inner * degrees + Spread / 3 * degrees * degrees * degrees) * Degree;

    }

    // Metres from its axis.
    public double Off(double x, double z) => Math.Sqrt((x - End) * (x - End) + (z - Hand * Inner) * (z - Hand * Inner));

    // Radians left to turn for something beside it, near a guess.
    public double TurnAt(double x, double z, double near) => Near(Math.Atan2(End - x, Inner - Hand * z), near);

    // Radians left to turn where a straight way from a place meets it, near a guess if that is not NaN, and metres to there; false from inside it.
    public bool Tangent(double x, double z, double near, out double turn, out double distance) {

        turn = double.IsNaN(near) ? Math.PI : near;
        distance = 0;

        for (var i = 0; i < 12; i++) {

            var (px, pz) = Point(turn);
            var (dx, dz) = (px - x, pz - z);
            var lean = Heading(turn) + Hand * turn;
            var next = -Hand * (Math.Atan2(dz, dx) - lean);

            distance = Math.Sqrt(dx * dx + dz * dz);
            next = double.IsNaN(near) ? Wrap(next) : Near(next, turn);

            if (Math.Abs(next - turn) < 1e-5) {

                break;

            }

            turn = next;

        }

        return Off(x, z) > RadiusAt(turn);

    }

    // From just short of nothing to just short of a whole turn.
    private static double Wrap(double angle) => angle - Math.Floor((angle + Past) / Math.Tau) * Math.Tau;

    private static double Near(double angle, double near) => angle - Math.Round((angle - near) / Math.Tau) * Math.Tau;

}

// The way down to the runway once in line with it: a steep slope, a pull-up round a circle, and a shallow slope it eases on to. Metres along the strip and over it.
public readonly struct GlideSlope {

    // Radians of the shallow slope, metres before its aim at which the circle gives way to it, how high over it that is, and metres over which that fades (PUB).
    private const double Shallow = 1.5 * Math.PI / 180;
    private const double Before = 1695;
    private const double Over = 9.3;
    private const double Fade = 259;

    private readonly double _ease;
    private readonly double _start;
    private readonly double _radius;
    private readonly double _x;
    private readonly double _y;

    public GlideSlope(double aim, double inner, double angle) {

        Aim = aim;
        Inner = inner;
        Angle = angle;

        _ease = inner - Before;

        var height = Before * Math.Tan(Shallow) + Over;
        var end = Math.Atan(Math.Tan(Shallow) + Over / Fade);

        _radius = Math.Max((height + (_ease - aim) * Math.Tan(angle)) / ((Math.Sin(angle) - Math.Sin(end)) * Math.Tan(angle) - Math.Cos(end) + Math.Cos(angle)), 1000);
        _x = _ease + _radius * Math.Sin(end);
        _y = height + _radius * Math.Cos(end);
        _start = _x - _radius * Math.Sin(angle);

    }

    // Where the steep slope and the shallow one would meet the ground, and the steep one's angle.
    public double Aim { get; }

    public double Inner { get; }

    public double Angle { get; }

    // Metres along the strip at which the pull-up begins.
    public double Pull => _start;

    // Metres up, how that changes with every metre along, and how that changes again.
    public (double Height, double Rise, double Bend) At(double x) {

        if (x < _start) {

            return ((Aim - x) * Math.Tan(Angle), -Math.Tan(Angle), 0);

        }

        if (x < _ease) {

            var down = Math.Sqrt(_radius * _radius - (x - _x) * (x - _x));

            return (_y - down, (x - _x) / down, _radius * _radius / (down * down * down));

        }

        var left = Over * Math.Exp(-(x - _ease) / Fade);

        return ((Inner - x) * Math.Tan(Shallow) + left, -Math.Tan(Shallow) - left / Fade, left / (Fade * Fade));

    }

}

// Height and pressure of the air it should have on the way to the steep slope, by metres left to where that is taken up. The curve is STS-1's, bent to later flights' card further out.
public static class GlideProfile {

    // Metres over the runway at which the steep slope is taken up, and at which the cone ends.
    public const double Handover = 3053.5;
    public const double ConeEnd = 3663;

    // Slope the curve was drawn for, and metres over which another one fades into it.
    private const double Drawn = 0.36397;
    private const double Fade = 8000;

    private static readonly double[] Far = [59_700, 81_900, 102_300, 126_300, 185_300, 252_300, 330_000, 415_000];
    private static readonly double[] High = [20_308, 22_860, 24_690, 26_800, 32_000, 35_700, 39_600, 43_300];

    private static readonly double[] Along = [27_423, 59_700, 81_900, 102_300, 126_300, 185_300, 252_300];
    private static readonly double[] Push = [8618, 10_400, 10_500, 12_200, 12_600, 10_000, 9_100];

    public static (double Height, double Rise) At(double left, double slope) {

        var other = Math.Tan(slope) - Drawn;

        if (left < Far[0]) {

            var ease = left > 0 ? Math.Exp(-left / Fade) : 1;

            return (Handover + (Drawn + other * ease) * left - 1.194609e-6 * left * left - 1.020529e-12 * left * left * left, Drawn + other * ease * (left > 0 ? 1 - left / Fade : 1) - 2.389218e-6 * left - 3.061587e-12 * left * left);

        }

        var i = 0;

        while (i < Far.Length - 2 && left > Far[i + 1]) {

            i++;

        }

        var rise = (High[i + 1] - High[i]) / (Far[i + 1] - Far[i]);

        return (High[i] + rise * (left - Far[i]), rise);

    }

    // Pascals of oncoming air, up to those as it takes up the steep slope.
    public static double Pressure(double left, double final) {

        if (left < Along[0]) {

            return double.Lerp(final, Push[0], Math.Clamp(left / Along[0], -0.1, 1));

        }

        var i = 0;

        while (i < Along.Length - 2 && left > Along[i + 1]) {

            i++;

        }

        return double.Lerp(Push[i], Push[i + 1], Math.Min((left - Along[i]) / (Along[i + 1] - Along[i]), 1));

    }

}
