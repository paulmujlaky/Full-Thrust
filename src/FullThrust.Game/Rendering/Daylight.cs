using Brutal.Numerics;
using FullThrust.Core.Bodies;

namespace FullThrust.Game.Rendering;

// A camera's daylight preset: gains that render the noon sun, seen through the home atmosphere straight overhead, as neutral white.
public static class Daylight {

    public static float3 WhiteBalance(CelestialSystem system) {

        var sun = system.Sun.Color;
        var white = new double3(sun.X, sun.Y, sun.Z);

        foreach (var body in system.Bodies) {

            if (body.Atmosphere?.Scattering is not { } s) {

                continue;

            }

            // Vertical optical depth: exponential Rayleigh and Mie columns, the boundary layer's extra aerosol over about three quarters of its depth, and the ozone tent.
            var mie = (s.MieScattering + s.MieAbsorption) * (s.MieScaleHeight + s.BoundaryLayer * s.BoundaryLayerHeight * 0.75);
            var depth = new double3(Column(s.Rayleigh, 0), Column(s.Rayleigh, 1), Column(s.Rayleigh, 2)) * s.RayleighScaleHeight + new double3(mie) + new double3(Column(s.Ozone, 0), Column(s.Ozone, 1), Column(s.Ozone, 2)) * s.OzoneHalfWidth;

            white *= new double3(Math.Exp(-depth.X), Math.Exp(-depth.Y), Math.Exp(-depth.Z));

            break;

        }

        var luminance = 0.2126 * white.X + 0.7152 * white.Y + 0.0722 * white.Z;

        return new float3((float)(luminance / white.X), (float)(luminance / white.Y), (float)(luminance / white.Z));

    }

    private static double Column(double[] values, int channel) => values.Length > channel ? values[channel] : 0;

}
