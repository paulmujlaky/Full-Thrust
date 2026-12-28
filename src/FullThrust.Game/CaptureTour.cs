using System.Globalization;
using Brutal.Numerics;

namespace FullThrust.Game;

// Places photographed one after another in a single run, from --tour: a text file with a line for each.
public sealed class CaptureTour {

    // Frames a stop is given at least and at most, and those the ground has to have been still for.
    private const int Shortest = 90;
    private const int Longest = 900;
    private const int Still = 45;

    private readonly Stop[] _stops;

    private int _index;
    private int _frames;
    private int _still;

    private CaptureTour(Stop[] stops) {

        _stops = stops;

    }

    // Latitude, longitude and the camera's aim in degrees; height in metres above the ground.
    public readonly record struct Stop(string Name, double3 Site, double Pitch, double Yaw, float2 Sun, string Body);

    public Stop Current => _stops[Math.Min(_index, _stops.Length - 1)];

    public bool Done => _index >= _stops.Length;

    // name latitude longitude height pitch yaw [sun azimuth, sun elevation, body]
    public static CaptureTour Load(string path) => new(File.ReadLines(path).Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length >= 6 && p[0][0] != '#').Select(p => {

        double At(int i, double fallback) => i < p.Length ? double.Parse(p[i], CultureInfo.InvariantCulture) : fallback;

        return new Stop(p[0], new double3(At(1, 0), At(2, 0), At(3, 0)), At(4, 0), At(5, 0), new float2((float)At(6, 135), (float)At(7, 40)), p.Length > 8 ? p[8] : "Earth");

    }).ToArray());

    // True on the frame to photograph; busy while ground is still being built.
    public bool Settle(bool busy) {

        _frames++;
        _still = busy ? 0 : _still + 1;

        return _frames >= Shortest && _still >= Still || _frames >= Longest;

    }

    public void Next() {

        _index++;
        _frames = 0;
        _still = 0;

    }

}
