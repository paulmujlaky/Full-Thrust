using Brutal.Numerics;
using FullThrust.Core.Scatter;

namespace FullThrust.Core.Tests;

public class GroundWindTests {

    private const double Radius = 6371000;
    private const double Size = 30;
    private const double Frame = 1.0 / 60;

    private static readonly double3 Camera = double3.Normalize(new double3(0.6, 0.4, 0.7)) * Radius;
    private static readonly double3 East = double3.Normalize(double3.Cross(double3.UnitY, Camera));

    // Noise cells of a ground point, as Shaders/scatter_cull.comp finds them.
    private static double2 Cells(GroundWind wind, double3 camera, double3 point, bool before = false) {

        var away = point - camera;
        var at = before ? wind.GustsBefore : wind.Gusts;

        return new double2(at.X, at.Y) + new double2(double3.Dot(away, wind.AxisX), double3.Dot(away, wind.AxisZ)) / wind.Size;

    }

    private static double Apart(double2 a, double2 b) {

        static double Wrapped(double d) => d - GroundWind.Period * Math.Round(d / GroundWind.Period);

        return Math.Sqrt(Math.Pow(Wrapped(a.X - b.X), 2) + Math.Pow(Wrapped(a.Y - b.Y), 2));

    }

    [Fact]
    public void GustsTravelDownwindAtTheSpeedOfTheWind() {

        var wind = new GroundWind();

        wind.Advance(0, Camera, East * 6, 0.3, Size, Frame);

        var start = Cells(wind, Camera, Camera);

        for (var i = 0; i < 600; i++) {

            wind.Advance(0, Camera, East * 6, 0.3, Size, Frame);

        }

        // What was here ten seconds ago is now sixty metres downwind.
        Assert.InRange(Apart(start, Cells(wind, Camera, Camera + East * 60)), 0, 1e-3);

    }

    [Fact]
    public void NothingJumpsWhenTheWindTurnsAndFreshens() {

        var wind = new GroundWind();
        var north = double3.Cross(double3.Normalize(Camera), East);

        for (var i = 0; i < 36000; i++) {

            wind.Advance(0, Camera, East * 5, 0.2, Size, Frame);

        }

        for (var i = 0; i < 1200; i++) {

            var (last, direction, strength) = (Cells(wind, Camera, Camera), wind.Direction, wind.Strength);

            wind.Advance(0, Camera, north * 25, 1, Size, Frame);

            // The way gusts come in a frame, and last frame's state exactly as it was.
            Assert.InRange(Apart(last, Cells(wind, Camera, Camera)), 0, 25 * Frame / Size + 1e-9);
            Assert.InRange(Apart(last, Cells(wind, Camera, Camera, before: true)), 0, 1e-9);
            Assert.Equal(direction, wind.DirectionBefore);
            Assert.Equal(strength, wind.StrengthBefore);

        }

        Assert.InRange((wind.Direction - north).Length(), 0, 0.01);

    }

}
