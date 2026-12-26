using System.Runtime.InteropServices;
using System.Text;
using Brutal.Logging;
using Brutal.OpenAlApi;

namespace FullThrust.Game.Audio;

// Where sound goes: to the speakers, or for a scripted run into a file, frame by frame as it is drawn.
public sealed class AudioDevice : IDisposable {

    public const int Rate = 48_000;

    private const int Channels = 2;
    private const int HeaderBytes = 44;

    // Seconds between two looks at whether the speakers are still there.
    private const double LookEvery = 2;

    private static readonly LogCategory Log = LogCategory.Make("Audio");

    private static readonly (AlcContextAttribute, int)[] Playing = [

        (AlcContextAttribute.Frequency, Rate),
        (AlcContextAttribute.OutputLimiter, 1),
        (AlcContextAttribute.MonoSources, 128),
        (AlcContextAttribute.StereoSources, 4),

    ];

    private readonly Device? _speakers;
    private readonly LoopbackDevice? _tape;
    private readonly Context _context;
    private readonly FileStream? _file;

    private short[] _samples = [];
    private double _owed;
    private double _sinceLook;

    private AudioDevice(string? capture) {

        if (capture is null) {

            _speakers = Alc.OpenDevice(null);
            _context = _speakers.CreateContext(new Context.CreateInfo { Attributes = Playing });

        } else {

            _tape = LoopbackDevice.Open(null);
            _context = _tape.CreateContext(new Context.CreateInfo { Attributes = [.. Playing, (AlcContextAttribute.FormatChannels, (int)AlcChannelLayout.Stereo), (AlcContextAttribute.FormatType, (int)AlcSampleType.Short)] });

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(capture))!);
            _file = File.Create(capture);
            _file.Write(new byte[HeaderBytes]);

        }

        Context.MakeCurrent(_context);

        // The game places and tunes everything itself, as sound takes its time to arrive.
        Al.DistanceModel = AlDistanceModel.None;
        Al.DopplerFactor = 0;

    }

    public bool Captures => _tape is not null;

    public LowpassFilter CreateLowpass() => _context.Device.Efx.CreateLowpass();

    // Null on a machine with nothing to play sound on, where the game goes without.
    public static AudioDevice? Open(string? capture) {

        try {

            return new AudioDevice(capture);

        } catch (Exception error) when (error is AlcException or AlException or DllNotFoundException) {

            Log.Warning($"No sound: {error.Message}");

            return null;

        }

    }

    // Goes over to other speakers once those in use are gone, or writes down the sound of the frame.
    public void Update(double seconds) {

        if (_speakers is not null) {

            _sinceLook += seconds;

            if (_sinceLook > LookEvery) {

                _sinceLook = 0;
                Reconnect(_speakers);

            }

            return;

        }

        _owed += seconds * Rate;

        var count = (int)_owed;

        _owed -= count;

        if (_samples.Length < count * Channels) {

            _samples = new short[count * Channels];

        }

        var span = _samples.AsSpan(0, count * Channels);

        _tape!.Render(span, count);
        _file!.Write(MemoryMarshal.AsBytes(span));

    }

    private static void Reconnect(Device speakers) {

        if (speakers.Connected) {

            return;

        }

        try {

            speakers.Reopen(null, Playing);

        } catch (AlcException) {

            // Nothing to play on for now; it is asked again.

        }

    }

    private void WriteHeader(FileStream file) {

        var bytes = (int)(file.Length - HeaderBytes);

        file.Position = 0;

        using var writer = new BinaryWriter(file, Encoding.ASCII, leaveOpen: true);

        writer.Write("RIFF"u8);
        writer.Write(bytes + HeaderBytes - 8);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)Channels);
        writer.Write(Rate);
        writer.Write(Rate * Channels * sizeof(short));
        writer.Write((short)(Channels * sizeof(short)));
        writer.Write((short)(8 * sizeof(short)));
        writer.Write("data"u8);
        writer.Write(bytes);

    }

    public void Dispose() {

        if (_file is not null) {

            WriteHeader(_file);
            _file.Dispose();

        }

        Context.MakeCurrent(null!);
        _context.Dispose();
        _speakers?.Dispose();
        _tape?.Dispose();

    }

}
