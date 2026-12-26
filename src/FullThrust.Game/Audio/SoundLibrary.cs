using System.Runtime.InteropServices;
using Brutal.Logging;
using Brutal.OpenAlApi;
using FullThrust.Core.Audio;
using NVorbis;

namespace FullThrust.Game.Audio;

// One recording, ready to be played, and its mean level in decibels under full scale.
public readonly record struct Clip(AlBuffer Buffer, double Seconds, double Level) {

    public bool Exists => Seconds > 0;

}

// A sound of the bank with its recordings.
public sealed record Sound(SoundData Data, Clip[] Clips) {

    public double Level => Data.Level;

}

// Every sound effect, unpacked into memory. Reading them takes a second, so it is done beside the rest of the loading.
public sealed class SoundLibrary : IDisposable {

    private static readonly LogCategory Log = LogCategory.Make("Audio");

    private readonly Dictionary<string, Clip> _clips = [];
    private readonly Dictionary<string, Sound> _sounds = [];

    private SoundLibrary(SoundBank bank) => Bank = bank;

    public SoundBank Bank { get; }

    // What was not fetched is left out, and stays silent.
    public static SoundLibrary Load(SoundBank bank, string folder) {

        var library = new SoundLibrary(bank);
        var files = bank.Files.ToArray();

        Parallel.ForEach(files, file => {

            var path = Path.Combine(folder, file + ".ogg");

            if (!File.Exists(path)) {

                return;

            }

            var clip = Read(path);

            lock (library._clips) {

                library._clips[file] = clip;

            }

        });

        if (library._clips.Count < files.Length) {

            Log.Warning($"{files.Length - library._clips.Count} of {files.Length} sounds are missing. Fetch them with \"sh tools/fetch-audio.sh\".");

        }

        foreach (var (name, data) in bank.Sounds) {

            library._sounds[name] = new Sound(data, [.. data.Files.Select(library.Clip).Where(c => c.Exists)]);

        }

        return library;

    }

    public Clip Clip(string file) => _clips.GetValueOrDefault(file);

    public Sound Sound(string name) => _sounds.TryGetValue(name, out var sound) ? sound : throw new InvalidDataException($"No sound '{name}' in the bank.");

    private static Clip Read(string path) {

        using var reader = new VorbisReader(path);

        var samples = new float[reader.TotalSamples * reader.Channels];
        var count = 0;

        for (var read = 1; read > 0 && count < samples.Length; count += read) {

            read = reader.ReadSamples(samples, count, samples.Length - count);

        }

        var packed = new short[count];

        Pack(samples.AsSpan(0, count), packed);

        var buffer = Al.GenBuffer();

        buffer.SetData(reader.Channels == 1 ? AlFormat.Mono16 : AlFormat.Stereo16, MemoryMarshal.AsBytes(packed.AsSpan()), reader.SampleRate);

        var power = 0.0;

        foreach (var sample in samples.AsSpan(0, count)) {

            power += sample * sample;

        }

        return new Clip(buffer, (double)count / reader.Channels / reader.SampleRate, 10 * Math.Log10(Math.Max(power / Math.Max(count, 1), 1e-20)));

    }

    public static void Pack(ReadOnlySpan<float> samples, Span<short> packed) {

        for (var i = 0; i < samples.Length; i++) {

            packed[i] = (short)(Math.Clamp(samples[i], -1, 1) * short.MaxValue);

        }

    }

    public void Dispose() {

        foreach (var clip in _clips.Values) {

            clip.Buffer.Delete();

        }

    }

}
