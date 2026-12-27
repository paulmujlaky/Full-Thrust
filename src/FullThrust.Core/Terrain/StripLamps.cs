using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// A lamp in the frame of the model it belongs to: x along the way it is landed on, y up, z to the right.
public readonly record struct StripLamp(double3 Place, float3 Color, float Candela) {

    // Where its beam points, and how tight it is: its light falls as the cosine from there to this power, to no less than Spill of it. 0 shines all round.
    public double3 Facing { get; init; }

    public float Focus { get; init; }

    public float Spill { get; init; }

    // Degrees over the horizontal under which it is seen red instead, for lamps that show a slope; 0 for all others.
    public float Glide { get; init; }

    // Metres across.
    public float Size { get; init; }

}

// Where the lamps of runways and aim points stand, both for their models and for what they shine at night.
public static class StripLamps {

    private const double Foot = 0.3048;

    // Between the middles of an aim point's rectangle and triangle, 2,286 and 1,981 m short of the threshold, and its own.
    public const double AimSpread = 152.5;

    // Candela at the middle of the beam (EST, after the classes of FAA AC 150/5345), at the third of five steps, as on a clear night, and a fifth for those that show a slope.
    private const float Edge = 500;
    private const float Center = 250;
    private const float Approach = 1_000;
    private const float Side = 250;
    private const float Threshold = 400;
    private const float End = 125;
    private const float Slope = 6_000;
    private const float Ball = 3_000;

    private static readonly float3 White = new(1, 0.86f, 0.62f);
    private static readonly float3 Amber = new(1, 0.55f, 0.08f);
    private static readonly float3 Red = new(1, 0.05f, 0.02f);
    private static readonly float3 Green = new(0.05f, 1, 0.35f);

    // By the name a structure gives them: "runway" or "aim-point".
    public static List<StripLamp> Of(string set, RunwayData? strip) => set switch {

        "" => [],
        "runway" when strip is not null => Runway(strip),
        "aim-point" => AimPoint(),
        _ => throw new InvalidDataException($"There are no lamps '{set}' for this site."),

    };

    // A place along the curved ground as one in the flat frame of the point it is measured from.
    public static double3 Curved(double x, double y, double z, double radius) {

        var distance = Math.Sqrt(x * x + z * z);
        var angle = distance / radius;
        var share = distance > 1e-9 ? Math.Sin(angle) * (radius + y) / distance : 0;

        // 1 - cos, without the digits that it loses.
        return new double3(x * share, y - 2 * Math.Pow(Math.Sin(angle / 2), 2) * (radius + y), z * share);

    }

    private static List<StripLamp> Runway(RunwayData strip) {

        // Less of the strip than this ahead of who rolls down it, and its edge lamps are amber (PUB).
        const double Last = 2000 * Foot;

        var lamps = new List<StripLamp>();
        var half = strip.Width / 2;
        var gaps = (int)Math.Round(strip.Length / (200 * Foot));

        foreach (var end in new[] { 1, -1 }) {

            void Add(double x, double up, double right, float3 color, float candela, int facing = -1, float spill = 0.05f, float glide = 0, float size = 0.3f) =>
                lamps.Add(new StripLamp(new double3(end > 0 ? x : strip.Length - x, up, end * right), color, candela) { Facing = Beam(end * facing), Focus = 40, Spill = spill, Glide = glide, Size = size });

            for (var i = 1; i < gaps; i++) {

                var x = strip.Length * i / gaps;

                foreach (var wing in new[] { -1, 1 }) {

                    Add(x, 0.15, wing * (half + strip.EdgeLamps), strip.Length - x < Last ? Amber : White, Edge);

                }

            }

            for (var x = (strip.Length - strip.CenterLamps) / 2; strip.CenterLamps > 0 && x <= (strip.Length + strip.CenterLamps) / 2; x += 200 * Foot) {

                Add(x, 0.03, 0, White, Center, size: 0.2f);

            }

            // Green to who comes in over the end, and red to who runs off it.
            for (var i = -12; i <= 12; i++) {

                Add(-3.2, 0.12, i * half / 12, Green, Threshold, spill: 0);
                Add(-2.7, 0.12, i * half / 12, Red, End, facing: 1, spill: 0);

            }

            // Beside the touchdown zone, for a slope of 3 degrees; the nearest to the strip turns white last (PUB).
            for (var i = 0; i < 4; i++) {

                Add(330, 0.3, -(half + strip.Shoulder + 15 + i * 9), White, Slope, spill: 0, glide: 3.5f - i / 3f, size: 0.7f);

            }

            // The Shuttle's own aid for its last 1.5 degrees: a white ball over a red bar, left of either end (PUB).
            for (var i = 0; i < 24; i++) {

                Add(671, 0.6, -(61 + i / 4 * 4.6 + i % 4 * 0.6), Red, Ball / 4, spill: 0);

            }

            for (var i = 0; i < 3; i++) {

                Add(518, 4.6, -(72.5 + i * 0.6), White, Ball, spill: 0);

            }

            // A bar of five every 100 ft, one long bar at 1,000 ft, and red ones either side of the last 900 ft (PUB).
            for (var bar = 1; bar * 100 * Foot <= strip.ApproachLamps + 1; bar++) {

                var x = -bar * 100 * Foot;

                for (var i = -2; i <= 2; i++) {

                    Add(x, 0.12, i * 1.03, White, Approach);

                }

                foreach (var wing in new[] { -1, 1 }) {

                    for (var i = 0; i < (bar < 10 ? 3 : bar == 10 ? 8 : 0); i++) {

                        Add(x, 0.12, wing * ((bar < 10 ? 11 : 4.6) + i * 1.5), bar < 10 ? Red : White, bar < 10 ? Side : Approach);

                    }

                }

            }

        }

        return lamps;

    }

    // Four at each of its two marks, set at 23, 21, 19 and 17 degrees from left to right (PUB).
    private static List<StripLamp> AimPoint() {

        var lamps = new List<StripLamp>();

        foreach (var at in new[] { -AimSpread, AimSpread }) {

            for (var i = 0; i < 4; i++) {

                var angle = 20 * Math.PI / 180;

                lamps.Add(new StripLamp(new double3(at, 0.35, -30 - 12.2 * (3 - i)), White, Slope) { Facing = new double3(-Math.Cos(angle), Math.Sin(angle), 0), Focus = 12, Glide = 23 - 2 * i, Size = 0.8f });

            }

        }

        return lamps;

    }

    // Tilted up along the last of the approach.
    private static double3 Beam(int way) => new(way * Math.Cos(3 * Math.PI / 180), Math.Sin(3 * Math.PI / 180), 0);

}
