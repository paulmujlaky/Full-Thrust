namespace FullThrust.Core.Audio;

// What the player is to do now: fade out what plays, and fade in a track from some second of it, if there is one.
public readonly record struct Cue(string? Track, double From, double FadeOut, double FadeIn);

// Decides what music plays when: follows the moment, leaves silences, and starts what builds up early enough to break right on time.
public sealed class Score(MusicBook book, Random random) {

    // Seconds a rise may be off before the music is moved, the least between two moves, and how close to it none is worth it any more.
    private const double Slack = 3;
    private const double MoveGap = 12;
    private const double TooLate = 6;

    private const double MoveFade = 4;

    // Seconds a rise of what plays anyway may be off for it to do.
    private const double Chance = 1.5;

    // Beats to a bar.
    private const double Bar = 4;

    // Seconds a moment has to go on for a piece to be worth starting.
    private const double Worth = 40;

    // How much of its fade the last piece is through before the next may come in.
    private const double Through = 0.8;

    private string _moment = "";
    private MomentData? _now;

    private TrackData? _track;
    private TrackData? _last;
    private double _at;
    private double _wait;
    private double _since;
    private double _ends = double.NaN;

    // Seconds until what plays from an earlier moment has to go.
    private double _leaves = double.PositiveInfinity;

    // The build-up picked for what is coming, and whether that is what plays.
    private (TrackData Track, double Start, double Rise)? _plan;
    private bool _aimed;

    public string Moment => _moment;

    public string? Track => _track?.File;

    // Seconds into the track.
    public double At => _at;

    // Decibels the moment is played at, for how much the engines take up of what can be heard, from 0 to 1.
    public double Level(double strain) => _now is null ? 0 : _now.Level - _now.Duck * strain;

    // Call once a frame. `until` is the seconds left to what the moment leads up to, and `ends` those until it is over; either is NaN if nobody knows.
    public Cue? Update(string moment, double until, double ends, double seconds) {

        Cue? cue = null;

        _at += seconds;
        _since += seconds;
        _ends = ends;

        if (moment != _moment) {

            cue = Enter(moment);

        }

        if (_now is null) {

            return cue;

        }

        _leaves -= seconds;

        // It dies away with the moment rather than after it.
        if (_track is not null && _now.Hush > 0 && ends > 0 && ends <= _now.Hush) {

            _wait = Draw(_now.Gap);

            return Stop(Math.Max(ends, _now.Hush / 2));

        }

        if (_track is not null && (_leaves <= 0 || _at >= _track.End - _now.FadeIn)) {

            _wait = _leaves <= 0 ? Draw(_now.Delay) + _now.Cut * Through : Draw(_now.Gap);
            cue = Stop(_now.Cut);

        }

        _wait -= seconds;

        return (_now.Aimed && until > 0 ? Aim(until) : null) ?? Follow() ?? cue;

    }

    private Cue? Enter(string moment) {

        (_moment, _now) = (moment, book.Moments.GetValueOrDefault(moment));
        (_plan, _aimed, _leaves) = (null, false, double.PositiveInfinity);

        if (_now is null) {

            return _track is null ? null : Stop(4);

        }

        if (_track is not null && _now.Tracks.Contains(_track.File)) {

            return null;

        }

        _wait = Draw(_now.Delay);

        // Ahead of a build-up what plays goes on until just before that comes in.
        if (_track is null || _now.Aimed) {

            return null;

        }

        var linger = Draw(_now.Linger);

        if (linger > 0) {

            _leaves = linger;

            return null;

        }

        _wait += _now.Cut * Through;

        return Stop(_now.Cut);

    }

    private Cue Stop(double fade) {

        (_track, _aimed, _leaves) = (null, false, double.PositiveInfinity);

        return new Cue(null, 0, fade, 0);

    }

    // The next piece, once the silence is over. A moment that leads up to something waits for that.
    private Cue? Follow() {

        if (_track is not null || _wait > 0 || _now!.Tracks.Length == 0 || _now.Aimed || _now.Lead <= 0 && _ends < Worth) {

            return null;

        }

        var track = Pick(_now.Tracks);
        var rises = _now.Lead > 0 ? Array.FindAll(track.Rises, r => r > _now.Lead) : [];

        return Play(track, rises.Length > 0 ? rises[random.Next(rises.Length)] - _now.Lead : track.Starts[random.Next(track.Starts.Length)], _now.FadeIn);

    }

    private Cue? Aim(double until) {

        if (_aimed) {

            return Move(until);

        }

        if (Lucky(until) is { } chance) {

            (_plan, _aimed) = (chance, true);

            return null;

        }

        _plan ??= Plan(until);

        if (_plan is not var (track, start, rise)) {

            return null;

        }

        var ahead = until - (rise - start);

        if (ahead > 0) {

            // Out of the way in time, so that the build-up comes out of silence.
            return _track is not null && ahead <= _now!.Cut * Through ? Stop(Math.Max(ahead / Through, 2)) : null;

        }

        _aimed = true;

        return Play(track, Math.Max(rise - until, 0), _now!.FadeIn);

    }

    // What plays already may be about to break at the right time by itself.
    private (TrackData, double, double)? Lucky(double until) {

        if (_track is null || until > _now!.Within[1] || !_now.Tracks.Contains(_track.File)) {

            return null;

        }

        foreach (var rise in _track.Rises) {

            if (Math.Abs(rise - _at - until) < Chance) {

                return (_track, _at, rise);

            }

        }

        return null;

    }

    // Keeps to the beat as it catches up with a moment that comes sooner or later than was thought.
    private Cue? Move(double until) {

        if (_plan is not var (track, _, rise) || _track != track || until < TooLate || _since < MoveGap || _at > rise) {

            return null;

        }

        var bar = Bar * 60 / track.Bpm;
        var off = rise - until - _at;
        var to = _at + Math.Round(off / bar) * bar;

        return Math.Abs(off) < Math.Max(Slack, bar * 0.6) || to < 0 ? null : Play(track, to, MoveFade);

    }

    // Any build-up of a length that suits the moment and that there is time for, or else the shortest, cut into.
    private (TrackData, double, double)? Plan(double until) {

        List<(TrackData Track, double Start, double Rise)> all = [];

        foreach (var name in _now!.Tracks) {

            var track = book.Find(name)!;

            foreach (var rise in track.Rises) {

                foreach (var start in track.Starts) {

                    if (rise - start >= _now.Within[0] && rise - start <= _now.Within[1]) {

                        all.Add((track, start, rise));

                    }

                }

            }

        }

        var fitting = all.FindAll(p => p.Rise - p.Start <= until);
        var fresh = fitting.FindAll(p => p.Track != _last);

        if (fitting.Count == 0) {

            return all.Count > 0 ? all.MinBy(p => p.Rise - p.Start) : null;

        }

        var from = fresh.Count > 0 ? fresh : fitting;

        return from[random.Next(from.Count)];

    }

    private Cue Play(TrackData track, double from, double fadeIn) {

        var fadeOut = _track is null ? 0 : fadeIn;

        (_track, _last, _at, _since, _leaves) = (track, track, from, 0, double.PositiveInfinity);

        return new Cue(track.File, from, fadeOut, fadeIn);

    }

    // Not the same one twice in a row, if there is another.
    private TrackData Pick(string[] names) {

        var others = names.Where(n => n != _last?.File).ToArray();
        var from = others.Length > 0 ? others : names;

        return book.Find(from[random.Next(from.Length)])!;

    }

    private double Draw(double[] range) => range is [var least, var most] ? least + (most - least) * random.NextDouble() : 0;

}
