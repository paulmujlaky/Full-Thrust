using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Brutal.Logging;
using Brutal.OpenAlApi;
using FullThrust.Core.Audio;
using NVorbis;

namespace FullThrust.Game.Audio;

// Plays what the score asks for, straight off the disk and on a thread of its own, one piece fading into the next.
public sealed class MusicPlayer : IDisposable {

    private const int DeckCount = 3;

    // Pieces of a track that wait to be played, and the seconds in each.
    private const int Pieces = 5;
    private const double PieceTime = 0.4;

    private const int StepMilliseconds = 40;

    // Seconds the volume takes to follow what it is told.
    private const double Ease = 0.4;

    // How much faster the treble of a piece fades than all of it, as it goes and as it comes.
    private const double Closing = 2.5;
    private const double Opening = 0.7;

    private static readonly LogCategory Log = LogCategory.Make("Audio");

    private sealed class Deck {

        public required AlSource Source;
        public required LowpassFilter Filter;
        public required AlBuffer[] Buffers;

        public VorbisReader? Reader;
        public readonly Queue<AlBuffer> Empty = new();
        public bool Ended;

        // How far it is faded in, and the share it gains or loses a second.
        public double Fade;
        public double Slope;

    }

    private readonly Deck[] _decks = new Deck[DeckCount];
    private readonly string _folder;
    private readonly float[] _samples = new float[(int)(AudioDevice.Rate * PieceTime) * 2];
    private readonly short[] _packed = new short[(int)(AudioDevice.Rate * PieceTime) * 2];
    private readonly AlBuffer[] _one = new AlBuffer[1];

    private readonly ConcurrentQueue<Cue> _cues = new();
    private readonly Thread? _thread;
    private volatile bool _stops;

    private double _volume;

    public MusicPlayer(AudioDevice device, string folder) {

        _folder = folder;

        for (var i = 0; i < _decks.Length; i++) {

            var source = Al.GenSource();

            source.SourceRelative = true;
            _decks[i] = new Deck { Source = source, Filter = device.CreateLowpass(), Buffers = Al.GenBuffers(Pieces) };
            Clear(_decks[i]);

        }

        // A captured run plays by its own clock, so that every one comes out the same.
        if (!device.Captures) {

            _thread = new Thread(Run) { IsBackground = true, Name = "Music" };
            _thread.Start();

        }

    }

    // 0 to 1, and the share of the treble let through.
    public double Volume { get; set; } = 1;

    public double Treble { get; set; } = 1;

    public bool Has(string track) => File.Exists(PathOf(track));

    private string PathOf(string track) => Path.Combine(_folder, track + ".ogg");

    public void Take(in Cue cue) => _cues.Enqueue(cue);

    public void Update(double seconds) {

        if (_thread is null) {

            Step(seconds);

        }

    }

    private void Run() {

        var last = Stopwatch.GetTimestamp();

        while (!_stops) {

            var now = Stopwatch.GetTimestamp();

            Step(Stopwatch.GetElapsedTime(last, now).TotalSeconds);
            last = now;
            Thread.Sleep(StepMilliseconds);

        }

    }

    private void Step(double seconds) {

        while (_cues.TryDequeue(out var cue)) {

            Follow(cue);

        }

        _volume += (Volume - _volume) * (1 - Math.Exp(-seconds / Ease));

        foreach (var deck in _decks) {

            if (deck.Reader is null) {

                continue;

            }

            deck.Fade = Math.Clamp(deck.Fade + deck.Slope * seconds, 0, 1);

            if (deck.Fade <= 0 && deck.Slope < 0) {

                Clear(deck);

                continue;

            }

            // Equal power, so that two that cross are as loud as one.
            deck.Source.Gain = (float)(Math.Sin(deck.Fade * Math.PI / 2) * _volume);

            // It closes up as it goes and opens as it comes, as if through a door, which hides the seam between two that share no beat.
            deck.Filter.GainHf = (float)(Treble * (deck.Slope < 0 ? Math.Pow(deck.Fade, Closing) : Math.Pow(deck.Fade, Opening)));
            deck.Source.DirectFilter = deck.Filter;
            Fill(deck, deck.Reader);

        }

    }

    private void Follow(in Cue cue) {

        foreach (var deck in _decks) {

            // One that is on its way out keeps to its own pace, or its end would be cut off.
            deck.Slope = deck.Slope < 0 ? deck.Slope : -1 / Math.Max(cue.FadeOut, 0.05);

        }

        if (cue.Track is not { } track) {

            return;

        }

        var next = _decks.MinBy(d => d.Reader is null ? -1 : d.Fade)!;

        Clear(next);

        try {

            next.Reader = new VorbisReader(PathOf(track));

            // The reader trips over a seek to its very beginning.
            if (cue.From > 0.1) {

                next.Reader.TimePosition = TimeSpan.FromSeconds(cue.From);

            }

        } catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or InvalidOperationException) {

            Log.Warning($"Cannot play {track}: {error.Message}");
            Clear(next);

            return;

        }

        (next.Fade, next.Slope) = (0, 1 / Math.Max(cue.FadeIn, 0.05));

    }

    // Puts what comes next into the pieces that have been played.
    private void Fill(Deck deck, VorbisReader reader) {

        for (var done = deck.Source.BuffersProcessed; done > 0; done--) {

            deck.Source.UnqueueBuffers(_one);
            deck.Empty.Enqueue(_one[0]);

        }

        while (!deck.Ended && deck.Empty.TryPeek(out var buffer)) {

            var count = 0;

            for (var read = 1; read > 0 && count < _samples.Length; count += read) {

                read = reader.ReadSamples(_samples, count, _samples.Length - count);

            }

            deck.Ended = count < _samples.Length;

            if (count == 0) {

                break;

            }

            SoundLibrary.Pack(_samples.AsSpan(0, count), _packed);
            buffer.SetData(AlFormat.Stereo16, MemoryMarshal.AsBytes(_packed.AsSpan(0, count)), reader.SampleRate);
            _one[0] = deck.Empty.Dequeue();
            deck.Source.QueueBuffers(_one);

        }

        // It stops by itself if the disk could not keep up.
        if (deck.Source.State != AlSourceState.Playing && deck.Source.BuffersQueued > 0) {

            deck.Source.Play();

        }

    }

    private static void Clear(Deck deck) {

        deck.Source.Stop();
        deck.Source.Buffer = AlBuffer.Null;
        deck.Reader?.Dispose();
        deck.Reader = null;
        deck.Ended = false;
        deck.Empty.Clear();

        foreach (var buffer in deck.Buffers) {

            deck.Empty.Enqueue(buffer);

        }

    }

    public void Dispose() {

        _stops = true;
        _thread?.Join();

        foreach (var deck in _decks) {

            Clear(deck);
            deck.Source.Delete();
            deck.Filter.Delete();
            Al.DeleteBuffers(deck.Buffers);

        }

    }

}
