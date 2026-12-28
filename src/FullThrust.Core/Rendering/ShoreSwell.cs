using Brutal.Numerics;

namespace FullThrust.Core.Rendering;

// A square of sea floor in the wave plane: metres of water (negative on land) and signed metres offshore at each texel's middle.
public readonly record struct SwellBed(float[] Depth, float[] Offshore, int Side, double Texel, double2 Centre);

// How the swell's trains reach every texel of one bed map, bent by the ground on their way.
public sealed class SwellMap {

    public required int Side { get; init; }
    public required double Texel { get; init; }
    public required double2 Centre { get; init; }
    public required double Heading { get; init; }

    // Per train, how many turns its phase runs ahead of ShoreSwell.Nominal at the same distance offshore.
    public required float[][] Turns { get; init; }

    // Per train, its height against the same wave's over a straight coast it meets head on.
    public required float[][] Gains { get; init; }

    public required bool[] Reached { get; init; }

    // Whole turns near this map's shores, taken off before its phases are rounded to halves.
    public int[] Base { get; } = new int[ShoreSwell.Trains];

    // Per train, for a finer map to take up at its edges: radians of travel past the plane wave's, and energy flux over its own.
    internal float[][]? Lag { get; init; }
    internal float[][]? Flux { get; init; }

}

// After Overclock.js (MIT), engine/src/water/sea.js.
// Bends the swell round a coast: the travel phase S of each train solves |grad S| = k(depth) by fast sweeping (Zhao 2005), and its energy is carried along the rays.
public static class ShoreSwell {

    public const int Trains = 2;

    // Must match ShoreGravity, ShoreNominalSlope, ShoreNominalReach and ShorePeriods in swash.glsl.
    private const double Gravity = 9.81;
    private const double NominalSlope = 0.04;
    private const double NominalReach = 1.5;

    private static readonly double[] Periods = [3600.0 / 333.0, 3600.0 / 474.0];

    // Metres offshore past which no shore wave is drawn; must match ShoreZoneReach in shore.glsl.
    private const float ZoneReach = 600;
    private const float Margin = 1.2f;

    // Height of the swell that reaches water no ray of it finds, and the most that a point gathers.
    public const float Faint = 0.25f;
    private const float Focus = 1.6f;

    // Texels coarser than this step over whole waves, so their phases only seed a finer map.
    private const double FinestPhase = 16;

    // Metres offshore within which phase follows the nominal beach alone, and past which the bed alone sets it.
    private const double StripTexels = 3;
    private const double BedReach = 60;

    // Water counts as at least this deep, or a reef flat would hold a wave to every texel.
    private const double Shallowest = 0.5;

    private const int Rounds = 8;
    private const float Settled = 0.01f;
    private const int CarryRounds = 2;

    private const float Unreached = 1e30f;

    // Texels that water's phase is carried on over the strip and the sand behind it.
    private const int SpreadRings = 12;
    private const int SeedRings = 2;
    private const byte Inland = 254;

    private const int TableSteps = 512;

    private static readonly double[] Frequencies = [Math.Tau / Periods[0], Math.Tau / Periods[1]];
    private static readonly float[][] Tables = [Table(0), Table(1)];

    // Work arrays of one map's solves, kept between them; never shared by two at once.
    public sealed class Scratch(int side) {

        internal readonly float[] Phase = new float[(side + 2) * (side + 2)];
        internal readonly float[] Number = new float[(side + 2) * (side + 2)];
        internal readonly float[] Flux = new float[(side + 2) * (side + 2)];
        internal readonly bool[] Fixed = new bool[(side + 2) * (side + 2)];

        internal readonly float[] Depth = new float[side * side];
        internal readonly float[] Temp = new float[side * side];
        internal readonly byte[] Ring = new byte[side * side];

    }

    public static double Frequency(int train) => Frequencies[train];

    // Wave number over water depth metres deep.
    public static double WaveNumber(double frequency, double depth) {

        var deep = frequency * frequency / Gravity;

        if (deep * depth > 12) {

            return deep;

        }

        var k = deep / Math.Sqrt(Math.Tanh(Math.Max(deep * depth, 1e-6)));

        for (var i = 0; i < 5; i++) {

            var t = Math.Tanh(k * depth);

            k -= (Gravity * k * t - frequency * frequency) / (Gravity * (t + k * depth * (1 - t * t)));

        }

        return k;

    }

    // Radians between the waterline and a point offshore over the nominal beach; must match ShorePhase in swash.glsl.
    public static double Nominal(int train, double offshore) => 2 * Frequencies[train] * Math.Sqrt(Math.Max(offshore, 0) + NominalReach) / Math.Sqrt(Gravity * NominalSlope);

    public static double NominalNumber(int train, double offshore) => Frequencies[train] / Math.Sqrt(Gravity * NominalSlope * (Math.Max(offshore, 0) + NominalReach));

    // Wave numbers in even steps of the root of the depth, down to where the bed no longer counts.
    private static float[] Table(int train) {

        var table = new float[TableSteps + 2];
        var reach = TableReach(train);

        for (var i = 0; i < table.Length; i++) {

            var root = reach * i / TableSteps;

            table[i] = (float)WaveNumber(Frequencies[train], Math.Max(root * root, Shallowest));

        }

        return table;

    }

    private static double TableReach(int train) => Math.Sqrt(16 * Gravity) / Frequencies[train];

    // heading: which way the swell runs over deep water, and veers each train from it. outer: a coarser map around this one, for what comes in at the edges. previous: the map this one replaces, whose phases it carries on. Null where the map holds no shore.
    public static SwellMap? Solve(in SwellBed bed, double heading, ReadOnlySpan<double> veers, SwellMap? outer, SwellMap? previous, Scratch scratch) {

        if (!HasShore(bed)) {

            return null;

        }

        var side = bed.Side;
        var count = side * side;
        var fine = bed.Texel <= FinestPhase;
        var strip = fine ? StripTexels * bed.Texel : 0;

        var map = new SwellMap {

            Side = side,
            Texel = bed.Texel,
            Centre = bed.Centre,
            Heading = heading,

            Turns = [new float[count], new float[count]],
            Gains = [new float[count], new float[count]],
            Reached = new bool[count],

            Lag = fine ? null : [new float[count], new float[count]],
            Flux = fine ? null : [new float[count], new float[count]],

        };

        for (var i = 0; i < count; i++) {

            scratch.Depth[i] = Math.Clamp(bed.Depth[i], 0, 400);

        }

        // A wave feels the ground over about its own length, not every bump in it.
        if (fine) {

            Blur(scratch.Depth, scratch.Temp, side, 2, 3);

        }

        for (var train = 0; train < Trains; train++) {

            var angle = heading + veers[train];
            var direction = new double2(Math.Cos(angle), Math.Sin(angle));

            Prepare(bed, scratch, train, fine, strip);

            if (SeedEdges(bed, scratch, train, direction, outer, false)) {

                Sweep(scratch, side);

            }

            // A sea no ray enters, under a wind off the land, still takes in a faint swell from its open edges.
            if (SeedEdges(bed, scratch, train, direction, outer, true)) {

                Sweep(scratch, side);

            }

            for (var round = 0; round < CarryRounds; round++) {

                for (var order = 0; order < 4; order++) {

                    Carry(scratch, side, order);

                }

            }

            Collect(bed, scratch, train, direction, map, fine);

        }

        AddUnevenness(bed, map);

        if (fine) {

            Settle(bed, map, previous);

        }

        return map;

    }

    public static bool HasShore(in SwellBed bed) {

        foreach (var x in bed.Offshore) {

            if (x > 0 && x < ZoneReach) {

                return true;

            }

        }

        return false;

    }

    // Wave numbers per texel on a grid with a rim no wave reaches; zero bars a cell.
    private static void Prepare(in SwellBed bed, Scratch scratch, int train, bool fine, double strip) {

        var side = bed.Side;
        var table = Tables[train];
        var scale = (float)(TableSteps / TableReach(train));

        Array.Fill(scratch.Phase, Unreached);
        Array.Clear(scratch.Flux);
        Array.Clear(scratch.Number);
        Array.Clear(scratch.Fixed);

        for (var y = 0; y < side; y++) {

            for (var x = 0; x < side; x++) {

                var i = y * side + x;
                var offshore = bed.Offshore[i];

                if (offshore <= strip) {

                    continue;

                }

                var step = Math.Min(MathF.Sqrt(scratch.Depth[i]) * scale, TableSteps);
                var low = (int)step;
                var k = table[low] + (table[low + 1] - table[low]) * (step - low);

                if (fine && offshore < BedReach) {

                    var share = SmoothStep((float)strip, (float)BedReach, offshore);

                    k = (float)NominalNumber(train, offshore) * (1 - share) + k * share;

                }

                scratch.Number[Rimmed(x, y, side)] = k * (float)bed.Texel;

            }

        }

    }

    private static int Rimmed(int x, int y, int side) => (y + 1) * (side + 2) + x + 1;

    // Starts the waves at the edges they run in from; late: at any edge nothing has reached yet. True where any started.
    private static bool SeedEdges(in SwellBed bed, Scratch scratch, int train, double2 direction, SwellMap? outer, bool late) {

        var side = bed.Side;
        var any = false;

        for (var i = 0; i < side; i++) {

            any |= SeedEdge(bed, scratch, train, direction, outer, late, i, 0, new double2(0, 1));
            any |= SeedEdge(bed, scratch, train, direction, outer, late, i, side - 1, new double2(0, -1));
            any |= SeedEdge(bed, scratch, train, direction, outer, late, 0, i, new double2(1, 0));
            any |= SeedEdge(bed, scratch, train, direction, outer, late, side - 1, i, new double2(-1, 0));

        }

        return any;

    }

    private static bool SeedEdge(in SwellBed bed, Scratch scratch, int train, double2 direction, SwellMap? outer, bool late, int x, int y, double2 inward) {

        var i = Rimmed(x, y, bed.Side);

        if (scratch.Number[i] <= 0 || (late && scratch.Phase[i] < Unreached)) {

            return false;

        }

        var deep = Frequencies[train] * Frequencies[train] / Gravity;
        var offset = new double2((x + 0.5 - bed.Side * 0.5) * bed.Texel, (y + 0.5 - bed.Side * 0.5) * bed.Texel);
        var run = direction * deep;
        var lag = 0.0;
        var flux = late ? Faint * Faint : 1.0;

        if (outer is not null) {

            var place = bed.Centre + offset;
            var half = outer.Texel * 0.5;

            if (!Read(outer, train, place, out lag, out flux)) {

                return false;

            }

            if (Read(outer, train, place + new double2(half, 0), out var east, out _) && Read(outer, train, place - new double2(half, 0), out var west, out _)) {

                run.X += (east - west) / outer.Texel;

            }

            if (Read(outer, train, place + new double2(0, half), out var north, out _) && Read(outer, train, place - new double2(0, half), out var south, out _)) {

                run.Y += (north - south) / outer.Texel;

            }

        }

        if (!late && double2.Dot(run, inward) <= 1e-3 * deep) {

            return false;

        }

        scratch.Phase[i] = (float)(deep * double2.Dot(direction, offset) + lag);
        scratch.Flux[i] = (float)flux;
        scratch.Fixed[i] = true;

        return true;

    }

    // A coarser map's phase and energy between those of its texels that waves reached.
    private static bool Read(SwellMap map, int train, double2 place, out double lag, out double flux) {

        var u = (place.X - map.Centre.X) / map.Texel + map.Side * 0.5 - 0.5;
        var v = (place.Y - map.Centre.Y) / map.Texel + map.Side * 0.5 - 0.5;
        var x = (int)Math.Floor(u);
        var y = (int)Math.Floor(v);
        var sum = 0.0;

        lag = 0;
        flux = 0;

        if (map.Lag is null || map.Flux is null || x < 0 || y < 0 || x + 1 >= map.Side || y + 1 >= map.Side) {

            return false;

        }

        for (var corner = 0; corner < 4; corner++) {

            var right = corner & 1;
            var up = corner >> 1;
            var i = (y + up) * map.Side + x + right;
            var weight = (right == 1 ? u - x : 1 - u + x) * (up == 1 ? v - y : 1 - v + y);

            if (weight <= 0 || float.IsNaN(map.Lag[train][i])) {

                continue;

            }

            lag += weight * map.Lag[train][i];
            flux += weight * map.Flux[train][i];
            sum += weight;

        }

        if (sum <= 1e-6) {

            return false;

        }

        lag /= sum;
        flux /= sum;

        return true;

    }

    private static void Sweep(Scratch scratch, int side) {

        for (var round = 0; round < Rounds; round++) {

            var most = 0f;

            for (var order = 0; order < 4; order++) {

                most = Math.Max(most, Sweep(scratch, side, order));

            }

            if (most < Settled) {

                return;

            }

        }

    }

    // One of the four orders: each cell's phase from the two neighbours the wave has passed already. Returns the largest change.
    private static unsafe float Sweep(Scratch scratch, int side, int order) {

        var wide = side + 2;
        var across = (order & 1) == 0 ? 1 : -1;
        var down = (order & 2) == 0 ? wide : -wide;
        var most = 0f;

        fixed (float* phase = scratch.Phase, number = scratch.Number)
        fixed (bool* held = scratch.Fixed) {

            var row = down > 0 ? wide + 1 : side * wide + 1;

            for (var r = 0; r < side; r++, row += down) {

                var c = across > 0 ? row : row + side - 1;

                for (var n = 0; n < side; n++, c += across) {

                    var k = number[c];

                    if (k <= 0 || held[c]) {

                        continue;

                    }

                    var a = Math.Min(phase[c - 1], phase[c + 1]);
                    var b = Math.Min(phase[c - wide], phase[c + wide]);
                    var d = a - b;
                    var s = d >= k ? b + k : d <= -k ? a + k : 0.5f * (a + b + MathF.Sqrt(2 * k * k - d * d));

                    if (s < phase[c]) {

                        most = Math.Max(most, phase[c] - s);
                        phase[c] = s;

                    }

                }

            }

        }

        return most;

    }

    // The energy that comes in through a cell's upwind sides leaves through the others; the same orders carry it along.
    private static unsafe void Carry(Scratch scratch, int side, int order) {

        var wide = side + 2;
        var across = (order & 1) == 0 ? 1 : -1;
        var down = (order & 2) == 0 ? wide : -wide;
        var beside = stackalloc int[4] { -1, 1, -wide, wide };

        fixed (float* phase = scratch.Phase, number = scratch.Number, flux = scratch.Flux)
        fixed (bool* held = scratch.Fixed) {

            var row = down > 0 ? wide + 1 : side * wide + 1;

            for (var r = 0; r < side; r++, row += down) {

                var c = across > 0 ? row : row + side - 1;

                for (var n = 0; n < side; n++, c += across) {

                    var s = phase[c];

                    if (held[c] || s >= Unreached) {

                        continue;

                    }

                    var come = 0f;
                    var width = 0f;
                    var leave = 0f;

                    for (var b = 0; b < 4; b++) {

                        var m = c + beside[b];
                        var p = s - phase[m];

                        if (p > 0) {

                            come += p * flux[m];
                            width += p;

                        } else if (phase[m] < Unreached) {

                            leave -= p / number[m];

                        }

                    }

                    if (width <= 0) {

                        continue;

                    }

                    // Rays that cross would pile up without end.
                    var plain = come / width;
                    var kept = leave > 0.2f ? come / (number[c] * leave) : plain;

                    flux[c] = Math.Min(Math.Clamp(kept, 0.6f * plain, 1.4f * plain), 5);

                }

            }

        }

    }

    private static void Collect(in SwellBed bed, Scratch scratch, int train, double2 direction, SwellMap map, bool fine) {

        var side = bed.Side;
        var deep = Frequencies[train] * Frequencies[train] / Gravity;
        var phases = fine ? map.Turns[train] : map.Lag![train];
        var gains = map.Gains[train];

        for (var y = 0; y < side; y++) {

            for (var x = 0; x < side; x++) {

                var i = y * side + x;
                var c = Rimmed(x, y, side);
                var phase = scratch.Phase[c];

                if (phase >= Unreached) {

                    phases[i] = float.NaN;
                    gains[i] = float.NaN;

                    continue;

                }

                phases[i] = fine
                    ? (float)(-(phase + Nominal(train, bed.Offshore[i])) / Math.Tau)
                    : (float)(phase - deep * (direction.X * (x + 0.5 - side * 0.5) + direction.Y * (y + 0.5 - side * 0.5)) * bed.Texel);

                gains[i] = MathF.Sqrt(scratch.Flux[c]);

            }

        }

        Spread(phases, gains, scratch.Ring, bed, fine ? SpreadRings : SeedRings);

        for (var i = 0; i < gains.Length; i++) {

            if (!fine) {

                map.Flux![train][i] = float.IsNaN(gains[i]) ? 0 : gains[i] * gains[i];

            } else if (!float.IsNaN(phases[i])) {

                map.Reached[i] = true;

            } else {

                phases[i] = 0;

            }

            gains[i] = float.IsNaN(gains[i]) ? Faint : Math.Clamp(gains[i], Faint, Focus);

        }

        // The edge of a lee is as soft as the waves are long.
        if (fine) {

            Blur(gains, scratch.Temp, side, 2, 3);

        }

    }

    // Texels without a value take the mean of the ring of them beside the water, ring after ring: over the strip and on up the sand a phase keeps what it had offshore.
    private static void Spread(float[] phases, float[] gains, byte[] ring, in SwellBed bed, int rings) {

        var side = bed.Side;
        var inland = -1.5 * rings * bed.Texel;
        for (var i = 0; i < ring.Length; i++) {

            ring[i] = !float.IsNaN(phases[i]) ? (byte)0 : bed.Offshore[i] < inland ? Inland : byte.MaxValue;

        }

        for (var pass = 1; pass <= rings; pass++) {

            for (var y = 0; y < side; y++) {

                for (var x = 0; x < side; x++) {

                    var i = y * side + x;

                    if (ring[i] != byte.MaxValue) {

                        continue;

                    }

                    var phase = 0f;
                    var gain = 0f;
                    var weight = 0f;

                    for (var oy = Math.Max(y - 1, 0); oy <= Math.Min(y + 1, side - 1); oy++) {

                        for (var ox = Math.Max(x - 1, 0); ox <= Math.Min(x + 1, side - 1); ox++) {

                            var o = oy * side + ox;

                            if (ring[o] >= pass) {

                                continue;

                            }

                            var share = ox == x || oy == y ? 1f : 0.5f;

                            phase += share * phases[o];
                            gain += share * gains[o];
                            weight += share;

                        }

                    }

                    if (weight <= 0) {

                        continue;

                    }

                    phases[i] = phase / weight;
                    gains[i] = gain / weight;
                    ring[i] = (byte)pass;

                }

            }

        }

    }

    private static void AddUnevenness(in SwellBed bed, SwellMap map) {

        var side = bed.Side;
        var inland = -SpreadRings * bed.Texel;

        // Bent crests are uneven enough by themselves to need only half of it.
        var share = (map.Texel <= FinestPhase ? 0.5 : 1) / Math.Tau;

        for (var y = 0; y < side; y++) {

            for (var x = 0; x < side; x++) {

                var i = y * side + x;

                if (bed.Offshore[i] > ZoneReach * Margin || bed.Offshore[i] < inland) {

                    continue;

                }

                var uneven = (float)(Uneven(bed.Centre.X + (x + 0.5 - side * 0.5) * bed.Texel, bed.Centre.Y + (y + 0.5 - side * 0.5) * bed.Texel) * share);

                map.Turns[0][i] += uneven;
                map.Turns[1][i] += uneven;

            }

        }

    }

    // Where a swell's count of crests starts is free, so a map carries on its predecessor's; whole turns are then set aside.
    private static void Settle(in SwellBed bed, SwellMap map, SwellMap? previous) {

        var side = bed.Side;
        var samples = new List<float>(side * side / 16);
        var carries = previous is not null && previous.Heading == map.Heading && previous.Side == side && previous.Texel == map.Texel;
        var across = carries ? (int)Math.Round((map.Centre.X - previous!.Centre.X) / map.Texel) : 0;
        var down = carries ? (int)Math.Round((map.Centre.Y - previous!.Centre.Y) / map.Texel) : 0;

        for (var train = 0; train < Trains; train++) {

            var turns = map.Turns[train];
            var shift = 0f;

            if (carries) {

                samples.Clear();

                for (var y = Math.Max(-down, 0); y < Math.Min(side - down, side); y += 2) {

                    for (var x = Math.Max(-across, 0); x < Math.Min(side - across, side); x += 2) {

                        var i = y * side + x;
                        var before = (y + down) * side + x + across;

                        if (map.Reached[i] && previous!.Reached[before] && bed.Offshore[i] is > 0 and < ZoneReach) {

                            samples.Add(previous.Turns[train][before] - turns[i]);

                        }

                    }

                }

                shift = Median(samples);

            }

            samples.Clear();

            for (var i = 0; i < turns.Length; i++) {

                if (!map.Reached[i]) {

                    continue;

                }

                turns[i] += shift;

                if (i % 7 == 0 && bed.Offshore[i] is > 0 and < ZoneReach) {

                    samples.Add(turns[i]);

                }

            }

            map.Base[train] = (int)MathF.Round(Median(samples));

            for (var i = 0; i < turns.Length; i++) {

                if (!map.Reached[i]) {

                    turns[i] += map.Base[train];

                }

            }

        }

    }

    private static float Median(List<float> samples) {

        if (samples.Count == 0) {

            return 0;

        }

        samples.Sort();

        return samples[samples.Count / 2];

    }

    // Four halves a texel: each train's turns past the map's base, then their gains. from fades to to by share, either null for none; where one phase lies far from the other the wave sinks and rises again rather than slide.
    public static void WriteSwell(SwellMap? from, SwellMap? to, float share, Span<Half> texels) {

        var map = to ?? from;

        if (map is null) {

            texels.Clear();

            return;

        }

        var side = map.Side;
        var slides = from is not null && to is not null && from.Heading == to.Heading;
        var across = slides ? (int)Math.Round((to!.Centre.X - from!.Centre.X) / to.Texel) : 0;
        var down = slides ? (int)Math.Round((to!.Centre.Y - from!.Centre.Y) / to.Texel) : 0;
        var level = to is null ? 1 - share : from is null ? share : 1;

        for (var y = 0; y < side; y++) {

            for (var x = 0; x < side; x++) {

                var i = y * side + x;
                var overlaps = slides && x + across >= 0 && x + across < side && y + down >= 0 && y + down < side;
                var before = overlaps ? (y + down) * side + x + across : 0;

                for (var train = 0; train < Trains; train++) {

                    var turns = map.Turns[train][i];
                    var gain = map.Gains[train][i] * level;

                    if (overlaps) {

                        var off = from!.Turns[train][before] - turns;

                        if (Math.Abs(off) < 0.5f) {

                            turns += off * (1 - share);
                            gain += (from.Gains[train][before] - gain) * (1 - share);

                        } else if (share < 0.5f) {

                            turns += off;
                            gain = from.Gains[train][before] * (1 - 2 * share);

                        } else {

                            gain *= 2 * share - 1;

                        }

                    }

                    texels[i * 4 + train] = (Half)(turns - map.Base[train]);
                    texels[i * 4 + 2 + train] = (Half)gain;

                }

            }

        }

    }

    // Four halves a texel: the first train's way to the shore, as long as its wave number is against the nominal beach's; the bed's slope across the shore; and the sine by which the second train veers from the first.
    public static void WriteLie(in SwellBed bed, SwellMap? map, Span<Half> texels) {

        var side = bed.Side;

        for (var y = 0; y < side; y++) {

            var south = Math.Max(y - 1, 0);
            var north = Math.Min(y + 1, side - 1);

            for (var x = 0; x < side; x++) {

                var west = Math.Max(x - 1, 0);
                var east = Math.Min(x + 1, side - 1);
                var i = y * side + x;

                if (bed.Offshore[i] > ZoneReach * Margin) {

                    texels[i * 4] = (Half)1;
                    texels[i * 4 + 1] = (Half)0;
                    texels[i * 4 + 2] = (Half)0.008f;
                    texels[i * 4 + 3] = (Half)0;

                    continue;

                }

                var overX = 1 / ((east - west) * (float)bed.Texel);
                var overY = 1 / ((north - south) * (float)bed.Texel);
                var away = Gradient(bed.Offshore, side, west, east, south, north, x, y, overX, overY);
                var deeper = Gradient(bed.Depth, side, west, east, south, north, x, y, overX, overY);
                var run = -away;
                var veer = 0f;

                if (map is not null && map.Reached[i]) {

                    var first = Run(map, bed, 0, away, west, east, south, north, x, y, overX, overY);
                    var second = Run(map, bed, 1, away, west, east, south, north, x, y, overX, overY);
                    var length = first.Length();

                    if (length > 0.2f && length < 20) {

                        run = first * (Math.Clamp(length, 0.4f, 4) / length);
                        veer = Math.Clamp((first.X * second.Y - first.Y * second.X) / Math.Max(length * second.Length(), 1e-3f), -0.6f, 0.6f);

                    }

                }

                if (run.LengthSquared() < 1e-4f) {

                    run = new float2(1e-2f, 0);

                }

                texels[i * 4] = (Half)run.X;
                texels[i * 4 + 1] = (Half)run.Y;
                texels[i * 4 + 2] = (Half)Math.Clamp(float2.Dot(deeper, away) / Math.Max(away.Length(), 1e-3f), 0.008f, 1.5f);
                texels[i * 4 + 3] = (Half)veer;

            }

        }

    }

    private static float2 Run(SwellMap map, in SwellBed bed, int train, float2 away, int west, int east, int south, int north, int x, int y, float overX, float overY) {

        // Beside a texel no wave reached the difference says nothing.
        if (!map.Reached[y * bed.Side + west] || !map.Reached[y * bed.Side + east] || !map.Reached[south * bed.Side + x] || !map.Reached[north * bed.Side + x]) {

            return -away;

        }

        var turning = Gradient(map.Turns[train], bed.Side, west, east, south, north, x, y, overX, overY);

        return -(away + turning * (float)(Math.Tau / NominalNumber(train, bed.Offshore[y * bed.Side + x])));

    }

    private static float2 Gradient(float[] values, int side, int west, int east, int south, int north, int x, int y, float overX, float overY) => new((values[y * side + east] - values[y * side + west]) * overX, (values[north * side + x] - values[south * side + x]) * overY);

    // A fixed lead along the shore in radians: some stretches of a crest run ahead of others.
    private static double Uneven(double x, double y) => (Noise(x / 210, y / 210) - 0.5) * 3.6 + (Noise(x / 60 + 7.1, y / 60 + 7.1) - 0.5) * 0.7;

    private static double Noise(double x, double y) {

        var ix = (int)Math.Floor(x);
        var iy = (int)Math.Floor(y);
        var fx = x - ix;
        var fy = y - iy;

        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);

        return double.Lerp(double.Lerp(Hash(ix, iy), Hash(ix + 1, iy), fx), double.Lerp(Hash(ix, iy + 1), Hash(ix + 1, iy + 1), fx), fy);

    }

    // Same as ShoreHash2 in swash.glsl.
    private static double Hash(int x, int y) {

        unchecked {

            var a = (uint)x * 1664525u;
            var b = (uint)y * 1013904223u;

            a += b * 2246822519u;
            b += a * 3266489917u;
            a ^= a >> 16;
            b ^= b >> 16;
            a += b * 668265263u;

            return (a & 0xFFFF) / 65535.0;

        }

    }

    // Box means over 2 radius + 1 texels, pass after pass, whose cost does not grow with the radius.
    private static void Blur(float[] values, float[] temp, int side, int radius, int passes) {

        var share = 1f / (2 * radius + 1);
        Span<float> sums = stackalloc float[side];

        for (var pass = 0; pass < passes; pass++) {

            for (var y = 0; y < side; y++) {

                var row = values.AsSpan(y * side, side);
                var into = temp.AsSpan(y * side, side);
                var sum = 0f;

                for (var o = -radius; o <= radius; o++) {

                    sum += row[Math.Clamp(o, 0, side - 1)];

                }

                for (var x = 0; x < side; x++) {

                    into[x] = sum * share;
                    sum += row[Math.Min(x + radius + 1, side - 1)] - row[Math.Max(x - radius, 0)];

                }

            }

            sums.Clear();

            for (var o = -radius; o <= radius; o++) {

                var row = temp.AsSpan(Math.Clamp(o, 0, side - 1) * side, side);

                for (var x = 0; x < side; x++) {

                    sums[x] += row[x];

                }

            }

            for (var y = 0; y < side; y++) {

                var into = values.AsSpan(y * side, side);
                var next = temp.AsSpan(Math.Min(y + radius + 1, side - 1) * side, side);
                var last = temp.AsSpan(Math.Max(y - radius, 0) * side, side);

                for (var x = 0; x < side; x++) {

                    into[x] = sums[x] * share;
                    sums[x] += next[x] - last[x];

                }

            }

        }

    }

    private static float SmoothStep(float low, float high, float x) {

        var t = Math.Clamp((x - low) / (high - low), 0, 1);

        return t * t * (3 - 2 * t);

    }

}
