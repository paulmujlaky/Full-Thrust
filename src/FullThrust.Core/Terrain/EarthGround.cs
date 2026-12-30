using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// The Earth's surface at any spacing: what was measured, and below that shapes that follow from it. Water runs down the measured slopes, coasts fray, and covers keep ragged edges.
public sealed class EarthGround(ReliefField relief, Climate climate, TerrainPalette palette, uint seed) : IGround {

    // Bounds for culling, the made ground included.
    public double Lowest => -11_100;
    public double Highest => 9_300;

    // Wavelengths halve from the first; an octave is added only where the measurements are too coarse to hold it.
    private const double Longest = 2_800;
    private const int GullyOctaves = 8;
    private const int RoughOctaves = 12;

    // Metres between a gully octave's lattice points, in wavelengths: more keeps its channels straighter.
    private const double CellWaves = 1.7;

    // Height of a gully's sides against its wavelength on the steepest ground, and how far it turns the slope finer ones follow.
    private const double GullyDepth = 0.075;
    private const double Turning = 0.45;

    // Rise of a beach out of the water, and fall of the bed under it.
    private const double BeachSlope = 0.035;
    private const double BedSlope = 0.028;
    private const double LakeBedSlope = 0.09;

    // How far each kind leans on either of the ragged fields that part them.
    private static readonly (double Sin, double Cos)[] Leanings = Enumerable.Range(0, GroundShares.Count).Select(k => (2.36 * Math.Sin(2.4 * k), 2.36 * Math.Cos(2.4 * k))).ToArray();

    public ReliefField Relief => relief;

    // What changes so slowly over the land that a grid's points can share it.
    private readonly record struct Backdrop(float Warmth, float Moisture, float3 Tone) {

        public static Backdrop Lerp(in Backdrop a, in Backdrop b, float t) => new(float.Lerp(a.Warmth, b.Warmth, t), float.Lerp(a.Moisture, b.Moisture, t), a.Tone + (b.Tone - a.Tone) * t);

    }

    // Metres apart that the backdrop is worked out within a grid, and grid points at most.
    private const double BackdropSpacing = 160;
    private const int BackdropStride = 8;

    // Metres between samples past which a shore is too thin a line for its sand to show.
    private const double CoarsestShelter = 700;

    private readonly ShoreShelter _shelter = new(relief);

    [ThreadStatic]
    private static Backdrop[]? _backdrops;

    public void Sample(double3 direction, double resolution, bool surface, out TerrainSample sample) {

        if (Shape(direction, resolution, surface, out sample, out var point) && surface) {

            Cover(direction * relief.Radius, direction, resolution, point, Behind(direction, resolution), ref sample);

        }

    }

    public void Fill(ReadOnlySpan<double3> directions, int width, double resolution, Span<TerrainSample> samples) {

        var stride = (int)Math.Clamp(BackdropSpacing / resolution, 1, BackdropStride);
        var height = directions.Length / width;
        var across = (width - 2) / stride + 2;
        var down = (height - 2) / stride + 2;

        if (_backdrops is null || _backdrops.Length < across * down) {

            _backdrops = new Backdrop[across * down];

        }

        for (var y = 0; y < down; y++) {

            for (var x = 0; x < across; x++) {

                _backdrops[y * across + x] = Behind(directions[Math.Min(y * stride, height - 1) * width + Math.Min(x * stride, width - 1)], resolution);

            }

        }

        for (var i = 0; i < directions.Length; i++) {

            if (!Shape(directions[i], resolution, true, out samples[i], out var point)) {

                continue;

            }

            var (y, x) = Math.DivRem(i, width);
            var cell = y / stride * across + x / stride;
            var tx = Between(x, stride, width);
            var above = Backdrop.Lerp(_backdrops[cell], _backdrops[Math.Min(cell + 1, across * down - 1)], tx);
            var below = Backdrop.Lerp(_backdrops[Math.Min(cell + across, across * down - 1)], _backdrops[Math.Min(cell + across + 1, across * down - 1)], tx);

            Cover(directions[i] * relief.Radius, directions[i], resolution, point, Backdrop.Lerp(above, below, Between(y, stride, height)), ref samples[i]);

        }

    }

    // How far a grid's point lies from one backdrop to the next, the last of which may be closer.
    private static float Between(int i, int stride, int count) {

        var from = i / stride * stride;
        var to = Math.Min(from + stride, count - 1);

        return to > from ? (float)(i - from) / (to - from) : 0;

    }

    private Backdrop Behind(double3 direction, double resolution) {

        var position = direction * relief.Radius;
        var warmth = 1.6 * LatticeNoise.Fbm(position / 6_000, seed + 1301, 4, 0.55, resolution / 6_000);
        var moisture = Math.Clamp(climate.Moisture(direction) + 0.12 * LatticeNoise.Fbm(position / 40_000, 0x5151u, 3, 0.55), 0, 1);

        // What satellites see round here over what these covers would average to: warm sands, grey sands, lush and faded grass.
        var tone = relief.Tint(direction, resolution, out var seen, out var region) ? palette.Tone(seen, region) : new float3(1);

        return new Backdrop((float)warmth, (float)moisture, tone);

    }

    // Metres from the shore within which a site may fill the water in.
    private const double Fillable = 600;

    // Heights and water; true where there is or may be ground to cover.
    private bool Shape(double3 direction, double resolution, bool surface, out TerrainSample sample, out ReliefPoint point) {

        sample = new TerrainSample();
        relief.Sample(direction, resolution, surface, out point);

        var position = direction * relief.Radius;
        var shore = point.Shore + Fray(position, resolution, point);

        // Past the stencil that saw the water only the ground's height tells the sea's shore from a lake's.
        var known = point.LakeLevel != 0 || point.SeaBed != 0;
        var sea = known ? point.Sea >= 0.5 : point.Land < 9;
        var level = known && !sea ? Dry(point.LakeLevel) : 0;

        sample.WaterLevel = level;
        sample.ShoreDistance = (float)Math.Min(known || sea ? shore : TerrainSample.FarShore, TerrainSample.FarShore);
        sample.Shelter = surface ? Shelter(direction, resolution, shore, sea, point) : 0;
        sample.Sand = surface && Math.Abs(shore) < 2 * PlanetTerrain.BeachReach ? Sand(position, sample.Shelter, point) : 1;

        if (shore < 0) {

            sample.Water = 1;
            sample.Ocean = sea ? 1 : 0;
            sample.Cover = sea ? TerrainCover.Ocean : TerrainCover.Water;
            sample.Height = sea ? SeaBed(-shore, point) : level - Math.Min(-shore * LakeBedSlope, 2.5 + Math.Sqrt(-shore) * 0.5);
            sample.Temperature = (float)Climate.Temperature(direction, level);
            sample.Moisture = 1;
            sample.Tone = new float3(1);

            return shore > -Fillable;

        }

        var steepness = point.Gradient.Length();
        var made = Shapes(position, direction, resolution, point, steepness, out var slope);
        made += Weathered(position, direction, resolution, point.Land + made, steepness, slope.Length());

        var ground = Dry(point.Land);
        var band = Math.Clamp(1.1 * point.Spacing, 14, 130);

        if (known || shore < 4 * band) {

            // Made ground settles towards the water and never dips under it.
            var room = Math.Max(ground - level, 0.3);

            made *= Noise.SmoothStep(0, 4 * band, shore);
            ground = level + room + (made < 0 ? -room * (1 - Math.Exp(made / room)) : made);
            ground = double.Lerp(level + Math.Min(shore * BeachSlope, 2.5), Math.Max(ground, level + 0.3), Noise.SmoothStep(0, band, shore));

        } else {

            ground = Dry(ground + made);

        }

        sample.Height = ground;
        sample.Feature = (float)Noise.SmoothStep(0.15, 0.55, steepness);

        return true;

    }

    // No swell throws sand up on a sheltered shore; under deep water it makes no difference.
    private float Shelter(double3 direction, double resolution, double shore, bool sea, in ReliefPoint point) {

        if (resolution > CoarsestShelter || shore >= Math.Max(2 * PlanetTerrain.BeachReach, 2 * resolution) || !sea) {

            return 0;

        }

        var deep = shore < 0 ? Noise.SmoothStep(6, 14, -SeaBed(-shore, point)) : 0;

        return deep < 1 ? (float)((1 - deep) * _shelter.At(direction, point.Spacing)) : 0;

    }

    // Beaches lie where bare ground was seen, and nearly nothing else on sheltered shores; what was measured too coarsely to show them gets some here and there.
    private float Sand(double3 position, float shelter, in ReliefPoint point) {

        var bare = point.Shares[(int)GroundKind.Bare];
        var seen = Noise.SmoothStep(0.06 + 0.4 * shelter, 0.3 + 0.6 * shelter, bare);
        var guessed = Noise.SmoothStep(-0.12, 0.12, LatticeNoise.Fbm(position / 1_800, seed + 1901, 3) + bare) * (1 - shelter);

        return (float)double.Lerp(seen, guessed, Noise.SmoothStep(90, 220, point.Spacing));

    }

    // Land below the sea is lifted just clear of it: the sea is drawn over everything lower.
    private static double Dry(double height) => height > 2 ? height : 0.3 + 1.7 * Math.Exp((height - 2) / 1.7);

    private static double SeaBed(double away, in ReliefPoint point) {

        // No step at the waterline, which would follow the corners of the mesh.
        var near = 0.15 * Noise.SmoothStep(0, 15, away) + away * BedSlope;
        var far = Math.Max(-point.SeaBed, 1.5);

        return -double.Lerp(near, Math.Max(far, Math.Min(near, 6)), Noise.SmoothStep(0, 3.5 * point.Texel, away));

    }

    // 1 for wavelengths the measurements are too coarse to hold, 0 for those they carry themselves.
    private static double Missing(double wavelength, double spacing) => 1 - Noise.SmoothStep(2.4, 4.8, wavelength / spacing);

    // Metres a shore wanders from where the measurements put it, less far the finer they are.
    private double Fray(double3 position, double resolution, in ReliefPoint point) {

        var reach = 3 * point.Spacing;

        if (Math.Abs(point.Shore) >= reach) {

            return 0;

        }

        var sum = 0.0;
        var wavelength = Longest / 2;
        var q = position / wavelength;

        for (var i = 0; i < 10; i++) {

            var carried = Noise.Band(wavelength, resolution);

            if (carried <= 0) {

                break;

            }

            var missing = Missing(wavelength, point.Spacing);

            if (missing > 0) {

                sum += LatticeNoise.Gradient(q, seed + 71 + (uint)i * 0x9E3779B9u) * wavelength * 0.2 * missing * carried;

            }

            wavelength *= 0.5;
            q = Noise.Rotate(q) * 2;

        }

        return sum * (1 - Noise.SmoothStep(0.4 * reach, reach, Math.Abs(point.Shore)));

    }

    // Metres the made shapes add: gullies that run down the slope and branch, then broken rock and hummocks.
    private double Shapes(double3 position, double3 up, double resolution, in ReliefPoint point, double steepness, out double3 slope) {

        var sum = 0.0;
        var wavelength = Longest;

        slope = point.Gradient;

        for (var i = 0; i < GullyOctaves; i++) {

            var carried = Noise.Band(wavelength, resolution);

            if (carried <= 0) {

                return sum;

            }

            var missing = Missing(wavelength, point.Spacing);
            var steep = slope.Length();

            if (missing > 0 && steep > 0.008) {

                var across = double3.Cross(up, slope) / steep;
                var cell = wavelength * CellWaves;
                var wave = LatticeNoise.Phasor(position / cell + new double3(17.3 * i), across * CellWaves, seed + 307 + (uint)i * 0x9E3779B9u, out var quadrature);
                var length = Math.Sqrt(wave * wave + quadrature * quadrature);
                var whole = Math.Min(2.2, 1 / Math.Max(length, 1e-6));

                wave *= whole;
                quadrature *= whole;

                // Eased so that crests and valley floors, where the slope turns over, stay whole.
                var rest = 1 - Math.Clamp((steep - 0.008) / 0.7, 0, 1);
                var strength = missing * carried * (1 - rest * rest) * GullyDepth * wavelength;

                // Between a sine and a sharp ridge over a sharp channel.
                sum += strength * (0.45 * wave + 0.55 * (Math.Asin(Math.Clamp(wave, -1, 1)) * (2 / Math.PI)));
                slope += across * (Turning * strength * quadrature * Math.Tau / wavelength);

            }

            wavelength *= 0.5;

        }

        // Rock breaks up where it stands steep; elsewhere the ground only rolls.
        var rock = Noise.SmoothStep(0.25, 0.9, slope.Length());

        wavelength = Longest / 2;

        var q = position / wavelength;

        for (var i = 0; i < RoughOctaves; i++) {

            var carried = Noise.Band(wavelength, resolution);

            if (carried <= 0) {

                break;

            }

            var missing = Missing(wavelength, point.Spacing);

            if (missing > 0) {

                var height = 0.0035 + 0.02 * Math.Min(steepness, 1) + (wavelength < 90 ? 0.055 * rock : 0) + (wavelength < 12 ? 0.006 : 0);

                sum += LatticeNoise.Gradient(q, seed + 401 + (uint)i * 0x9E3779B9u) * wavelength * height * missing * carried;

            }

            wavelength *= 0.5;
            q = Noise.Rotate(q) * 2;

        }

        return sum;

    }

    // Metres between the ledges of hard beds in dry country, thick ones and the thin ones between.
    private static readonly double[] Ledges = [14, 3.7];

    // The way snow drifts and dry ground hummocks run, as a fixed direction: over the reach of a view it hardly turns.
    private static readonly double3 Streaming = double3.Normalize(new double3(0.42, 0.35, 0.84));

    // Metres the climate adds: in dry country slopes step down over hard beds, and flats hummock where the wind works them; in the cold it carves drifts.
    private double Weathered(double3 position, double3 direction, double resolution, double height, double steepness, double slope) {

        if (resolution > 20) {

            return 0;

        }

        var arid = 1 - Noise.SmoothStep(0.24, 0.42, climate.Moisture(direction));
        var sum = 0.0;

        if (arid > 0 && steepness > 0.12) {

            var strength = arid * Noise.SmoothStep(0.12, 0.4, steepness) * (1 - Noise.SmoothStep(1.6, 2.4, slope));

            for (var i = 0; i < Ledges.Length; i++) {

                var carried = Noise.Band(Ledges[i] / Math.Max(steepness, 0.12), resolution);

                if (carried <= 0) {

                    break;

                }

                // Beds undulate and dip.
                var at = (height + sum + 0.9 * Ledges[i] * LatticeNoise.Gradient(position / (9 * Ledges[i]), seed + 2101 + (uint)i) + 2.4 * Ledges[i] * LatticeNoise.Gradient(position / (43 * Ledges[i]), seed + 2131 + (uint)i)) / Ledges[i];
                var bed = Math.Floor(at);

                // Few beds are hard enough to stand out: steps at every one ring a slope like contour lines.
                var hard = Noise.SmoothStep(0.42, 0.85, Noise.Hash((int)bed, 2141, i, seed));

                if (hard <= 0) {

                    continue;

                }

                // They break off along the slope, and talus buries whole stretches of them.
                var bared = Noise.SmoothStep(-0.05, 0.28, LatticeNoise.Gradient(position / (6 * Ledges[i]) + new double3(17.3 * bed), seed + 2111 + (uint)i));

                bared *= Noise.SmoothStep(-0.12, 0.22, LatticeNoise.Gradient(position / (31 * Ledges[i]), seed + 2121 + (uint)i));

                var eased = at - Math.Sin(at * Math.Tau) / Math.Tau;

                eased -= 0.8 * Math.Sin(eased * Math.Tau) / Math.Tau;
                sum += (eased - at) * Ledges[i] * strength * hard * bared * carried;

            }

        }

        var gentle = 1 - Noise.SmoothStep(0.25, 0.7, slope);

        if (resolution > 3 || gentle <= 0) {

            return sum;

        }

        var cold = 1 - Noise.SmoothStep(1, 4.5, Climate.Temperature(direction, height));

        if (cold <= 0 && arid <= 0) {

            return sum;

        }

        // Drawn out along the wind.
        var drawn = position - Streaming * (0.72 * double3.Dot(position, Streaming));
        var wavelength = 13.0;

        for (var i = 0; i < 4; i++) {

            var carried = Noise.Band(wavelength, resolution);

            if (carried <= 0) {

                break;

            }

            var wave = LatticeNoise.Gradient(drawn / wavelength, seed + 2203 + (uint)i);

            // Drifts are rounded swells under sharp crests.
            var crest = 0.6 - Math.Sqrt(wave * wave + 0.006) * 2;

            sum += gentle * carried * wavelength * (cold * (0.03 * crest + 0.02 * wave) + (1 - cold) * arid * 0.022 * wave);
            wavelength *= 0.42;

        }

        return sum;

    }

    private void Cover(double3 position, double3 direction, double resolution, in ReliefPoint point, in Backdrop backdrop, ref TerrainSample sample) {

        if (sample.Water > 0) {

            sample.Tone = backdrop.Tone;

            return;

        }

        var temperature = Climate.Temperature(direction, sample.Height) + backdrop.Warmth;

        sample.Temperature = (float)temperature;
        sample.Moisture = backdrop.Moisture;
        sample.Tone = backdrop.Tone;

        // Two ragged fields; every kind leans on its own mix of them, so borders interlock rather than fade.
        var a = 0.0;
        var b = 0.0;
        var wavelength = Longest / 2;
        var q = position / wavelength;

        for (var i = 0; i < 9; i++) {

            var carried = Noise.Band(wavelength, resolution);

            if (carried <= 0) {

                break;

            }

            var missing = Missing(wavelength, 1.6 * point.Spacing) * carried;

            if (missing > 0) {

                var size = Math.Sqrt(Math.Sqrt(Math.Min(wavelength / (3 * point.Spacing), 1))) * missing;

                LatticeNoise.Pair(q, seed + 1501 + (uint)i * 0x9E3779B9u, out var first, out var second);
                a += size * first;
                b += size * second;

            }

            wavelength *= 0.5;
            q = Noise.Rotate(q) * 2;

        }

        var total = 0f;

        for (var k = 0; k < GroundShares.Count; k++) {

            if (point.Shares[k] <= 0.004f) {

                continue;

            }

            var (sin, cos) = Leanings[k];

            // Squared, so the leader keeps its ground.
            sample.Shares[k] = point.Shares[k] * point.Shares[k] * MathF.Exp((float)(cos * a + sin * b));
            total += sample.Shares[k];

        }

        for (var k = 0; k < GroundShares.Count; k++) {

            sample.Shares[k] /= total;

        }

        var shares = sample.Shares;
        var forest = shares[(int)GroundKind.Forest];

        sample.Canopy = forest;
        sample.Cover = Classify(shares, point.Mangrove, temperature, sample);

        // The sea's own shore is sand, then dunes held by grass and scrub.
        if (sample.Sand > 0.5f && sample.WaterLevel == 0 && sample.ShoreDistance < PlanetTerrain.BeachReach && sample.Height < 6 && sample.Cover is not (TerrainCover.Mangrove or TerrainCover.Snow)) {

            sample.Canopy *= (float)Noise.SmoothStep(0.6 * PlanetTerrain.BeachReach, PlanetTerrain.BeachReach, sample.ShoreDistance);
            sample.Cover = TerrainCover.Bare;

        }

    }

    private static TerrainCover Classify(in GroundShares shares, float mangrove, double temperature, in TerrainSample sample) {

        var best = 0;

        for (var k = 1; k < GroundShares.Count; k++) {

            best = shares[k] > shares[best] ? k : best;

        }

        return (GroundKind)best switch {

            GroundKind.Forest => temperature < 5 ? TerrainCover.NeedleForest : temperature < 13 ? TerrainCover.MixedForest : TerrainCover.BroadleafForest,
            GroundKind.Shrub => sample.Moisture < 0.2 ? TerrainCover.Sparse : TerrainCover.Shrub,
            GroundKind.Bare => TerrainCover.Bare,
            GroundKind.Snow => TerrainCover.Snow,
            GroundKind.Wetland => mangrove > 0.5f ? TerrainCover.Mangrove : TerrainCover.Wetland,
            GroundKind.Tundra => TerrainCover.Tundra,
            _ => TerrainCover.Grass,

        };

    }

}
