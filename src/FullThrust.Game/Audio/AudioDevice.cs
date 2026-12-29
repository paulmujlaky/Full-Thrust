using Brutal.Logging;
using Brutal.OpenAlApi;

namespace FullThrust.Game.Audio;

// The speakers sound goes to.
public sealed class AudioDevice : IDisposable {

    public const int Rate = 48_000;

    // Seconds between two looks at whether the speakers are still there.
    private const double LookEvery = 2;

    private static readonly LogCategory Log = LogCategory.Make("Audio");

    private static readonly (AlcContextAttribute, int)[] Playing = [

        (AlcContextAttribute.Frequency, Rate),
        (AlcContextAttribute.OutputLimiter, 1),
        (AlcContextAttribute.MonoSources, 128),
        (AlcContextAttribute.StereoSources, 4),

    ];

    private readonly Device _speakers;
    private readonly Context _context;

    private double _sinceLook;

    private AudioDevice() {

        _speakers = Alc.OpenDevice(null);
        _context = _speakers.CreateContext(new Context.CreateInfo { Attributes = Playing });

        Context.MakeCurrent(_context);

        // The game places and tunes everything itself, as sound takes its time to arrive.
        Al.DistanceModel = AlDistanceModel.None;
        Al.DopplerFactor = 0;

    }

    public LowpassFilter CreateLowpass() => _context.Device.Efx.CreateLowpass();

    // Null on a machine with nothing to play sound on, where the game goes without.
    public static AudioDevice? Open() {

        try {

            return new AudioDevice();

        } catch (Exception error) when (error is AlcException or AlException or DllNotFoundException) {

            Log.Warning($"No sound: {error.Message}");

            return null;

        }

    }

    // Goes over to other speakers once those in use are gone.
    public void Update(double seconds) {

        _sinceLook += seconds;

        if (_sinceLook > LookEvery) {

            _sinceLook = 0;
            Reconnect(_speakers);

        }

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

    public void Dispose() {

        Context.MakeCurrent(null!);
        _context.Dispose();
        _speakers.Dispose();

    }

}
