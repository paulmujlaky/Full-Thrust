using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Ecs;
using FullThrust.Core.Space;
using FullThrust.Game.Platform;

namespace FullThrust.Game.Controls;

public struct CameraTarget {

    public string Label;

    public Entity Entity;

    public double DefaultDistance;
    public double MinDistance;

    // Flown freely with the keys and mouse rather than orbiting an entity.
    public bool Free;

    // Keeps the horizon of the body beneath level, for things near the ground; bodies themselves are viewed with the system's north up.
    public bool LocalUp;

}

// Orbits the focused entity, or hands over to the fly camera when the focus is free.
public sealed class CameraController {

    private readonly InputState _input;

    private readonly List<CameraTarget> _targets = [];

    private readonly CelestialSystem _system;

    // Seconds most of a turn of the wheel takes, and how much of it is still to come, as a logarithm.
    private const double ZoomEase = 0.08;

    private double _zooming;

    private int _current;

    // What was orbited, and from how far, before the camera was let go.
    private (int Target, double Distance) _held;

    public CameraController(InputState input, Camera camera, CelestialSystem system) {

        _input = input;
        _system = system;

        Camera = camera;
        Fly = new FlyCamera(system);

    }

    public Camera Camera { get; }

    public FlyCamera Fly { get; }

    public bool IsFree => _targets.Count > 0 && _targets[_current].Free;

    public OrbitCameraRig Rig { get; } = new() { MaxDistance = 2.0e9 };

    // The mouse wheel turns something else.
    public bool Still { get; set; }

    // Neither the mouse nor its wheel moves it.
    public bool Locked { get; set; }

    // Moves it in its own way while rockets are built.
    public HallCamera? Hall { get; set; }

    public float MouseSensitivity { get; set; } = 0.0035f;

    public float ZoomStep { get; set; } = 0.12f;

    public int TargetCount => _targets.Count;

    public int TargetIndex => _current;

    public Entity Target => _targets.Count > 0 ? _targets[_current].Entity : Entity.Null;

    public double3 TargetPosition { get; private set; }

    // Looked at in place of the target itself, over a level horizon.
    public double3? Middle { get; set; }

    // The middle is seen with the system's north up rather than over a horizon.
    public bool Upright { get; set; }

    public void AddTarget(CameraTarget target) => _targets.Add(target);

    public string TargetLabel(int index) => _targets[index].Label;

    public CameraTarget CurrentTarget => _targets[_current];

    public void Focus(int index) {

        if (_targets.Count == 0) {

            return;

        }

        _current = (index % _targets.Count + _targets.Count) % _targets.Count;

        var target = _targets[_current];

        _zooming = 0;
        Rig.MinDistance = target.MinDistance;
        Rig.Distance = target.DefaultDistance;

    }

    // Flies off freely from where it is, or goes back to what it orbited.
    public void SetFree(bool free, double universalTime) {

        if (free == IsFree) {

            return;

        }

        if (!free) {

            Focus(_held.Target);
            Rig.Distance = _held.Distance;

            return;

        }

        _held = (_current, Rig.Distance);
        Fly.Take(Camera, universalTime);
        Focus(_targets.FindIndex(t => t.Free));

    }

    public void Update(World world, double realSeconds, double universalTime) {

        if (IsFree) {

            Fly.Update(_input, Camera, realSeconds, universalTime);
            TargetPosition = Camera.Position;

            return;

        }

        if (Hall is { } hall) {

            _input.SetMouseCaptured(hall.Update(_input, Rig, MouseSensitivity, !Still, realSeconds));

        } else {

            Turn(realSeconds);

        }

        var entity = Target;

        if (!world.IsAlive(entity)) {

            return;

        }

        var stands = world.Get<Transform>(entity);

        TargetPosition = Middle ?? stands.Position + stands.Rotation * new double3(0, Hall?.Height ?? 0, 0);

        var up = double3.UnitY;

        if (_targets[_current].LocalUp || Middle is not null && !Upright) {

            up = TargetPosition - _system.StateAt(_system.DominantBodyAt(TargetPosition, universalTime).Index, universalTime).Position;

        }

        Rig.Apply(Camera, TargetPosition, up);

    }

    private void Turn(double realSeconds) {

        var orbiting = !Locked && _input.IsDown(GlfwMouseButton.Right);

        _input.SetMouseCaptured(orbiting);

        if (orbiting) {

            var delta = _input.MouseDelta;

            Rig.Orbit(-delta.X * MouseSensitivity, delta.Y * MouseSensitivity);

        }

        if (_input.Scroll != 0 && !Still && !Locked) {

            _zooming += Math.Log(1.0 - ZoomStep) * _input.Scroll;

        }

        if (_zooming != 0) {

            var step = Math.Abs(_zooming) < 1e-4 ? _zooming : _zooming * (1 - Math.Exp(-realSeconds / ZoomEase));
            var wanted = Rig.Distance * Math.Exp(step);

            Rig.Zoom(Math.Exp(step));

            // Nothing is left over once it can go no further.
            _zooming = Math.Abs(Rig.Distance - wanted) > wanted * 1e-9 ? 0 : _zooming - step;

        }

    }

}
