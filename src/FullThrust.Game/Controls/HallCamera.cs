using Brutal.GlfwApi;
using FullThrust.Core.Space;
using FullThrust.Game.Flight;
using FullThrust.Game.Platform;

namespace FullThrust.Game.Controls;

// The view where rockets are built: it goes round, up and down an upright line through the middle, and only ever where the player takes it.
public sealed class HallCamera {

    // Metres from the middle, and of the eye over the ground and of what it looks at.
    private const double Nearest = 4;
    private const double Farthest = 180;
    private const double LowestEye = 2.2;
    private const double HighestEye = 180;

    // Metres at least that it takes in to begin with, and how much more than the rocket.
    private const double LeastSeen = 50;
    private const double Margin = 1.4;

    // Shares of the distance that a notch of the wheel goes up and comes closer.
    private const double RiseStep = 0.09;
    private const double ZoomStep = 0.13;

    // Of the keys: radians a second, and shares of the distance.
    private const double KeyTurn = 1.4;
    private const double KeyStep = 0.9;

    // Seconds most of a movement takes, which rounds off the wheel's notches and the end of a drag.
    private const double Ease = 0.07;

    private double _yaw;
    private double _pitch;
    private double _distance;
    private double _height;

    private double _seen = LeastSeen;

    // Metres over the ground of what it looks at.
    public double Height { get; private set; }

    // Takes in something so tall, at once.
    public void Enter(double tall, OrbitCameraRig rig) {

        _seen = tall;
        Reset();
        (rig.Yaw, rig.Pitch, rig.Distance, Height) = (_yaw, _pitch, _distance, _height);

    }

    private void Reset() {

        var seen = Math.Max(_seen, LeastSeen);

        // From the north-east, with the launch complex next to it behind the rocket.
        (_yaw, _pitch, _height) = (0.72, 0.07, seen / 2);
        _distance = Math.Min(seen / 2 * Margin / Math.Tan(FlightCameras.ChaseFov / 2), Farthest);

    }

    // Once a frame; `wheel` is false while something else has it. Returns whether the mouse is turning it.
    public bool Update(InputState input, OrbitCameraRig rig, double sensitivity, bool wheel, double realSeconds) {

        var turning = input.IsDown(GlfwMouseButton.Right);
        var closer = input.IsDown(GlfwKey.LeftShift) || input.IsDown(GlfwKey.RightShift);

        if (turning) {

            _yaw -= input.MouseDelta.X * sensitivity;
            _pitch += input.MouseDelta.Y * sensitivity;

        } else if (input.IsDown(GlfwMouseButton.Middle)) {

            // What is under the mouse stays there.
            _height += input.MouseDelta.Y / Math.Max(input.WindowHeight, 1) * 2 * Math.Tan(FlightCameras.ChaseFov / 2) * _distance;

        }

        if (wheel && closer) {

            _distance *= Math.Exp(-ZoomStep * input.Scroll);

        } else if (wheel) {

            _height += RiseStep * _distance * input.Scroll;

        }

        _yaw += input.Axis(GlfwKey.Right, GlfwKey.Left) * KeyTurn * realSeconds;
        _pitch += input.Axis(GlfwKey.Down, GlfwKey.Up) * KeyTurn * realSeconds;
        _height += input.Axis(GlfwKey.PageDown, GlfwKey.PageUp) * KeyStep * _distance * realSeconds;
        _distance *= Math.Exp(-input.Axis(GlfwKey.KpSubtract, GlfwKey.KpAdd) * KeyStep * realSeconds);

        if (input.WasPressed(GlfwKey.Home)) {

            Reset();

        }

        _distance = Math.Clamp(_distance, Nearest, Farthest);
        _height = Math.Clamp(_height, LowestEye, HighestEye);

        // The eye stays between its lowest and its highest.
        _pitch = Math.Clamp(_pitch, Math.Asin(Math.Max((LowestEye - _height) / _distance, -0.95)), Math.Asin(Math.Min((HighestEye - _height) / _distance, 0.98)));

        var share = 1 - Math.Exp(-realSeconds / Ease);

        rig.Yaw += (_yaw - rig.Yaw) * share;
        rig.Pitch += (_pitch - rig.Pitch) * share;
        rig.Distance += (_distance - rig.Distance) * share;
        Height += (_height - Height) * share;

        return turning;

    }

}
