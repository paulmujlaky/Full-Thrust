using Brutal.Numerics;
using FullThrust.Core.Space;
using FullThrust.Game.Rendering.Weather;

namespace FullThrust.Game.Rendering.Clouds;

// Where the maps clouds are worked out on lie: over the face of a cube the eye is above, in the frame of the noise clouds are cut from. Texels fixed there float along with the clouds, so nothing crawls as the eye moves or the wind blows.
public sealed class CloudGrid(WeatherSystem weather) {

    // How much further the eye must lean towards another face before the maps move over to it.
    private const double Hold = 1.08;

    private int _face = -1;

    // Raised each time the maps move to another face, which leaves nothing in them of use.
    public int Moves { get; private set; }

    // Metres along the face to the point under the eye.
    public double2 Eye { get; private set; }

    public void Fill(ref FrameUniforms uniforms) {

        if (weather.Body is not { } body) {

            _face = -1;

            return;

        }

        var toBody = doubleQuat.Conjugate(weather.Turn);
        var toNoise = weather.CloudDrift * toBody;
        var eye = double3.Normalize(weather.CloudDrift * weather.Nadir);
        var face = Nearest(eye);

        if (_face < 0 || face != _face && double3.Dot(eye, Axis(face)) > Hold * double3.Dot(eye, Axis(_face))) {

            _face = face;
            Moves++;

        }

        var up = Axis(_face);
        var east = double3.Cross(Math.Abs(up.Y) < 0.5 ? double3.UnitY : double3.UnitX, up);
        var north = double3.Cross(up, east);
        var height = double3.Dot(eye, up);
        var back = doubleQuat.Conjugate(toNoise);

        Eye = new double2(Math.Atan2(double3.Dot(eye, east), height), Math.Atan2(double3.Dot(eye, north), height)) * body.Radius;

        uniforms.CloudGridEast = new float4(SpaceMath.ToFloat(back * east), (float)Eye.X);
        uniforms.CloudGridNorth = new float4(SpaceMath.ToFloat(back * north), (float)Eye.Y);
        uniforms.CloudGridUp = new float4(SpaceMath.ToFloat(back * up), 0);

    }

    private static int Nearest(double3 direction) {

        var best = 0;

        for (var face = 1; face < 6; face++) {

            best = double3.Dot(direction, Axis(face)) > double3.Dot(direction, Axis(best)) ? face : best;

        }

        return best;

    }

    private static double3 Axis(int face) => face switch {

        0 => double3.UnitX,
        1 => -double3.UnitX,
        2 => double3.UnitY,
        3 => -double3.UnitY,
        4 => double3.UnitZ,
        _ => -double3.UnitZ,

    };

}
