using FullThrust.Core.Flight;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// Where thrusters fire on the vehicle's outline, and the gas they draw on. Neither is there while there is nothing to show.
public sealed partial class FlightHud {

    // Seconds a tick lingers, so that the eye can catch a spurt, and seconds the gas stays up after the last one.
    private const double TickSeconds = 0.22;
    private const double GasSeconds = 2;

    // Share of its set pressure under which a tank's gas stays up for good, and lights up.
    private const double LowGas = 0.4;

    private void DrawGas(Vessel vessel, double x, double y, double scale, double line) {

        var vehicle = vessel.Vehicle;

        for (var p = 0; p < vessel.Valves.Length; p++) {

            var port = vehicle.Ports[p];
            var recent = Recent(vessel, p, TickSeconds);

            if (port.Kind == PortKind.Brake && recent > 0) {

                var under = x + port.Position.X * scale;

                _ui.Line(under, y - port.Position.Y * scale + line * 2, under, y - port.Position.Y * scale + line * 7, line, UiColor.White.Fade(recent));
                continue;

            }

            if (port.Kind != PortKind.Steer || recent <= 0) {

                continue;

            }

            var middle = x + Beside(vessel, port.Stage) * scale;
            var edge = vehicle.Stages[port.Stage].Radius * scale + line * 1.4;
            var rise = y - port.Position.Y * scale;

            // One facing us shows on both sides.
            for (var side = -1; side <= 1; side += 2) {

                if (port.Position.Z * side < -1) {

                    continue;

                }

                var flat = Math.Abs(port.Position.Z) <= 1 || Math.Abs(port.Direction.Z) + Math.Abs(port.Direction.Y) < 0.3;
                var across = flat ? side * line * 3 : port.Direction.Z * line * 5;
                var down = flat ? 0 : -port.Direction.Y * line * 5;

                _ui.Line(middle + edge * side, rise, middle + edge * side + across, rise + down, line, UiColor.White.Fade(recent));

            }

        }

        for (var t = 0; t < vessel.Tanks.Length; t++) {

            var tank = vehicle.Tanks[t];
            var set = GasSystem.SetPressure(vessel, tank.Stage);

            if (!vessel.Stages[tank.Stage] || tank.Reserve || set <= 0) {

                continue;

            }

            var share = Math.Clamp(vessel.Gas[t].Pressure / set, 0, 1);
            var low = share < LowGas && tank.Stage == vessel.LowestStage;
            var shown = low ? 1 : 0.0;

            for (var p = 0; p < vessel.Valves.Length; p++) {

                shown = vehicle.Ports[p].Kind == PortKind.Steer && vehicle.Ports[p].Tank == t ? Math.Max(shown, Recent(vessel, p, GasSeconds)) : shown;

            }

            if (shown <= 0) {

                continue;

            }

            // Against the tank, clear of the skin.
            var across = x + Beside(vessel, tank.Stage) * scale + tank.Radius * TankWidth * scale + line * 0.85;
            var bottom = y - (tank.Bottom + Seam) * scale;
            var height = (tank.Top - tank.Bottom - Seam * 2) * scale;

            _ui.Line(across, bottom, across, bottom - height, line * 0.7, UiColor.White.Fade(0.16 * shown));
            _ui.Line(across, bottom, across, bottom - height * share, line * 0.7, (low ? UiColor.Accent : UiColor.White).Fade(shown));

        }

    }

    // 1 while a valve is open, then falling to 0.
    private static double Recent(Vessel vessel, int port, double seconds) {

        ref readonly var valve = ref vessel.Valves[port];

        return valve.Length <= 0 ? 0 : valve.Level > 0 ? 1 : Math.Clamp(1.5 - (valve.Age - valve.Length) / seconds * 1.5, 0, 1);

    }

}
