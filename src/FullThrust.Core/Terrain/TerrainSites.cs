using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// Graded ground around sites such as launch complexes: a level plateau, then an engineered apron easing back into the natural ground.
public sealed class TerrainSites {

    private readonly TerrainSite[] _sites;
    private readonly TerrainCover[] _covers;
    private readonly double _radius;
    private readonly double[] _land;
    private readonly double[] _minimum;
    private readonly double3[] _landEnds;

    // Between which each site's flat ground stretches; both its middle for a round one.
    private readonly (double3 From, double3 To)[] _spines;

    // natural gives the undisturbed height at a direction; it runs once per site, here.
    public TerrainSites(IReadOnlyList<SiteData> data, double radius, bool ocean, Func<double3, double> natural) {

        _radius = radius;
        _sites = new TerrainSite[data.Count];
        _covers = new TerrainCover[data.Count];
        _land = data.Select(s => s.Land).ToArray();
        _minimum = data.Select(s => s.MinimumHeight).ToArray();
        _landEnds = new double3[data.Count];
        _spines = new (double3, double3)[data.Count];

        for (var i = 0; i < _sites.Length; i++) {

            var site = data[i];
            var latitude = site.LatitudeDeg * Math.PI / 180;
            var longitude = site.LongitudeDeg * Math.PI / 180;
            var direction = Direction(latitude, longitude);
            var height = site.Level ?? natural(direction);

            if (ocean) {

                height = Math.Max(height, site.MinimumHeight);

            }

            _sites[i] = new TerrainSite(site.Name, latitude, longitude, direction, height, site.Radius, site.Blend);
            _covers[i] = string.IsNullOrEmpty(site.Cover) ? TerrainCover.Grass : TerrainCovers.Parse(site.Cover);
            _landEnds[i] = site.LandToward is [var toLatitude, var toLongitude] ? Direction(toLatitude * Math.PI / 180, toLongitude * Math.PI / 180) : direction;
            _spines[i] = site.Toward is [var endLatitude, var endLongitude] ? (direction, Direction(endLatitude * Math.PI / 180, endLongitude * Math.PI / 180)) : site.Runway is { } strip ? Ends(strip, radius) : (direction, direction);

        }

    }

    public IReadOnlyList<TerrainSite> Sites => _sites;

    // Matches CelestialSystem.BodyFixedPoint.
    public static double3 Direction(double latitude, double longitude) {

        var cosLatitude = Math.Cos(latitude);

        return new double3(cosLatitude * Math.Cos(longitude), Math.Sin(latitude), -cosLatitude * Math.Sin(longitude));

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

        Raise(direction, ref sample);


        for (var i = 0; i < _sites.Length; i++) {

            ref readonly var site = ref _sites[i];

            var distance = Distance(i, direction);

            if (distance >= site.Radius + site.Blend) {

                continue;

            }

            var t = Math.Clamp((distance - site.Radius) / site.Blend, 0, 1);
            // Smootherstep keeps the apron's slope and curvature continuous at both ends, so no crease shows in the lighting.
            var grade = 1 - t * t * t * (t * (t * 6 - 15) + 10);

            sample.Height += (site.Height - sample.Height) * grade;
            sample.Feature *= (float)(1 - grade);
            sample.Ocean *= (float)(1 - grade);
            sample.Water *= (float)(1 - grade);

            if (grade > 0.35 && sample.Cover != TerrainCover.None) {

                sample.Canopy *= (float)(1 - grade);
                sample.Cover = _covers[i];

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


    // A ragged stretch of land around a coastal site, rising from the sea to just above the pad's minimum height.
    private void Raise(double3 direction, ref TerrainSample sample) {

        for (var i = 0; i < _sites.Length; i++) {

            if (_land[i] <= 0) {

                continue;

            }

            ref readonly var site = ref _sites[i];
            var distance = SegmentDistance(direction, site.Direction, _landEnds[i]) * _radius;

            if (distance >= _land[i] * 1.4) {

                continue;

            }

            var ragged = 1 + 0.28 * Noise.Fbm(direction * _radius / (_land[i] * 0.45), 0x51735u + (uint)i, 5, 0.55);
            var t = distance / (_land[i] * ragged);
            var raise = 1 - Noise.SmoothStep(0.5, 1, t);
            var target = double.Lerp(sample.Height, _minimum[i] + 1, raise);

            if (target <= sample.Height) {

                continue;

            }

            var wasWater = sample.Water >= 0.5f;

            // The raised land draws its own coast, climbing off the sea floor across the outer half of its reach.
            var x = Math.Clamp((t - 0.5) / 0.5, 0, 1);
            var rise = (_minimum[i] + 1 - sample.Height) * 6 * x * (1 - x) / (0.5 * _land[i] * ragged);
            var shore = (float)Math.Min(Math.Max(target, 0) / Math.Max(rise, 1e-6), TerrainPoint.FarShore);

            sample.ShoreDistance = wasWater ? shore : Math.Max(sample.ShoreDistance, shore);
            sample.Height = target;

            var sea = (float)(1 - Noise.SmoothStep(-0.25, 0.25, target));

            sample.Ocean = Math.Min(sample.Ocean, sea);
            sample.Water = sample.WaterLevel == 0 ? Math.Min(sample.Water, sea) : sample.Water;

            if (wasWater && sample.Water < 0.5f) {

                sample.Cover = _covers[i];

            }

        }

    }

}
