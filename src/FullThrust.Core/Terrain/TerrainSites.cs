using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// Graded ground around sites such as launch complexes: a level plateau, then an engineered apron easing back into the natural ground.
public sealed class TerrainSites {

    private readonly TerrainSite[] _sites;
    private readonly TerrainCover[] _covers;
    private readonly double _radius;

    // natural gives the undisturbed height at a direction; it runs once per site, here.
    public TerrainSites(IReadOnlyList<SiteData> data, double radius, bool ocean, Func<double3, double> natural) {

        _radius = radius;
        _sites = new TerrainSite[data.Count];
        _covers = new TerrainCover[data.Count];

        for (var i = 0; i < _sites.Length; i++) {

            var site = data[i];
            var latitude = site.LatitudeDeg * Math.PI / 180;
            var longitude = site.LongitudeDeg * Math.PI / 180;
            var direction = Direction(latitude, longitude);
            var height = natural(direction);

            if (ocean) {

                height = Math.Max(height, site.MinimumHeight);

            }

            _sites[i] = new TerrainSite(site.Name, latitude, longitude, direction, height, site.Radius, site.Blend);
            _covers[i] = string.IsNullOrEmpty(site.Cover) ? TerrainCover.Grass : TerrainCovers.Parse(site.Cover);

        }

    }

    public IReadOnlyList<TerrainSite> Sites => _sites;

    // Matches CelestialSystem.BodyFixedPoint.
    public static double3 Direction(double latitude, double longitude) {

        var cosLatitude = Math.Cos(latitude);

        return new double3(cosLatitude * Math.Cos(longitude), Math.Sin(latitude), -cosLatitude * Math.Sin(longitude));

    }

    // 1 on the plateau, falling to 0 where natural ground resumes; callers fade fine relief with it so the apron stays smooth.
    public double Influence(double3 direction) {

        var influence = 0.0;

        for (var i = 0; i < _sites.Length; i++) {

            ref readonly var site = ref _sites[i];

            var distance = (direction - site.Direction).Length() * _radius;

            if (distance >= site.Radius + site.Blend) {

                continue;

            }

            influence = Math.Max(influence, 1 - SmoothStep(site.Radius, site.Radius + site.Blend, distance));

        }

        return influence;

    }

    public void Apply(double3 direction, ref TerrainSample sample) {

        for (var i = 0; i < _sites.Length; i++) {

            ref readonly var site = ref _sites[i];

            var distance = (direction - site.Direction).Length() * _radius;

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

                sample.Cover = _covers[i];
                sample.NeighbourShare *= (float)(1 - grade);

            }

        }

    }

    private static double SmoothStep(double edge0, double edge1, double x) {

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);

        return t * t * (3 - 2 * t);

    }

}
