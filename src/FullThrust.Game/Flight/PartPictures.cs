using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Brutal.Logging;
using Brutal.Numerics;
using FullThrust.Assets;
using FullThrust.Core.Design;
using FullThrust.Core.Rendering;

namespace FullThrust.Game.Flight;

// Pictures of all parts on the shelf, on one sheet. They are painted beside the game the first time and kept.
public sealed class PartPictures(string modelsRoot) {

    // Pixels of one, and how many are side by side.
    public const int Width = 256;
    public const int Height = 144;

    private const int Across = 8;

    // Paintings at once, as each holds all textures of its models; seconds between two sheets.
    private const int Painters = 4;
    private const double Pause = 0.4;

    private static readonly LogCategory Log = LogCategory.Make("Pictures");

    // What a picture is painted from: its models, and which way the side to be seen looks.
    public sealed record Subject(string Part, IReadOnlyList<(ModelDefinition Model, double3 Position, doubleQuat Rotation)> Pieces, double Turn);

    private readonly Dictionary<string, int> _places = [];
    private readonly ConcurrentQueue<(string Part, byte[] Pixels)> _done = [];

    private byte[] _sheet = [];
    private int _rows;
    private long _shown;

    public bool Started => _rows > 0;

    // Shares of the sheet that a part's picture covers, or null while there is none.
    public (float2 From, float2 To)? this[string part] {

        get {

            if (!_places.TryGetValue(part, out var at) || !_painted.Contains(part)) {

                return null;

            }

            var from = new float2(at % Across / (float)Across, at / Across / (float)_rows);

            return (from, from + new float2(1f / Across, 1f / _rows));

        }

    }

    private readonly HashSet<string> _painted = [];

    public void Start(IReadOnlyList<Subject> subjects) {

        _rows = (subjects.Count + Across - 1) / Across;
        _sheet = new byte[Across * Width * _rows * Height * 4];

        for (var i = 0; i < subjects.Count; i++) {

            _places[subjects[i].Part] = i;

        }

        _ = Task.Run(() => Parallel.ForEach(subjects, new ParallelOptions { MaxDegreeOfParallelism = Painters }, Paint));

    }

    private void Paint(Subject subject) {

        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;

        try {

            var files = subject.Pieces.SelectMany(p => p.Model.Pieces?.Select(h => h.Model ?? $"skins/{h.Finish}.glb") ?? [p.Model.File]).Distinct().Select(f => DerivedCache.Stamp(Path.Combine(modelsRoot, f)));
            var shapes = JsonSerializer.Serialize(subject.Pieces.Select(p => new { p.Model.File, p.Model.Pieces, Scale = $"{p.Model.Scale}", At = $"{p.Position} {p.Rotation}" }));
            var key = DerivedCache.Key([ModelPainter.Version, $"{Width}x{Height} {subject.Turn}", shapes, .. files]);
            var name = $"parts/{subject.Part.Replace('/', '-')}";

            if (DerivedCache.Read(name, key) is not { } pixels) {

                pixels = ModelPainter.Paint(subject.Pieces, modelsRoot, subject.Turn, Width, Height);
                DerivedCache.Write(name, key, pixels);

            }

            _done.Enqueue((subject.Part, pixels));

        } catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException) {

            Log.Info($"No picture of {subject.Part}: {error.Message}");

        } finally {

            Thread.CurrentThread.Priority = ThreadPriority.Normal;

        }

    }

    // The sheet if there is more on it than before, or null.
    public (byte[] Pixels, int Width, int Height)? Take() {

        if (_done.IsEmpty || Stopwatch.GetElapsedTime(_shown).TotalSeconds < Pause) {

            return null;

        }

        while (_done.TryDequeue(out var one)) {

            var at = _places[one.Part];

            for (var y = 0; y < Height; y++) {

                one.Pixels.AsSpan(y * Width * 4, Width * 4).CopyTo(_sheet.AsSpan(((at / Across * Height + y) * Across * Width + at % Across * Width) * 4));

            }

            _painted.Add(one.Part);

        }

        _shown = Stopwatch.GetTimestamp();

        return (_sheet, Across * Width, _rows * Height);

    }

}
