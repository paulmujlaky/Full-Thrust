using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// An airless body's surface: the measured heights, finer patches where there are any, and craters and rolling ground below what either was fine enough to see.
public sealed class MoonGround : IGround {

    private readonly Landmass _landmass;
    private readonly ReliefField? _relief;
    private readonly RegolithField _field;
    private readonly TerrainPatch[] _patches;
    private readonly double _radius;

    public MoonGround(Landmass landmass, ReliefField? relief, IReadOnlyList<TerrainPatch> patches, double radius, uint seed) {

        _landmass = landmass;
        _relief = relief;
        _patches = [.. patches];
        _radius = radius;
        _field = new RegolithField(radius, seed);

        // The finer heights reach a little past the smoothed ones.
        Lowest = _patches.Select(p => p.MinHeight).Append(landmass.MinHeight).Min() - RegolithField.Deepest - 600;
        Highest = _patches.Select(p => p.MaxHeight).Append(landmass.MaxHeight).Max() + RegolithField.Tallest + 600;

    }

    public double Lowest { get; }

    public double Highest { get; }

    public void Sample(double3 direction, double resolution, bool surface, out TerrainSample sample) {

        resolution = Math.Max(resolution, 0.05);

        var position = direction * _radius;
        var place = new Place(position, new float3((float)direction.X, (float)direction.Y, (float)direction.Z), (float)Math.Clamp(_landmass.Sample(LandmassChannel.Mare, direction), 0, 1), 1, resolution);
        var height = (double)_landmass.Sample(LandmassChannel.Height, direction);

        if (_relief is not null) {

            _relief.Sample(direction, resolution, false, out var point);
            height = point.Land;
            place = place with { Rugged = (float)RegolithField.Ruggedness(point.Gradient.Length()) };

        }

        var relief = new RegolithRelief();
        var octave = 0;

        foreach (var patch in _patches) {

            var measured = patch.Sample(position, out var weight);

            if (weight <= 0) {

                continue;

            }

            if (weight < 1) {

                octave = Add(place, octave, patch.Detail, ref relief);

            }

            while (octave < RegolithField.Octaves && RegolithField.Radius(octave) > patch.Detail) {

                octave++;

            }

            height += relief.Height;
            height += (measured - height) * weight;
            relief.Height = 0;
            relief.Ejecta *= (float)(1 - weight);

        }

        Add(place, octave, 0, ref relief);

        sample = new TerrainSample {

            Height = height + relief.Height,
            ShoreDistance = TerrainSample.FarShore,
            Moisture = place.Mare,
            Feature = relief.Ejecta,
            Cover = place.Mare > 0.5 ? TerrainCover.Mare : TerrainCover.Highland,

        };

    }

    private readonly record struct Place(double3 Position, float3 Up, float Mare, float Rugged, double Resolution);

    // Adds the octaves from one on whose craters are larger than smallest, and returns the next.
    private int Add(in Place place, int octave, double smallest, ref RegolithRelief relief) {

        for (; octave < RegolithField.Octaves && RegolithField.Radius(octave) > smallest; octave++) {

            var carried = RegolithField.Carried(octave, place.Resolution);

            if (carried <= 0) {

                break;

            }

            _field.Apply(place.Position, place.Up, octave, place.Mare, place.Rugged, (float)carried, ref relief);

        }

        return octave;

    }

}
