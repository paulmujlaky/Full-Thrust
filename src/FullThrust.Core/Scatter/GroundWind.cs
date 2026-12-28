using Brutal.Numerics;

namespace FullThrust.Core.Scatter;

// After Overclock.js (MIT), render/wind.js and shared-wind.js.
public sealed class GroundWind {

    // Cells after which the gusts' noise repeats, as in Shaders/scatter_cull.comp.
    public const double Period = 256;

    // How much finer the second band of gusts is, and how far it is set off from the first.
    private const double Fine = 2.7;
    private const double FineShift = 3.1;

    // Share of their height that the softest plants lean at the reference speed, and the most that grows to as they give way.
    private const double Lean = 0.25;
    private const double ReferenceSpeed = 6;
    private const double MostBending = 2.2;

    // Metres a second a tall plant's tip moves for each unit of strength, by WindOffset in Shaders/scatter_common.glsl.
    private const double TipPace = 0.9;

    private const double LeastGustiness = 0.6;
    private const double MostGustiness = 0.85;

    private const double Easing = 3;
    private const double LongestStep = 0.25;

    // Metres the camera may move between two frames before the wind starts afresh.
    private const double Jump = 20000;

    private int _body = -1;
    private double _size = 1;

    private double3 _camera;
    private double3 _wind;

    private double2 _place;
    private double2 _drift;
    private double2 _driftBefore;

    // Horizontal axes at the camera along which gusts are laid out. They are carried along as it moves, so the ground keeps its place among them.
    public double3 AxisX { get; private set; } = double3.UnitX;
    public double3 AxisZ { get; private set; } = double3.UnitZ;

    public double Size => _size;

    public double3 Direction { get; private set; }
    public double3 DirectionBefore { get; private set; }

    // Leaning in a lull and in a gust, as a share of height.
    public double2 Strength { get; private set; }
    public double2 StrengthBefore { get; private set; }

    // Metres that plants' tips have moved at most since the start.
    public double Swayed { get; private set; }

    // Where the camera stands in the noise of both bands, wrapped so that floats hold it.
    public double4 Gusts => Cells(_drift);
    public double4 GustsBefore => Cells(_driftBefore);

    // Camera and wind are in the body's frame, in metres and metres a second; size is that of a gust.
    public void Advance(int body, double3 camera, double3 wind, double gustiness, double size, double seconds) {

        var up = double3.Normalize(camera);
        var fresh = body != _body || (camera - _camera).Length() > Jump;

        wind -= up * double3.Dot(wind, up);

        if (fresh) {

            _body = body;
            _size = Math.Max(size, 1);
            _wind = wind;
            _place = default;
            _drift = default;

            AxisX = double3.Normalize(double3.Cross(Math.Abs(up.Y) < 0.9 ? double3.UnitY : double3.UnitX, up));

        } else {

            var moved = camera - _camera;

            _place += new double2(double3.Dot(moved, AxisX), double3.Dot(moved, AxisZ));

            AxisX = double3.Normalize(AxisX - up * double3.Dot(AxisX, up));

        }

        _camera = camera;
        AxisZ = double3.Cross(AxisX, up);

        DirectionBefore = Direction;
        StrengthBefore = Strength;
        _driftBefore = _drift;

        seconds = Math.Clamp(seconds, 0, LongestStep);

        _wind -= up * double3.Dot(_wind, up);
        _wind += (wind - _wind) * (1 - Math.Exp(-seconds / Easing));
        _drift += new double2(double3.Dot(_wind, AxisX), double3.Dot(_wind, AxisZ)) * seconds;

        var speed = _wind.Length();
        var bend = Lean * Math.Min(Math.Pow(speed / ReferenceSpeed, 1.4), MostBending);
        var share = double.Lerp(LeastGustiness, MostGustiness, Math.Clamp(gustiness, 0, 1));

        Strength = new double2(bend * (1 - share), bend * (1 + share));
        Swayed += TipPace * Strength.Y * seconds;
        Direction = speed > 1e-3 ? _wind / speed : Direction - up * double3.Dot(Direction, up);

        if (fresh) {

            DirectionBefore = Direction;
            StrengthBefore = Strength;
            _driftBefore = _drift;

        }

    }

    private double4 Cells(double2 drift) {

        var cells = (_place - drift) / _size;

        return new double4(Wrap(cells.X), Wrap(cells.Y), Wrap(cells.X * Fine + FineShift), Wrap(cells.Y * Fine + FineShift));

    }

    private static double Wrap(double x) => x - Period * Math.Floor(x / Period);

}
