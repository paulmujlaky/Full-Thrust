using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// One circle of engines.
public readonly record struct EngineRing(int Count, double Radius);

// Packs any number of round nozzles into circles about an axis.
public static class EngineLayout {

    // Nozzles keep a tenth of their width between them, and may stand this much proud of the hull.
    private const double Pitch = 1.1;
    public const double Overhang = 1.08;

    // Rings from the middle out for nozzles of one width, starting outside whatever already stands within `inside`.
    public static List<EngineRing> Arrange(int count, double exit, double inside = 0) {

        var rings = new List<EngineRing>();
        var pitch = exit * Pitch;
        var left = count;
        var radius = inside > 0 ? inside + pitch / 2 : 0;

        if (inside <= 0) {

            var middle = Middle(count);

            radius = Touching(middle, pitch);
            rings.Add(new EngineRing(middle, radius));
            left -= middle;
            radius += pitch;

        }

        while (left > 0) {

            var room = Math.Max(Room(radius, pitch), 1);
            var next = Room(radius + pitch, pitch);

            // Two rings left to fill share out so that both come out even.
            var here = left <= room ? left : left <= room + next ? Math.Max(left - next, Even(left * room / (room + next))) : room;

            rings.Add(new EngineRing(here, here > 1 ? Math.Max(radius, Touching(here, pitch)) : radius));
            left -= here;
            radius += pitch;

        }

        return rings;

    }

    // Outer edge of the outermost nozzle.
    public static double Reach(List<EngineRing> rings, double exit) => rings.Count == 0 ? 0 : rings[^1].Radius + exit / 2;

    // The most nozzles of a width that fit under a hull.
    public static int Most(double exit, double diameter) {

        var count = 1;

        while (count < 60 && Reach(Arrange(count + 1, exit), exit) <= diameter / 2 * Overhang) {

            count++;

        }

        return count;

    }

    // Engines of a stage in circles, grouped so that a pilot can ask for all of them, a few that push evenly, or the middle ones.
    public static (List<EngineMountData> Mounts, List<EngineModeData> Modes) Mount(string engine, List<EngineRing> rings, double y, bool outerSwings) {

        var mounts = new List<EngineMountData>();

        for (var r = 0; r < rings.Count; r++) {

            var (count, radius) = rings[r];
            var swings = outerSwings || r < 2 || r < rings.Count - 1;

            if (r == 1 && rings[0].Count == 1 && count >= 4 && count % 2 == 0) {

                mounts.Add(new EngineMountData { Engine = engine, Group = "pair", Count = 2, RingRadius = radius, Y = y, Gimbal = swings });

                for (var i = 1; i < count / 2; i++) {

                    mounts.Add(new EngineMountData { Engine = engine, Group = "rest", Count = 2, RingRadius = radius, PhaseDeg = 360.0 * i / count, Y = y, Gimbal = swings });

                }

                continue;

            }

            mounts.Add(new EngineMountData { Engine = engine, Group = r == 0 ? "center" : $"ring{r}", Count = count, RingRadius = radius, PhaseDeg = r % 2 == 0 ? 0 : 180.0 / count, Y = y, Gimbal = swings });

        }

        return (mounts, Modes(mounts));

    }

    // The middle alone, then one more circle at a time.
    public static List<EngineModeData> Modes(List<EngineMountData> mounts) {

        var groups = mounts.Select(m => m.Group).Distinct().ToList();
        var modes = new List<EngineModeData>();

        for (var i = 1; i <= groups.Count; i++) {

            var some = groups.Take(i).ToList();
            var count = mounts.Where(m => some.Contains(m.Group)).Sum(m => m.Count);

            modes.Insert(0, new EngineModeData { Name = count == 1 ? "1 engine" : $"{count} engines", Groups = some });

        }

        return modes;

    }

    // How many stand in the middle: one, unless the rest then come out lopsided or few.
    private static int Middle(int count) => count switch {

        <= 4 => count,
        >= 11 and <= 13 => 3,
        14 => 4,
        >= 30 => 3,
        _ => 1,

    };

    // Radius at which so many nozzles stand in a circle side by side.
    private static double Touching(int count, double pitch) => count < 2 ? 0 : pitch / (2 * Math.Sin(Math.PI / count));

    private static int Room(double radius, double pitch) => radius < pitch / 2 ? 1 : (int)Math.Floor(Math.PI / Math.Asin(Math.Min(pitch / (2 * radius), 1)) + 1e-6);

    private static int Even(int value) => value - value % 2;

}
