using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Core.Simulation;
using FullThrust.Game.Platform;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// A climb given up: the way flown, the way back down from it, and the runway it leads to.
public sealed partial class FlightHud {

    // Pixels of the drawing to either side and up, and the metres that fill its height.
    private const double AbortWide = 130;
    private const double AbortTall = 54;
    private const double AbortHigh = 130_000;

    // Metres to a runway past which it lies across the ocean, and out to sea that there is room for at least on the way back.
    private const double AbortFar = 1_000_000;
    private const double AbortNear = 600_000;

    // Seconds of its speed that the way ahead goes on straight for, down to a runway and before it turns back to one.
    private const double AbortLean = 110;
    private const double AbortTurn = 280;

    private static bool Aborting(Vessel vessel) => vessel.Phase?.Program is "abort-return" or "abort-across" or "abort-adrift" or "abort-recovery";

    private static string AbortName(AbortMode mode) => mode switch {

        AbortMode.Return => "Return to launch site",
        AbortMode.Across => "Transatlantic landing",
        AbortMode.Orbit => "Abort to orbit",
        _ => "Contingency abort",

    };

    private void DrawAbortName(Vessel vessel) {

        if (vessel.Guide.Abort != AbortMode.None && vessel.Fate == VesselFate.Flying && vessel.Phase?.Program is "ascent" or "insertion" or "abort-return" or "abort-across" or "abort-adrift" or "abort-recovery") {

            _ui.Text(Middle, 762, 15, AbortName(vessel.Guide.Abort), UiColor.Accent, UiAlign.Middle);

        }

    }

    private void DrawAbort(Vessel vessel) {

        if (_session.Simulation.HomePad(vessel) is not { } pad || _session.Simulation.Target(vessel) is not { } spot) {

            return;

        }

        var body = _system[pad.Body];
        var from = double3.Normalize(pad.Center);
        var place = _system.WorldToBodyFixed(pad.Body, vessel.CenterOfMass, _time);
        var strip = Away(spot.Center);
        var far = strip > AbortFar;
        var most = AbortNear;

        double Away(double3 point) => GuideMath.Angle(from, double3.Normalize(point)) * body.Radius;

        for (var point = far ? null : vessel.Trail; point is not null; point = point.Before) {

            most = Math.Max(most, Away(point.Position) * 1.05);

        }

        var scale = AbortWide * 2 / (far ? strip : most);

        float2 At(double3 point) => new((float)(Middle - AbortWide + Away(point) * scale), (float)(SideGround - Math.Clamp((point.Length() - body.Radius) / AbortHigh, 0, 1.2) * AbortTall));

        _ui.Line(Middle - AbortWide - 14, SideGround, Middle + AbortWide + 14, SideGround, 1.4, UiColor.White.Fade(0.55));

        var here = At(place);
        var count = 0;

        _points[count++] = here;

        for (var point = vessel.Trail; point is not null && count < _points.Length; point = point.Before) {

            _points[count++] = At(point.Position);

        }

        _ui.Polyline(_points.AsSpan(0, count), 1.6, UiColor.White.Fade(0.75), dash: 2, gap: 5);

        // Out until it has turned, and down to the runway from the side it comes from.
        var speed = doubleQuat.Conjugate(body.RotationAt(_time)) * vessel.Environment.AirVelocity;
        var turns = !far && Away(place + speed) > Away(place);
        var soon = At(place + speed * (turns ? AbortTurn : AbortLean));
        var end = new float2((float)(Middle - AbortWide + strip * scale), (float)SideGround);
        var side = end + new float2((turns ? soon.X - end.X : (here.X - end.X) * 0.45f), (here.Y - end.Y) * 0.9f);

        for (var i = 0; i <= RouteSteps; i++) {

            _leg[i] = UiPath.Curve(here, soon, side, end, i / (float)RouteSteps);

        }

        _ui.Polyline(_leg.AsSpan(0, RouteSteps + 1), 1.6, UiColor.White.Fade(0.9));
        _ui.Fill(Pointer, UiPlace.At(end.X, SideGround + 3), UiColor.Accent);
        _ui.Circle(here.X, here.Y, 4, UiColor.White);

        Reading(Middle - 178, 836, spot.Name, GuideMath.Angle(double3.Normalize(spot.Center), double3.Normalize(place)) * body.Radius / 1000, "km", OrbitRoom, align: UiAlign.Right);
        DrawNext(vessel, 836, Middle + 178, UiAlign.Left);

    }

}
