namespace FullThrust.Game.Rendering;

// Lowers the render scale while the GPU cannot keep to its time for a frame, and raises it again once there is room.
public sealed class ResolutionGovernor(Renderer renderer, double targetMs) {

    // Of the scale the quality asks for, the least it falls to.
    private const float Lowest = 0.72f;

    // Changing builds every image of the scene anew, so changes are few and never small.
    private const float SmallestStep = 0.03f;

    private const double Late = 1.08;
    private const double SecondsLate = 0.7;
    private const double SecondsEarly = 6;

    // The GPU's time is smoothed over some frames, and those before a change say nothing about it.
    private const double Settling = 2;

    private float _full = renderer.RenderScale;

    private double _sinceChange;
    private double _late;
    private double _early;

    // Starts over from another scale, which the renderer has already.
    public void Reset() => (_full, _sinceChange, _late, _early) = (renderer.RenderScale, 0, 0, 0);

    public void Update(double seconds) {

        _sinceChange += seconds;

        var frameMs = renderer.Profiler.FrameMs;

        if (_sinceChange < Settling || frameMs <= 0) {

            return;

        }

        var scale = Math.Clamp(renderer.RenderScale * MathF.Sqrt((float)(targetMs / frameMs)), _full * Lowest, _full);

        _late = frameMs > targetMs * Late && scale < renderer.RenderScale - SmallestStep ? _late + seconds : 0;
        _early = scale > renderer.RenderScale + SmallestStep ? _early + seconds : 0;

        if (_late < SecondsLate && _early < SecondsEarly) {

            return;

        }

        renderer.Rescale(scale);

        _sinceChange = 0;
        _late = 0;
        _early = 0;

    }

}
