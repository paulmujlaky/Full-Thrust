namespace FullThrust.Core.Simulation;

// Universal time up to which nothing needs simulating, and when there is something to see, with a few plain words for it. `ByHand` where only the pilot can act on it.
public readonly record struct WarpGate(double Time, double Watch, string Reason, bool ByHand) {

    public static readonly WarpGate Open = new(double.PositiveInfinity, double.PositiveInfinity, "", false);

}

public interface IWarpConstraint {

    // `reason` must be a static string so the per-frame check never allocates.
    bool Allows(TimeWarpMode mode, double rate, out string reason);

    WarpGate Gate { get; }

}

// Picks how fast time runs: what the pilot asked for, slowed down in time for whatever comes, and on rails only where nothing needs simulating.
public sealed class TimeWarpController : ITimeWarp {

    public static readonly double[] Rates = [1, 2, 5, 10, 25, 50, 100, 1_000, 10_000, 100_000, 1_000_000];

    // The fastest that is simulated, and that still is where it need not be, so that a craft can be handled there.
    public const double Simulated = 100;
    public const double Handled = 10;

    // Where something happens time slows to this, unless asked for faster just then.
    public const double Usual = 10;

    // Real seconds that a rate must last before whatever comes, and that a note stays.
    private const double Approach = 0.25;
    private const double NoteSeconds = 4;

    // Seconds from where time is to stop that count as there: more than one step.
    private const double Near = 0.05;

    private readonly List<IWarpConstraint> _constraints = [];

    private double _asked = 1;
    private double _busy = Usual;
    private double _noted;

    // Whether something to see is at hand, whether everything has to be simulated for it, and whether that came up on rails.
    private bool _acting;
    private bool _closed;
    private bool _railed;

    public double Rate { get; private set; } = 1;

    public TimeWarpMode Mode { get; private set; } = TimeWarpMode.Physics;

    // Why time runs slower than asked for, or was stopped just now; empty otherwise.
    public string Reason { get; private set; } = "";

    // Universal time that must not be passed, for the frame to come.
    public double Limit { get; private set; } = double.PositiveInfinity;

    // Universal time being warped to, or infinity.
    public double Target { get; private set; } = double.PositiveInfinity;

    public bool Warping => _asked > 1;

    public void AddConstraint(IWarpConstraint constraint) => _constraints.Add(constraint);

    public void Ask(double rate) {

        Target = double.PositiveInfinity;
        _asked = Fit(rate);
        _noted = 0;

    }

    // One rate up or down by hand, from the one that shows.
    public void Step(int direction) {

        var at = Array.IndexOf(Rates, Rate);
        var next = Rates[Math.Clamp(at + direction, 0, Rates.Length - 1)];

        if (direction < 0) {

            _busy = Math.Max(Math.Min(_busy, next), Usual);
            Ask(next);

            return;

        }

        if (_closed && next > Simulated) {

            return;

        }

        if (Rate >= _asked) {

            Ask(next);

        }

        // Asked for while something happens, it holds for all that is to happen.
        if (_acting) {

            _busy = Math.Clamp(next, _busy, Simulated);

        }

    }

    public void WarpTo(double time) {

        Ask(Rates[^1]);
        Target = time;

    }

    public void Cancel() {

        Ask(1);
        _busy = Usual;
        _railed = false;
        (Rate, Mode, Limit) = (1, TimeWarpMode.Physics, double.PositiveInfinity);

    }

    // Once before every frame: how fast it is to go from `now` on.
    public void Update(double now, double realSeconds) {

        if (now >= Target - Near) {

            Cancel();

        }

        var gate = WarpGate.Open;
        var top = Simulated;
        var planning = "";

        foreach (var constraint in _constraints) {

            var next = constraint.Gate;

            gate = new WarpGate(Math.Min(gate.Time, next.Time), Math.Min(gate.Watch, next.Watch), next.Time < gate.Time ? next.Reason : gate.Reason, next.Time < gate.Time ? next.ByHand : gate.ByHand);

            if (!constraint.Allows(TimeWarpMode.Physics, Simulated, out var reason)) {

                (top, planning) = (1, reason);

            }

        }

        // The pilot has to be there for what comes now.
        _noted -= realSeconds;

        if (_railed && gate.ByHand && gate.Time <= now + Near) {

            Cancel();
            (Reason, _noted) = (gate.Reason, NoteSeconds);

        }

        _acting = Before(gate.Watch - now) <= _busy;
        _closed = gate.Time <= now;
        _railed &= !_closed;

        var asked = double.IsPositiveInfinity(Target) ? _asked : Math.Min(_asked, Before(Target - now));
        var free = Fit(Math.Min(asked, Before(gate.Time - now)));

        if (free > Handled) {

            _railed = true;
            Mode = TimeWarpMode.Rails;
            Rate = free;
            Limit = Math.Min(gate.Time, Target);

        } else {

            Mode = TimeWarpMode.Physics;
            Rate = Fit(Math.Min(asked, Math.Min(top, Math.Max(_busy, Before(gate.Watch - now)))));
            Limit = _railed && gate.ByHand ? Math.Min(gate.Time, Target) : Target;

        }

        Reason = Rate < asked ? planning.Length > 0 && Mode == TimeWarpMode.Physics ? planning : gate.Reason : _noted > 0 ? Reason : "";

    }

    private static double Before(double seconds) => Math.Max(seconds / Approach, 1);

    // The fastest rate there is that is no faster.
    private static double Fit(double rate) {

        var at = Rates.Length - 1;

        while (at > 0 && Rates[at] > rate) {

            at--;

        }

        return Rates[at];

    }

}
