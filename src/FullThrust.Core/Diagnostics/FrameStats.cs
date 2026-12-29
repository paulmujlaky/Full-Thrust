namespace FullThrust.Core.Diagnostics;

public sealed class FrameStats {

    private readonly float[] _frameTimesMs;

    private int _head;
    private int _filled;

    public FrameStats(int historyLength = 240) {

        _frameTimesMs = new float[historyLength];

    }

    public ReadOnlySpan<float> History => _frameTimesMs;

    public int HistoryOffset => _head;

    public float AverageMs { get; private set; }

    public float Fps => AverageMs > 0 ? 1000.0f / AverageMs : 0;

    public void EndFrame(double frameSeconds) {

        _frameTimesMs[_head] = (float)(frameSeconds * 1000.0);
        _head = (_head + 1) % _frameTimesMs.Length;
        _filled = Math.Min(_filled + 1, _frameTimesMs.Length);

        var sum = 0.0f;

        for (var i = 0; i < _filled; i++) {

            sum += _frameTimesMs[i];

        }

        AverageMs = sum / _filled;

    }

}
