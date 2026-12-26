using Brutal.Numerics;
using Brutal.OpenAlApi;
using FullThrust.Core.Audio;

namespace FullThrust.Game.Audio;

// How a sound arrives at the ear: its level there in decibels, the way it comes from in the world, or from all round for none, its pitch, the share of its treble that is left, and how wide it is, from a point to all round.
public struct Arrival() {

    public double Level;
    public double3 Way;

    public double Pitch = 1;
    public double Treble = 1;
    public double Width;

    // Comes through the hull, whatever keeps the outside out.
    public bool Inside;

}

// Something that goes on for as long as it is told to each frame, and holds one of the mixer's voices only while it can be heard.
public sealed class Loop {

    internal Loop(Clip clip) => Clip = clip;

    internal Clip Clip { get; }

    // Those that are parts of one recording and keep in step.
    internal Loop[] Chord = [];

    internal Arrival Arrival;
    internal bool Told;
    internal int Voice = -1;

    // Follows what it is told, so that nothing jumps.
    internal double Heard = Acoustics.Silence;

    public void Play(in Arrival arrival) {

        // One voice cannot be at two levels: what is told last in a frame counts.
        (Arrival, Told) = (arrival, true);

    }

}

// Hands out the sources, and makes all that sounds as loud against the rest as the ear would have it.
public sealed class Mixer : IDisposable {

    private const int VoiceCount = 96;

    // Over a recording as it is: they are quiet enough to keep their peaks.
    private const float MostGain = 3.2f;

    // Seconds a loop takes to follow a new level.
    private const double Ease = 0.05;

    // Seconds for which something short counts in full towards how loud it is, and decibels a second it counts for less after that.
    private const double ShotTime = 0.8;
    private const double ShotDecay = 25;

    // A recording's own level under full scale: the mean of a loop, and of what comes once.
    private const double LoopLevel = -22;
    private const double ShotLevel = -14;

    private struct Voice {

        public AlSource Source;
        public LowpassFilter Filter;

        public Loop? Loop;
        public bool Shot;
        public Arrival Arrival;
        public double Age;

        // The interface's own, which the world's loudness and its pauses leave alone.
        public bool Apart;

        public readonly bool Free => Loop is null && !Shot;

    }

    private readonly Voice[] _voices = new Voice[VoiceCount];
    private readonly List<Loop> _loops = [];
    private readonly Random _random = new();

    private bool _paused;

    public Mixer(AudioDevice device) {

        for (var i = 0; i < _voices.Length; i++) {

            var source = Al.GenSource();

            source.SourceRelative = true;
            _voices[i] = new Voice { Source = source, Filter = device.CreateLowpass() };

        }

    }

    public Ear Ear { get; } = new();

    // How the world is turned down as a whole, in decibels, and dulled: behind a hull, a map or a menu.
    public double Trim { get; set; }

    public double Treble { get; set; } = 1;

    // 0 to 1, from the settings.
    public double Volume { get; set; } = 1;

    public double InterfaceVolume { get; set; } = 1;

    public Loop Loop(Clip clip) {

        var loop = new Loop(clip);

        _loops.Add(loop);

        return loop;

    }

    // Parts of one recording, which start and go on together.
    public Loop[] Chord(params ReadOnlySpan<Clip> clips) {

        var chord = new Loop[clips.Length];

        for (var i = 0; i < chord.Length; i++) {

            chord[i] = Loop(clips[i]);
            chord[i].Chord = chord;

        }

        return chord;

    }

    // Lets go of a loop for good.
    public void Drop(Loop loop) {

        if (loop.Voice >= 0) {

            Release(ref _voices[loop.Voice]);

        }

        _loops.Remove(loop);

    }

    public void Shoot(Sound sound, in Arrival arrival) => Start(sound, arrival, false);

    // Straight to the speakers, at a level under their full scale.
    public void Tell(Sound sound) => Start(sound, new Arrival { Level = sound.Level }, true);

    private void Start(Sound sound, in Arrival arrival, bool apart) {

        if (sound.Clips.Length == 0 || !apart && Ear.Hear(arrival.Level) + Outside(arrival) < Ear.Inaudible || Take() is not (>= 0 and var index)) {

            return;

        }

        ref var voice = ref _voices[index];

        voice.Shot = true;
        voice.Apart = apart;
        voice.Age = 0;
        voice.Arrival = arrival with { Pitch = arrival.Pitch * (1 + sound.Data.Vary * (_random.NextDouble() * 2 - 1)) };

        voice.Source.Buffer = sound.Clips[_random.Next(sound.Clips.Length)].Buffer;
        voice.Source.Looping = false;

        Ear.Startle(apart ? 0 : arrival.Level + Outside(arrival));
        Apply(ref voice, voice.Arrival, Gain(voice), doubleQuat.Identity);
        voice.Source.Play();

    }

    public void Update(doubleQuat camera, bool paused, double seconds) {

        if (paused != _paused) {

            Pause(paused);

        }

        var toCamera = doubleQuat.Conjugate(camera);

        if (!paused) {

            Ear.Update(Loudest(seconds), seconds);

        }

        foreach (var loop in _loops) {

            Follow(loop, toCamera, paused, seconds);

        }

        for (var i = 0; i < _voices.Length; i++) {

            ref var voice = ref _voices[i];

            if (!voice.Shot || paused && !voice.Apart) {

                continue;

            }

            voice.Age += seconds;

            if (voice.Source.State == AlSourceState.Stopped) {

                Release(ref voice);

                continue;

            }

            Apply(ref voice, voice.Arrival, Gain(voice), toCamera);

        }

    }

    // The world has been left or begins anew: nothing of it is to sound on.
    public void Silence() {

        for (var i = 0; i < _voices.Length; i++) {

            if (!_voices[i].Free && !_voices[i].Apart) {

                Release(ref _voices[i]);

            }

        }

    }

    private double Outside(in Arrival arrival) => arrival.Inside ? 0 : Trim;

    private double Loudest(double seconds) {

        var power = 0.0;

        foreach (var loop in _loops) {

            // What came out of the loops last frame, eased as it is.
            power += loop.Voice >= 0 ? Math.Pow(10, (loop.Heard + loop.Clip.Level - LoopLevel) / 10) : 0;

        }

        foreach (ref readonly var voice in _voices.AsSpan()) {

            power += voice.Shot && !voice.Apart ? Math.Pow(10, (voice.Arrival.Level + Outside(voice.Arrival) - Math.Max(voice.Age + seconds - ShotTime, 0) * ShotDecay) / 10) : 0;

        }

        return 10 * Math.Log10(Math.Max(power, 1e-20));

    }

    private void Follow(Loop loop, doubleQuat toCamera, bool paused, double seconds) {

        if (paused) {

            return;

        }

        var level = loop.Told && loop.Clip.Exists ? Math.Max(loop.Arrival.Level + Outside(loop.Arrival), Acoustics.Silence) : Acoustics.Silence;

        loop.Told = false;

        // Eased as a share of full loudness: from silence a thing comes up at once, and into it it fades.
        var share = 1 - Math.Exp(-seconds / Ease);
        var now = Acoustics.Ratio(loop.Heard);

        loop.Heard = Acoustics.Decibels(now + (Acoustics.Ratio(level) - now) * share);

        var gain = Ear.Hear(loop.Heard);

        if (gain < Ear.Inaudible) {

            if (loop.Voice >= 0) {

                Release(ref _voices[loop.Voice]);

            }

            return;

        }

        if (loop.Voice < 0) {

            if (Take() is not (>= 0 and var index)) {

                return;

            }

            ref var taken = ref _voices[index];

            (taken.Loop, loop.Voice) = (loop, index);
            taken.Source.Buffer = loop.Clip.Buffer;
            taken.Source.Looping = true;
            taken.Source.SecOffset = Step(loop) ?? (float)(_random.NextDouble() * loop.Clip.Seconds * 0.9);

        }

        ref var voice = ref _voices[loop.Voice];

        Apply(ref voice, loop.Arrival, Acoustics.Ratio(gain - LoopLevel) * Volume, toCamera);

        if (voice.Source.State != AlSourceState.Playing) {

            voice.Source.Play();

        }

    }

    // Where the rest of its recording is, if any of it plays.
    private float? Step(Loop loop) {

        foreach (var other in loop.Chord) {

            if (other != loop && other.Voice >= 0) {

                return _voices[other.Voice].Source.SecOffset;

            }

        }

        return null;

    }

    private double Gain(in Voice voice) => voice.Apart
        ? Acoustics.Ratio(voice.Arrival.Level) * InterfaceVolume
        : Acoustics.Ratio(Ear.Hear(voice.Arrival.Level + Outside(voice.Arrival)) - ShotLevel) * Volume;

    private void Apply(ref Voice voice, in Arrival arrival, double gain, doubleQuat toCamera) {

        var treble = voice.Apart || arrival.Inside ? arrival.Treble : arrival.Treble * Treble;
        var way = arrival.Way.Length() > 1e-6 ? toCamera * double3.Normalize(arrival.Way) : double3.Zero;

        voice.Source.Gain = (float)Math.Clamp(gain, 0, MostGain);
        voice.Source.MaxGain = MostGain;
        voice.Source.Pitch = (float)Math.Clamp(arrival.Pitch, 0.1, 4);
        voice.Source.Position = new float3((float)way.X, (float)way.Y, (float)way.Z);
        voice.Source.SourceRadius = (float)(Math.Clamp(arrival.Width, 0, 1) * 1.2);

        voice.Filter.GainHf = (float)Math.Clamp(treble, 0, 1);
        voice.Source.DirectFilter = voice.Filter;

    }

    private int Take() {

        for (var i = 0; i < _voices.Length; i++) {

            if (_voices[i].Free) {

                return i;

            }

        }

        return -1;

    }

    private static void Release(ref Voice voice) {

        voice.Source.Stop();
        voice.Source.Buffer = AlBuffer.Null;

        if (voice.Loop is { } loop) {

            loop.Voice = -1;

        }

        (voice.Loop, voice.Shot) = (null, false);

    }

    private void Pause(bool paused) {

        _paused = paused;

        foreach (ref var voice in _voices.AsSpan()) {

            if (voice.Free || voice.Apart) {

                continue;

            }

            if (paused) {

                voice.Source.Pause();

            } else if (voice.Source.State == AlSourceState.Paused) {

                voice.Source.Play();

            }

        }

    }

    public void Dispose() {

        foreach (ref var voice in _voices.AsSpan()) {

            voice.Source.Stop();
            voice.Source.Delete();
            voice.Filter.Delete();

        }

    }

}
