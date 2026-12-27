namespace FullThrust.Core.Simulation;

public sealed class SimulationClock {

    private double _accumulator;

    private int _pendingSteps;

    // Seconds over which the pace is averaged, and the rate it was averaged at.
    private const double PaceSeconds = 0.5;

    private double _pacedRate = 1;

    private double _frameRealDelta;
    private double _frameSimDelta;

    public SimulationClock(ITimeWarp warp, double universalTime = 0) {

        Warp = warp;
        UniversalTime = universalTime;

    }

    public ITimeWarp Warp { get; set; }

    public double FixedDeltaTime { get; set; } = 1.0 / 50.0;

    // At 1x; warp takes as many more.
    public int MaxStepsPerFrame { get; set; } = 8;

    public double TimeScale { get; set; } = 1.0;

    public bool Paused { get; set; }

    public double UniversalTime { get; private set; }

    public long Tick { get; private set; }

    public int StepsLastFrame { get; private set; }

    public long DroppedSteps { get; private set; }

    public double InterpolationAlpha => FixedDeltaTime > 0 ? _accumulator / FixedDeltaTime : 0;

    public SimTime FrameTime => new(_frameSimDelta, UniversalTime, _frameRealDelta, Tick, Warp.Mode == TimeWarpMode.Rails);

    // Puts time back, or on, for a flight restored from a checkpoint.
    public void Set(double universalTime) {

        UniversalTime = universalTime;
        _accumulator = 0;
        _pendingSteps = 0;

    }

    // Time that has passed for each real second of late, by what was in fact simulated.
    public double Pace { get; private set; } = 1;

    // Time never runs past `limit`.
    public int Advance(double realDeltaTime, double limit = double.PositiveInfinity) {

        Track();

        _frameRealDelta = Math.Max(0, realDeltaTime);
        _frameSimDelta = Paused ? 0 : _frameRealDelta * TimeScale * Warp.Rate;

        if (Warp.Mode == TimeWarpMode.Rails) {

            _frameSimDelta = Math.Clamp(limit - UniversalTime, 0, _frameSimDelta);

            UniversalTime += _frameSimDelta;
            _accumulator = 0;
            _pendingSteps = 0;
            StepsLastFrame = 0;

            return 0;

        }

        _accumulator = Math.Clamp(_accumulator + _frameSimDelta, 0, Math.Max(limit - UniversalTime, 0));

        var steps = (int)Math.Floor(_accumulator / FixedDeltaTime);
        var most = (int)Math.Min(MaxStepsPerFrame * Math.Max(Warp.Rate, 1), int.MaxValue);

        if (steps > most) {

            // Drop the backlog instead of spiralling when a frame takes too long.
            DroppedSteps += steps - most;
            _accumulator -= (steps - most) * FixedDeltaTime;
            steps = most;

        }

        _pendingSteps = steps;
        StepsLastFrame = steps;

        return steps;

    }

    // Takes in what came of the last frame.
    private void Track() {

        if (Warp.Mode == TimeWarpMode.Rails || Warp.Rate != _pacedRate) {

            (Pace, _pacedRate) = (Warp.Rate, Warp.Rate);

        } else if (_frameRealDelta > 0 && !Paused) {

            Pace += (StepsLastFrame * FixedDeltaTime / _frameRealDelta - Pace) * (1 - Math.Exp(-_frameRealDelta / PaceSeconds));

        }

    }

    // Leaves out the steps of this frame that there was no time for, so that time runs slower rather than less exactly.
    public void Skip() {

        if (_pendingSteps <= 0) {

            return;

        }

        var left = _pendingSteps * FixedDeltaTime;

        DroppedSteps += _pendingSteps;
        StepsLastFrame -= _pendingSteps;
        _accumulator -= left;
        _pendingSteps = 0;
        _frameSimDelta = Math.Max(_frameSimDelta - left, 0);

    }

    public SimTime NextFixedStep() {

        if (_pendingSteps <= 0) {

            throw new InvalidOperationException("No fixed steps pending; call Advance first.");

        }

        _pendingSteps--;
        _accumulator -= FixedDeltaTime;

        UniversalTime += FixedDeltaTime;
        Tick++;

        return new SimTime(FixedDeltaTime, UniversalTime, _frameRealDelta, Tick, false);

    }

}
