using Brutal.Numerics;
using FullThrust.Core.Audio;

namespace FullThrust.Game.Audio;

// The land, the sea and the weather round the ear.
public sealed partial class AudioSystem {

    // Metres over the ground at which its sounds have halved, and the wind speed the bank gives.
    private const double PlaceHeight = 45;
    private const double WindSpeed = 8;

    // Ways and distances in which water is looked for, one a frame.
    private const int Ways = 12;

    // Metres of water that count as such.
    private const double Wet = 0.5;

    // Sine of the sun's height at which the birds give way to the crickets.
    private const double Dusk = -0.05;

    private static readonly double[] Rings = [0, 120, 400, 1000, 2200];

    // The same recording from two places in it, one to each side, is as wide as the place itself.
    private sealed record Surround(Sound Sound, Loop Left, Loop Right);

    private readonly bool[] _water = new bool[Ways * 5];
    private int _looked;

    private Surround _wind = null!;
    private Surround _rain = null!;
    private Surround _sea = null!;
    private Surround _surf = null!;
    private Surround _day = null!;
    private Surround _night = null!;

    private void MakePlace(SoundLibrary library) {

        Surround Around(string name) => library.Sound(name) is var sound ? new Surround(sound, Hold(sound), Hold(sound)) : null!;

        _wind = Around("wind");
        _rain = Around("rain");
        _sea = Around("sea");
        _surf = Around("surf");
        _day = Around("day");
        _night = Around("night");

    }

    private void UpdatePlace() {

        if (Weather is not { } weather || weather.Body != _body || _aboard) {

            return;

        }

        var up = double3.Normalize(_ear);
        var ground = _body.GroundHeight(_ear);
        var height = Math.Max(_ear.Length() - _body.Radius - ground, 0);
        var low = -6 * height / PlaceHeight;
        var thinness = Acoustics.Thinness(_air.Density);

        Look(up);

        // Up high it blows harder, but there is nothing for it to blow through.
        var wind = weather.Wind.Length();

        if (wind > 0.5) {

            Spread(_wind, 40 * Math.Log10(wind / WindSpeed) + low * 0.3 + thinness, up, 0.8 + 0.2 * Math.Min(wind / WindSpeed, 2));

        }

        if (weather.Rain > 0.01) {

            Spread(_rain, 14 * Math.Log10(weather.Rain) + low * 0.5, up);

        }

        if (low < -40) {

            return;

        }

        var (shore, open) = Water();

        if (open > 0) {

            Spread(_sea, Acoustics.Decibels(open) + low + Math.Min(wind / WindSpeed - 1, 1) * 5, up);

        }

        if (shore > 0) {

            Spread(_surf, Acoustics.Decibels(shore) + low, up);

        }

        var toBody = doubleQuat.Conjugate(_turn);
        var sun = double3.Dot(toBody * _bodies.Sun.DirectionAt(_time), up);
        var light = Math.Clamp((sun - Dusk) / 0.12 + 0.5, 0, 1);
        var life = low + Acoustics.Decibels(Math.Clamp(1 - weather.Rain * 4, 0, 1) * Math.Clamp(1 - open, 0, 1));

        if (light > 0) {

            Spread(_day, Acoustics.Decibels(light) + life, up);

        }

        if (light < 1) {

            Spread(_night, Acoustics.Decibels(1 - light) + life, up);

        }

    }

    private void Spread(Surround around, double level, double3 up, double pitch = 1) {

        var side = double3.NormalizeOrZero(double3.Cross(up, Math.Abs(up.Y) < 0.99 ? double3.UnitY : double3.UnitX));
        var arrival = new Arrival { Level = around.Sound.Level + level - 3, Way = ToWorldWay(side), Pitch = pitch, Width = 0.5 };

        around.Left.Play(arrival);
        around.Right.Play(arrival with { Way = ToWorldWay(side) * -1, Pitch = pitch * 1.01 });

    }

    // Finds out about one spot a frame; the whole round is done within a second.
    private void Look(double3 up) {

        _looked = (_looked + 1) % _water.Length;

        var (way, ring) = (_looked % Ways, _looked / Ways);
        var side = double3.NormalizeOrZero(double3.Cross(up, Math.Abs(up.Y) < 0.99 ? double3.UnitY : double3.UnitX));
        var angle = way * 2 * Math.PI / Ways;
        var point = double3.Normalize(up * _body.Radius + (side * Math.Cos(angle) + double3.Cross(up, side) * Math.Sin(angle)) * Rings[ring]);

        _water[_looked] = _body.GroundHeight(point) - _body.SurfaceHeight(point) > Wet;

    }

    // How near the shore is, and how far out at sea the ear, each from 0 to 1.
    private (double Shore, double Open) Water() {

        var open = 0.0;
        var shore = 0.0;

        for (var ring = 0; ring < Rings.Length; ring++) {

            var wet = 0;

            for (var way = 0; way < Ways; way++) {

                wet += _water[ring * Ways + way] ? 1 : 0;

            }

            var share = (double)wet / Ways;
            var near = 120 / (120 + Rings[ring]);

            open = Math.Max(open, share * near);
            shore = Math.Max(shore, share is > 0 and < 1 ? near * Math.Sqrt(share) : 0);

        }

        return (shore, open);

    }

}
