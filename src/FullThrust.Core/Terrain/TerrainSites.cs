using Brutal.Numerics;
using FullThrust.Core.Space;

namespace FullThrust.Core.Terrain;

// Graded ground around sites such as launch complexes: a level plateau, then an engineered apron easing back into the natural ground.
public sealed class TerrainSites {

    private readonly TerrainSite[] _sites;
    private readonly TerrainCover[] _covers;
    private readonly bool[] _shores;
    private readonly double _radius;
    private readonly bool _ocean;

    // Those with a pit, and what turns the body's axes into each one's own.
    private readonly (PitData? Hole, doubleQuat Turn)[] _pits;

    // Metres inland over which an apron gives way to the water's edge, so it never moves a shore; the distance to it is not known beyond.
    private const double ShoreGrade = 80;

    // Metres over which the edge of filled water wanders in and out.
    private const double FillWander = 420;

    // Rise a metre of filled ground out of the water.
    private const double ToeSlope = 0.04;

    // Metres past its flat ground that a site is filled into the water, on average, and the least and the most.
    private const double Fill = 60;
    private const double LeastFill = 25;
    private const double MostFill = 110;

    // Metres more for each that it stands over the water, so its banks are slopes that grass holds on rather than walls.
    private const double Bank = 8;
    private const double HighestBank = 12;

    // Between which each site's flat ground stretches; both its middle for a round one.
    private readonly (double3 From, double3 To)[] _spines;

    // natural gives the undisturbed height at a direction; it runs once per site, here.
    public TerrainSites(IReadOnlyList<SiteData> data, double radius, bool ocean, Func<double3, double> natural) {

        _radius = radius;
        _sites = new TerrainSite[data.Count];
        _covers = new TerrainCover[data.Count];
        _shores = [.. data.Select(s => s.Shores)];
        _ocean = ocean;
        _spines = new (double3, double3)[data.Count];
        _pits = new (PitData?, doubleQuat)[data.Count];

        for (var i = 0; i < _sites.Length; i++) {

            var site = data[i];
            var latitude = site.LatitudeDeg * Math.PI / 180;
            var longitude = site.LongitudeDeg * Math.PI / 180;
            var direction = Direction(latitude, longitude);
            var height = site.Level ?? natural(direction);

            if (ocean) {

                height = Math.Max(height, site.MinimumHeight);

            }

            var frame = Frame(direction, site.BearingDeg);

            _pits[i] = (site.Pit, doubleQuat.Conjugate(frame));
            _sites[i] = new TerrainSite(site.Name, latitude, longitude, direction, height - (site.Pit?.Depth ?? 0), site.Radius, site.Blend, frame);
            _covers[i] = string.IsNullOrEmpty(site.Cover) ? TerrainCover.Grass : TerrainCovers.Parse(site.Cover);
            _spines[i] = site.Toward is [var endLatitude, var endLongitude] ? (direction, Direction(endLatitude * Math.PI / 180, endLongitude * Math.PI / 180)) : site.Runway is { } strip ? Ends(strip, radius) : (direction, direction);

        }

    }

    public IReadOnlyList<TerrainSite> Sites => _sites;

    // Matches CelestialSystem.BodyFixedPoint.
    public static double3 Direction(double latitude, double longitude) {

        var cosLatitude = Math.Cos(latitude);

        return new double3(cosLatitude * Math.Cos(longitude), Math.Sin(latitude), -cosLatitude * Math.Sin(longitude));

    }

    // A site's axes: with a bearing z points away from it, so that 0 puts x to the east and z to the south; without one they are the body's own, brought here the shortest way.
    public static doubleQuat Frame(double3 up, double? bearingDeg) {

        var shortest = SpaceMath.FromTo(double3.UnitY, up);

        if (bearingDeg is not { } bearing) {

            return shortest;

        }

        var east = double3.Normalize(double3.Cross(double3.UnitY, up));
        var north = double3.Cross(up, east);
        var turn = bearing * Math.PI / 180;
        var across = east * Math.Cos(turn) - north * Math.Sin(turn);
        var angle = Math.Atan2(-double3.Dot(across, shortest * double3.UnitZ), double3.Dot(across, shortest * double3.UnitX));

        return doubleQuat.Normalize(shortest * doubleQuat.CreateFromAxisAngle(double3.UnitY, angle));

    }

    // Of a strip's hard ground, its overruns included.
    private static (double3, double3) Ends(RunwayData strip, double radius) {

        var up = Direction(strip.LatitudeDeg * Math.PI / 180, strip.LongitudeDeg * Math.PI / 180);
        var east = double3.Normalize(double3.Cross(double3.UnitY, up));
        var heading = strip.HeadingDeg * Math.PI / 180;
        var ahead = double3.Cross(up, east) * Math.Cos(heading) + east * Math.Sin(heading);

        double3 At(double along) => up * Math.Cos(along / radius) + ahead * Math.Sin(along / radius);

        return (At(-strip.Overrun), At(strip.Length + strip.Overrun));

    }

    private double Distance(int site, double3 direction) => SegmentDistance(direction, _spines[site].From, _spines[site].To) * _radius;

    // 1 on the plateau, falling to 0 where natural ground resumes; callers fade fine relief with it so the apron stays smooth.
    public double Influence(double3 direction) {

        var influence = 0.0;

        for (var i = 0; i < _sites.Length; i++) {

            ref readonly var site = ref _sites[i];

            var distance = Distance(i, direction);

            if (distance >= site.Radius + site.Blend) {

                continue;

            }

            influence = Math.Max(influence, 1 - SmoothStep(site.Radius, site.Radius + site.Blend, distance));

        }

        return influence;

    }

    public void Apply(double3 direction, ref TerrainSample sample) {

        // Every site goes by the shore as nature left it: one beside another would take the edge of its fill for a cliff.
        var shore = sample.ShoreDistance;
        var most = 0.0;
        var width = 0.0;

        var natural = sample.Height;
        var top = 0.0;
        var shares = 0.0;

        for (var i = 0; i < _sites.Length; i++) {

            ref readonly var site = ref _sites[i];

            var distance = Distance(i, direction);

            if (distance >= site.Radius + site.Blend) {

                continue;

            }

            var t = Math.Clamp((distance - site.Radius) / site.Blend, 0, 1);
            var fill = Fill;
            var level = site.Height + (_pits[i].Hole?.Depth ?? 0);

            // Smootherstep keeps the apron's slope and curvature continuous at both ends, so no crease shows in the lighting.
            var grade = 1 - t * t * t * (t * (t * 6 - 15) + 10);

            if (_ocean && _shores[i]) {

                grade *= SmoothStep(0, ShoreGrade, shore);

            } else if (_ocean && t > 0) {

                // Fill runs further out in some places than in others, or its edge would be a circle.
                fill = Math.Clamp(Fill + 180 * LatticeNoise.Fbm(direction * (_radius / FillWander), (uint)i, 3), LeastFill, MostFill) + Bank * Math.Clamp(level - sample.WaterLevel, 0, HighestBank);

                grade *= double.Lerp(1, SmoothStep(0, ShoreGrade, shore), SmoothStep(0, fill, distance - site.Radius));

            }

            sample.Height = double.Lerp(sample.Height, level, grade);

            // On its own flat ground a site alone says how high that lies.
            var share = grade / (1 - grade + 1e-9);

            top += share * level;
            shares += share;

            if (grade > most) {

                (most, width) = (grade, fill);

            }

            if (grade > 0.35 && sample.Cover != TerrainCover.None) {

                sample.Canopy *= (float)(1 - grade);
                sample.Cover = _covers[i];

            }

        }

        sample.Feature *= (float)(1 - most);
        sample.Ocean *= (float)(1 - most);
        sample.Water *= (float)(1 - most);
        sample.Sand *= (float)(1 - most);

        // Over water the shore is drawn where the grading is half done. Bed and bank meet there on one gentle slope: the waterline would follow the corners of the mesh round any bend.
        if (_ocean && most > 0 && shore < ShoreGrade) {

            var side = 2 * most - 1;
            var far = Math.Abs(side);
            var foot = Math.Max(natural, sample.WaterLevel + side * (1 - far) * ToeSlope * width / 3);
            var filled = double.Lerp(foot, side > 0 ? top / shares : natural, far * far * (2 - far));

            sample.Height = double.Lerp(filled, sample.Height, SmoothStep(0, ShoreGrade, shore));

        }

        // Filled ground draws its own edge where the grading passes one half, by the metres to it: a mere step there would follow the grid.
        if (most > 0) {

            var edge = (2 * most - 1) * width / 3;

            shore = most > 0.5 ? (float)(Math.Max(shore, 0) + edge + SmoothStep(0.75, 1, most) * TerrainSample.FarShore) : shore > 0 ? shore : (float)Math.Max(shore, edge / (2 * most));

        }

        sample.ShoreDistance = Math.Min(shore, TerrainSample.FarShore);

        // Dug once all is level, or a site beside it would fill the pit again.
        for (var i = 0; i < _sites.Length; i++) {

            if (_pits[i].Hole is { } pit && Distance(i, direction) < _sites[i].Radius) {

                var place = _pits[i].Turn * (direction * _radius);

                sample.Height += pit.Rise(place.X, place.Z) - pit.Depth;

            }

        }

    }

    private static double SegmentDistance(double3 p, double3 a, double3 b) {

        var ab = b - a;
        var t = Math.Clamp(double3.Dot(p - a, ab) / Math.Max(double3.Dot(ab, ab), 1e-30), 0, 1);

        return (p - (a + ab * t)).Length();

    }

    private static double SmoothStep(double edge0, double edge1, double x) {

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);

        return t * t * (3 - 2 * t);

    }

}
