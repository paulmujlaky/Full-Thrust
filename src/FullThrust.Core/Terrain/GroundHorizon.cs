using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// After Overclock.js (MIT), lighting/horizon.js and landscape/talus.js.
// How much of the sky the land round a point leaves open, and how much rock the cliffs above it shed there. One per thread; Measure does not allocate.
public sealed class GroundHorizon {

    // Heights are read from grids that double in spacing, each serving the two probe distances that suit it.
    public const int Tiers = 8;
    private const int Rings = Tiers * 2;
    private const int Ways = 8;

    // Metres between the first grid's points, as near as the cube's lattice comes, and probe distances in spacings.
    private const double Finest = 38;
    private const double Near = 2.1;
    private const double Far = 3;

    // Grid points kept past the chunk: a probe's reach where the cube squeezes its lattice most.
    private const int Pad = 5;

    // Vertices between measured points, at most, and those a chunk then has to a side.
    private const int Stride = 2;
    private const int Side = TerrainChunkBuilder.Quads / Stride + 1;
    private const int GridSide = TerrainChunkBuilder.Quads + 2 * Pad + 2;
    private const int ParentSide = TerrainChunkBuilder.Quads / 2 + 1;

    // Rise per metre at which loose rock rests, that of a face which sheds it, and that of a fall past which a ridge cuts the supply off.
    private const double Rest = 0.61;
    private const double Cliff = 0.8;
    private const double Ridge = 0.18;

    // Metres of cliff over the rock's resting slope that cover the ground below, and the most one way counts for.
    private const double Ample = 45;
    private const double Abundant = 60;

    // Rings within which cliffs feed a slope, and the coarsest first grid that still tells them.
    private const int FeedRings = 8;
    private const int FeedTiers = 2;

    // What the supply is where nothing is known of it: scree then lies as the noise alone has it.
    public const float Unknown = 0.375f;

    // Power that turns the open share into light, as Overclock has it, and what the slopes round about send into the deepest gorge.
    private const float Dimming = 1.75f;
    private const float Least = 0.12f;

    // Metres from every shore past which the sea's bed counts as open, as far as the finest measured tiles tell, and from which it eases towards that.
    public const float Offshore = 300;
    private const float Easing = 100;

    private static readonly (double East, double North)[] Compass = Enumerable.Range(0, Ways).Select(k => (Math.Cos(k * Math.PI / 4), Math.Sin(k * Math.PI / 4))).ToArray();

    private readonly float[][] _grids = Enumerable.Range(0, Tiers).Select(_ => new float[GridSide * GridSide]).ToArray();
    private readonly Grid[] _places = new Grid[Tiers];
    private readonly float2[] _nodes = new float2[Side * Side];
    private readonly float2[] _parents = new float2[Side * Side];
    private readonly float2[] _coarse = new float2[ParentSide * ParentSide];
    private readonly double2[] _steps = new double2[Side * Side * Ways];
    private readonly float[] _profiles = new float[Side * Side * Rings * Ways];
    private readonly double[] _distances = new double[Rings];

    // Without weather to loosen it rock stays where it is.
    private bool _sheds;

    // Where a grid lies on its level's lattice. Its points are read once a probe needs them, and are not a number until then.
    private readonly record struct Grid(int Left, int Bottom, int Width, int Face, double Size, double Spacing, double Ratio);

    // Quadtree level whose vertices are the first grid's points.
    public static int BaseLevel(double radius) => (int)Math.Round(Math.Log2(radius * Math.PI / 2 / (TerrainChunkBuilder.Quads * Finest)));

    // Fills in every grid vertex's Ground: open sky and rock supply, then the same for the parent's surface there. The samples are the chunk's vertices and the parent's under it, each with a ring round them.
    public void Measure(ITerrain terrain, double radius, in TerrainNode node, ReadOnlySpan<TerrainSample> samples, ReadOnlySpan<TerrainSample> parents, Span<TerrainVertex> vertices) {

        const int Quads = TerrainChunkBuilder.Quads;

        _sheds = terrain.HasOcean;

        var level = BaseLevel(radius);
        var first = Math.Max(level - node.Level, 0);

        if (first >= Tiers) {

            Fill(vertices, new float2(1, _sheds ? Unknown : 0));

            return;

        }

        // The measured points lie on one lattice for all chunks that share a level, and stop at the first grid's.
        var points = Math.Min(node.Level - 1, level);
        var shift = node.Level - points;
        var x0 = node.X * Quads >> shift;
        var y0 = node.Y * Quads >> shift;
        var side = -(-(node.X + 1) * Quads >> shift) - x0 + 1;

        Aim(radius, node.Face, points, x0, y0, side);

        for (var t = first; t < Tiers; t++) {

            var spacing = radius * Math.PI / 2 / ((long)Quads << level - t);

            _distances[t * 2] = Near * spacing;
            _distances[t * 2 + 1] = Far * spacing;

            Lay(node.Face, level - t, spacing, Math.ScaleB(1, level - t - points), x0, y0, side, t);

            // The mesh has read some of these points already.
            if (level - t == node.Level) {

                Reuse(samples, node.X * Quads - 1, node.Y * Quads - 1, t);

            } else if (level - t == node.Level - 1) {

                Reuse(parents, node.X * Quads / 2 - 1, node.Y * Quads / 2 - 1, t);

            }

            Probe(terrain, radius, x0, y0, side, t);

        }

        // The parent leaves out the grid its vertices are too coarse to show, and measures at every second point until the lattice stops.
        var second = Math.Max(level - node.Level + 1, 0);
        var skip = node.Level - 2 < level ? 2 : 1;

        for (var y = 0; y < side; y++) {

            for (var x = 0; x < side; x++) {

                var i = y * Side + x;

                _nodes[i] = Judge(terrain, x0 + x, y0 + y, i, first);

                if (x % skip == 0 && y % skip == 0) {

                    _parents[y / skip * Side + x / skip] = second == first ? _nodes[i] : second >= Tiers ? new float2(1, _sheds ? Unknown : 0) : Judge(terrain, x0 + x, y0 + y, i, second);

                }

            }

        }

        Spread(node, shift, x0, y0, skip, samples, parents, vertices);

    }

    public static void Fill(Span<TerrainVertex> vertices, float2 value) {

        for (var i = 0; i < vertices.Length; i++) {

            vertices[i].Ground = Pack(value, value);

        }

    }

    // Lattice points a metre along eight ways of the compass, which every face of the cube agrees on, comes to at each measured point.
    private void Aim(double radius, int face, int points, int x0, int y0, int side) {

        var size = 2.0 / ((long)TerrainChunkBuilder.Quads << points);

        for (var i = 0; i < side * side; i++) {

            var (y, x) = Math.DivRem(i, side);
            var u = -1 + (x0 + x) * size;
            var v = -1 + (y0 + y) * size;
            var up = CubeSphere.Direction(face, u, v);
            var east = double3.Cross(double3.UnitY, up);

            east = east.LengthSquared() > 1e-12 ? double3.Normalize(east) : double3.UnitX;

            var north = double3.Cross(up, east);

            CubeSphere.Tangents(face, u, v, out var du, out var dv);

            var uu = du.LengthSquared();
            var vv = dv.LengthSquared();
            var uv = double3.Dot(du, dv);
            var scale = 1 / ((uu * vv - uv * uv) * radius * size);

            for (var k = 0; k < Ways; k++) {

                var way = east * Compass[k].East + north * Compass[k].North;
                var su = double3.Dot(way, du);
                var sv = double3.Dot(way, dv);

                _steps[(y * Side + x) * Ways + k] = new double2((su * vv - sv * uv) * scale, (sv * uu - su * uv) * scale);

            }

        }

    }

    // Makes room for one grid over the measured points and the probes round them.
    private void Lay(int face, int level, double spacing, double ratio, int x0, int y0, int side, int tier) {

        var left = (int)Math.Floor(x0 * ratio) - Pad;
        var bottom = (int)Math.Floor(y0 * ratio) - Pad;
        var width = (int)Math.Ceiling((x0 + side - 1) * ratio) + Pad - left + 1;
        var height = (int)Math.Ceiling((y0 + side - 1) * ratio) + Pad - bottom + 1;

        _places[tier] = new Grid(left, bottom, width, face, 2.0 / ((long)TerrainChunkBuilder.Quads << level), spacing, ratio);
        _grids[tier].AsSpan(0, width * height).Fill(float.NaN);

    }

    private void Reuse(ReadOnlySpan<TerrainSample> samples, int left, int bottom, int tier) {

        ref readonly var place = ref _places[tier];
        var across = (int)Math.Sqrt(samples.Length);
        var grid = _grids[tier];

        for (var y = 0; y < across; y++) {

            for (var x = 0; x < across; x++) {

                grid[(bottom + y - place.Bottom) * place.Width + left + x - place.Left] = Surface(samples[y * across + x]);

            }

        }

    }

    private float Surface(in TerrainSample sample) => (float)(_sheds ? TerrainExtensions.Ground(sample) : sample.Height);

    private float Read(ITerrain terrain, int tier, int i) {

        ref readonly var place = ref _places[tier];
        var (y, x) = Math.DivRem(i, place.Width);

        return _grids[tier][i] = Surface(terrain.Shape(CubeSphere.Direction(place.Face, -1 + (place.Left + x) * place.Size, -1 + (place.Bottom + y) * place.Size), place.Spacing));

    }

    private double Height(ITerrain terrain, int tier, double x, double y) {

        ref readonly var place = ref _places[tier];
        var grid = _grids[tier];

        x = x * place.Ratio - place.Left;
        y = y * place.Ratio - place.Bottom;

        var ix = (int)x;
        var iy = (int)y;
        var fx = x - ix;
        var fy = y - iy;
        var i = iy * place.Width + ix;
        var j = i + place.Width;

        // The sum is no number if any of the four is none yet.
        if (float.IsNaN(grid[i] + grid[i + 1] + grid[j] + grid[j + 1])) {

            for (var c = 0; c < 4; c++) {

                var at = (c < 2 ? i : j) + (c & 1);

                if (float.IsNaN(grid[at])) {

                    Read(terrain, tier, at);

                }

            }

        }

        var a = grid[i] + (grid[i + 1] - grid[i]) * fx;
        var b = grid[j] + (grid[j + 1] - grid[j]) * fx;

        return a + (b - a) * fy;

    }

    // Heights of one grid's probes round every measured point, less the fall of the round ground under them.
    private void Probe(ITerrain terrain, double radius, int x0, int y0, int side, int tier) {

        for (var r = tier * 2; r < tier * 2 + 2; r++) {

            var distance = _distances[r];
            var fall = distance * distance / (2 * radius);

            for (var y = 0; y < side; y++) {

                for (var x = 0; x < side; x++) {

                    var i = y * Side + x;

                    for (var k = 0; k < Ways; k++) {

                        var step = _steps[i * Ways + k];

                        _profiles[(i * Rings + r) * Ways + k] = (float)(Height(terrain, tier, x0 + x + step.X * distance, y0 + y + step.Y * distance) - fall);

                    }

                }

            }

        }

    }

    // What the probes from one grid on make of a point: the open share of its sky, and its rock supply.
    private float2 Judge(ITerrain terrain, int px, int py, int node, int first) {

        var profile = _profiles.AsSpan(node * Rings * Ways, Rings * Ways);
        var here = Height(terrain, first, px, py);
        var nearest = _distances[first * 2];
        var gx = 0.0;
        var gy = 0.0;

        for (var k = 0; k < Ways; k++) {

            var rise = profile[first * 2 * Ways + k] / nearest;

            gx += rise * Compass[k].East * (2.0 / Ways);
            gy += rise * Compass[k].North * (2.0 / Ways);

        }

        var blocked = 0.0;
        var peak = 0.0;
        var feed = 0.0;
        var steep = 0.0;

        for (var k = 0; k < Ways; k++) {

            var along = gx * Compass[k].East + gy * Compass[k].North;
            var high = 0.0;
            var supply = 0.0;
            var last = here;
            var passed = 0.0;
            var cut = !_sheds || first >= FeedTiers;

            for (var r = first * 2; r < Rings; r++) {

                var y = profile[r * Ways + k];
                var d = _distances[r];
                var rise = y - here;
                var over = rise - d * along;

                // Squares, as only the highest counts and it is squared in the end.
                if (over > 0) {

                    high = Math.Max(high, over * over / (d * d + rise * rise));

                }

                if (r < FeedRings && !cut) {

                    var run = d - passed;

                    if (y - last > run * Cliff) {

                        supply = Math.Max(supply, (rise - Rest * d) * (1 - 0.54 * d / _distances[FeedRings - 1]));

                    }

                    cut = y < last - run * Ridge;
                    last = y;
                    passed = d;

                }

            }

            steep = Math.Max(steep, (here - profile[first * 2 * Ways + k]) / nearest);
            blocked += high;
            peak = Math.Max(peak, supply);
            feed += Math.Min(supply, Abundant);

        }

        var open = (float)(1 - blocked / (Ways * (1 + gx * gx + gy * gy)));
        var fed = !_sheds ? 0 : first < FeedTiers ? (float)(Noise.SmoothStep(4, Ample, 0.58 * peak + 0.081 * feed) * Noise.SmoothStep(Rest * 1.7, Rest * 1.1, steep)) : Unknown;

        return new float2(MathF.Max(MathF.Pow(open, Dimming), Least), fed);

    }

    // From the measured points to the vertices, and to where the parent's triangles pass them.
    private void Spread(in TerrainNode node, int shift, int x0, int y0, int skip, ReadOnlySpan<TerrainSample> samples, ReadOnlySpan<TerrainSample> parents, Span<TerrainVertex> vertices) {

        const int Quads = TerrainChunkBuilder.Quads;
        const int Across = TerrainChunkBuilder.Side;

        var step = 1f / (1 << shift);
        var left = (float)(Math.ScaleB(node.X * Quads, -shift) - x0);
        var bottom = (float)(Math.ScaleB(node.Y * Quads, -shift) - y0);

        for (var y = 0; y < ParentSide; y++) {

            for (var x = 0; x < ParentSide; x++) {

                _coarse[y * ParentSide + x] = Ease(Between(_parents, (left + 2 * x * step) / skip, (bottom + 2 * y * step) / skip), parents[(y + 1) * (ParentSide + 2) + x + 1]);

            }

        }

        for (var y = 0; y < Across; y++) {

            for (var x = 0; x < Across; x++) {

                TerrainChunkBuilder.ParentEdge(x, y, out var ax, out var ay, out var bx, out var by);

                var parent = (_coarse[ay / 2 * ParentSide + ax / 2] + _coarse[by / 2 * ParentSide + bx / 2]) * 0.5f;

                vertices[y * Across + x].Ground = Pack(Ease(Between(_nodes, left + x * step, bottom + y * step), samples[(y + 1) * (Across + 2) + x + 1]), parent);

            }

        }

    }

    // Chunks far enough out are not measured, so the bed grows as light as they are before it meets them.
    private static float2 Ease(float2 value, in TerrainSample sample) {

        if (sample.Ocean < 1 || sample.ShoreDistance > -Easing) {

            return value;

        }

        return new float2(float.Lerp(value.X, 1, (float)Noise.SmoothStep(Easing, Offshore, -sample.ShoreDistance)), value.Y);

    }

    private static float2 Between(float2[] grid, float x, float y) {

        var ix = Math.Min((int)x, Side - 2);
        var iy = Math.Min((int)y, Side - 2);
        var fx = x - ix;
        var fy = y - iy;
        var i = iy * Side + ix;

        // A point on the last row or column has nothing measured past it.
        var a = fx > 0 ? grid[i] + (grid[i + 1] - grid[i]) * fx : grid[i];

        if (fy <= 0) {

            return a;

        }

        var b = fx > 0 ? grid[i + Side] + (grid[i + Side + 1] - grid[i + Side]) * fx : grid[i + Side];

        return a + (b - a) * fy;

    }

    private static uint Pack(float2 own, float2 parent) => Unit(own.X) | Unit(own.Y) << 8 | Unit(parent.X) << 16 | Unit(parent.Y) << 24;

    private static uint Unit(float value) => (uint)MathF.Round(Math.Clamp(value, 0, 1) * 255);

}
