using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// Parts of the vehicle's figure that follow the shape of its hull: what is in the tanks, and a craft that hangs behind the others.
public sealed partial class FlightHud {

    // Pixels from one slice of a tank to the next, and between two points at which a hidden line is looked at.
    private const double Slice = 1.5;
    private const double Glimpse = 2;

    // Metres that a craft docked by its side is drawn before the station.
    private const double Mooring = 3.4;

    private readonly (float Y, float Half)[] _slices = new (float, float)[400];

    // How full it is, no nearer to the hull than its wall is at the side.
    private void DrawTank(StageArt art, TankDefinition tank, double foot, double x, double y, double scale, double share) {

        var (bottom, top) = (tank.Bottom + Seam, tank.Top - Seam);
        var half = tank.Radius * TankWidth;
        var wall = tank.Radius - half;

        double At(double height) => Math.Min(half, art.Wide(height - foot) - wall);

        void Column(double to, UiColor color) {

            var count = Math.Clamp((int)((to - bottom) * scale / Slice) + 2, 2, _slices.Length);

            for (var i = 0; i < count; i++) {

                var height = double.Lerp(bottom, to, i / (count - 1.0));

                _slices[i] = ((float)(y - height * scale), (float)(Math.Max(At(height), 0) * scale));

            }

            _ui.Column(x, _slices.AsSpan(0, count), color);

        }

        while (top > bottom && At(top) <= 0) {

            top -= Slice / scale;

        }

        Column(top, UiColor.White.Fade(0.16));

        if (share > 0) {

            Column(double.Lerp(bottom, top, Math.Clamp(share, 0, 1)), UiColor.White);

        }

    }

    // Before the station it is docked to by its side.
    private void DrawMoored(UiPath end, Vessel station, double x, double foot, double scale, double line) {

        var art = _art.For(station.Vehicle);
        var zero = foot + station.Vehicle.Stages[station.LowestStage].Base * scale;

        for (var s = 0; s < station.Stages.Length; s++) {

            if (station.Stages[s]) {

                DrawStage(art[s], x, zero - station.Vehicle.Stages[s].Base * scale, scale, line, UiColor.White);

            }

        }

        _ui.Fill(end, UiPlace.At(x, foot - (station.Reach + Mooring) * scale, scale), UiColor.White);

    }

    // Hung on the others' back, and so behind them where the tank is seen from the front.
    private static bool Hung(VehicleDefinition vehicle, int stage) => !vehicle.Stages[stage].Side && Math.Abs(vehicle.Stages[stage].Axis.X) > 1;

    // Only what of its outline shows past those before it.
    private void DrawBehind(VehicleDefinition vehicle, int stage, bool[]? there, double x, double y, double scale, double line, UiColor color) {

        var art = _art.For(vehicle);
        var foot = vehicle.Stages[stage].Base;

        bool Hidden(float2 place) {

            for (var s = 0; s < vehicle.Stages.Length; s++) {

                if (s != stage && there?[s] != false && art[s].Front.Covers(new float2(place.X - (float)Beside(vehicle, s), place.Y + (float)(vehicle.Stages[s].Base - foot)))) {

                    return true;

                }

            }

            return false;

        }

        foreach (var contour in art[stage].Front.Contours) {

            var count = 0;

            void End() {

                if (count > 1) {

                    _ui.Polyline(_points.AsSpan(0, count), line, color);

                }

                count = 0;

            }

            for (var i = 0; i < contour.Points.Length; i++) {

                var from = contour.Points[i];
                var to = contour.Points[(i + 1) % contour.Points.Length];
                var steps = Math.Max((int)((to - from).Length() * scale / Glimpse), 1);

                for (var n = 0; n < steps; n++) {

                    var point = from + (to - from) * (n / (float)steps);

                    if (Hidden(point)) {

                        End();

                    } else {

                        _points[count++] = new float2((float)(x + point.X * scale), (float)(y + (point.Y - foot) * scale));

                    }

                    if (count == _points.Length) {

                        End();

                    }

                }

            }

            End();

        }

    }

}
