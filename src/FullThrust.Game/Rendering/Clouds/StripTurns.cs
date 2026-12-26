namespace FullThrust.Game.Rendering.Clouds;

// Whose turn it is among maps that are kept up to date a strip at a time: so many strips of one map a frame, fewer than one where they keep for long, and more of whichever would otherwise fall behind.
public sealed class StripTurns(double pace, params int[] strips) {

    // The strip of each map to refresh next, and how many it is owed.
    private readonly int[] _next = new int[strips.Length];
    private readonly double[] _owed = [.. strips.Select((_, map) => 1.0 - map / (double)strips.Length)];

    // The strips of a map to refresh this frame, on from the first and round past the last, when so great a share of it has gone out of date since the frame before.
    public (int First, int Count) Take(int map, double stale) {

        _owed[map] += Math.Max(stale * strips[map], pace / strips.Length);

        var first = _next[map];
        var count = (int)Math.Min(_owed[map], strips[map]);

        _owed[map] = Math.Min(_owed[map] - count, 1);
        _next[map] = (first + count) % strips[map];

        return (first, count);

    }

}
