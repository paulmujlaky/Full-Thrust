using Brutal.Numerics;
using FullThrust.Core.Atmosphere;
using FullThrust.Core.Audio;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Simulation;
using FullThrust.Core.Space;
using FullThrust.Game.Controls;
using FullThrust.Game.Flight;
using FullThrust.Game.Rendering.Weather;

namespace FullThrust.Game.Audio;

// All that is heard. Sound here takes its time, thins out with the air and changes pitch with speed as it would, except that whoever follows a vessel hears it as if they flew along.
public sealed partial class AudioSystem : IDisposable {

    // Largest step of time that sound carries on over; warp and jumps beyond it start afresh.
    private const double LongestStep = 0.5;

    // Tones that stand for the treble and for all the rest in what the air takes off.
    private const double HighTone = 5000;
    private const double LowTone = 200;

    // What an ear that rides along has round it, as far as treble goes: degrees, humidity and pascals.
    private static readonly (double, double, double) MildAir = (20, 0.7, 101_325);

    // How much the world is turned down in decibels, and dulled, on board and on the map, and the seconds that takes. The hangar hears none of it.
    private static readonly (double Trim, double Treble) Open = (0, 1);
    private static readonly (double Trim, double Treble) OnBoard = (-10, 0.3);
    private static readonly (double Trim, double Treble) OnMap = (-14, 0.2);
    private static readonly (double Trim, double Treble) Covered = (-90, 0.2);
    private const double TrimEase = 0.2;

    // Metres from the vessel that the map's ear stands.
    private const double MapEar = 120;

    private readonly AudioDevice _device;
    private readonly Mixer _mixer;
    private readonly MusicPlayer _player;
    private readonly Score _score;
    private readonly MusicMemory _heard;
    private readonly Task<SoundLibrary> _loading;

    private readonly FlightSession _session;
    private readonly CelestialSystem _bodies;
    private readonly SimulationClock _clock;
    private readonly TimeWarpController _warp;

    private SoundLibrary? _library;

    // Where the ear is, fixed to the body it is on, and the air round it.
    private CelestialBody _body;
    private double3 _ear;
    private doubleQuat _turn = doubleQuat.Identity;
    private double3 _center;
    private AtmosphereSample _air;

    // Decibels a metre of air takes off the treble and the rest, and off each band of an engine.
    private double _dulling;
    private double _fading;
    private readonly double[] _toning = new double[ExhaustTone.Tones.Length];

    // The vessel the ear goes along with, and whether it is bolted to it.
    private Vessel? _ridden;
    private bool _aboard;

    private double _time;
    private double _seconds;
    private (double Trim, double Treble) _cover = Covered;

    private AudioSystem(AudioDevice device, FlightSession session, CelestialSystem bodies, SimulationClock clock, TimeWarpController warp) {

        var data = Path.Combine(AppContext.BaseDirectory, "data", "audio");
        var bank = SoundBank.LoadFile(Path.Combine(data, "sounds.json"));
        var book = MusicBook.LoadFile(Path.Combine(data, "music.json"));

        (_device, _session, _bodies, _clock, _warp) = (device, session, bodies, clock, warp);
        _body = bodies.Root;
        _mixer = new Mixer(device);
        _player = new MusicPlayer(device, Path.Combine(data, "music"));
        _loading = Task.Run(() => SoundLibrary.Load(bank, Path.Combine(data, "effects")));

        book.Keep(_player.Has);
        _heard = session.Settings.Scripted ? new MusicMemory() : MusicMemory.LoadFile(HeardPath);
        _score = new Score(book, device.Captures ? new Random(1) : new Random(), _heard);
        _session.Started += Clear;

    }

    // Null where nothing can be played.
    public static AudioSystem? Start(FlightSession session, CelestialSystem bodies, SimulationClock clock, TimeWarpController warp, string? capture) {

        return AudioDevice.Open(capture) is { } device ? new AudioSystem(device, session, bodies, clock, warp) : null;

    }

    public WeatherSystem? Weather { get; set; }

    // Whether the camera follows the vessel, rather than something else or nothing.
    public bool Follows { get; set; }

    // Once a frame, after the simulation, the camera and the weather have moved on.
    public void Update(Camera camera, double realSeconds) {

        var settings = _session.Settings;
        var paused = _clock.Paused;

        _mixer.Volume = settings.Volume * settings.EffectsVolume;
        _mixer.InterfaceVolume = settings.Volume * settings.InterfaceVolume;

        if (_library is null && _loading.IsCompleted) {

            _library = _loading.GetAwaiter().GetResult();
            Settle(_library);

        }

        if (_library is not null) {

            Listen(camera);
            Cover(realSeconds);

            if (!paused) {

                UpdateVessels();
                UpdateRide();
                UpdatePad();
                UpdateFires();
                UpdatePlace();
                UpdateWaves();

            }

            _mixer.Update(camera.Rotation, paused, realSeconds);

        }

        UpdateMusic(realSeconds, paused);
        _device.Update(realSeconds);

    }

    // Sounds of the interface, by name.
    public void Tell(string name) {

        if (_library is not null) {

            _mixer.Tell(_library.Sound(name));

        }

    }

    private void Settle(SoundLibrary library) {

        MakeEvents(library);
        MakeRide(library);
        MakePad(library);
        MakeFailures(library);
        MakePlace(library);

    }

    private void Clear() {

        ClearVessels();
        ClearEvents();
        _mixer.Silence();

    }

    private void Listen(Camera camera) {

        var simulation = _session.Simulation;
        var time = simulation.Time;
        var map = _session.Screen == GameScreen.Map;
        var focus = simulation.Focus;

        // What was on its way before a jump in time never comes.
        if (time < _time || time > _time + LongestStep) {

            ClearVessels();
            ClearEvents();

        }

        _seconds = Math.Clamp(time - _time, 0, LongestStep);
        _time = time;

        _ridden = focus is not null && _session.Flight.Lost is null && (map || Follows && _session.Views.Seen != FlightView.Ground) ? focus : null;
        _aboard = !map && _ridden is not null && _session.Views.Seen == FlightView.Onboard;

        var world = camera.Position;

        if (map && focus is not null) {

            world = focus.CenterOfMass + focus.Rotation * double3.UnitX * MapEar;

        }

        _body = _bodies.DominantBodyAt(world, time);
        _center = _bodies.StateAt(_body.Index, time).Position;
        _turn = _body.RotationAt(time);
        _ear = ToBody(world);
        _air = _body.AtmosphereModel is { } model ? model.Sample(Math.Max(_ear.Length() - _body.Radius, 0)) : AtmosphereSample.Vacuum;

        var weather = Weather?.Body == _body ? Weather : null;
        var celsius = weather?.Temperature ?? _air.Temperature - 273.15;
        var humidity = weather?.Humidity ?? 0.3;

        // Thin and cold air swallows treble within metres, which would leave nothing but a rumble of a ride along.
        var (warmth, moisture, pressure) = _ridden is null ? (celsius, humidity, _air.Pressure) : MildAir;

        _dulling = Acoustics.Absorption(HighTone, warmth, moisture, pressure);
        _fading = Acoustics.Absorption(LowTone, warmth, moisture, pressure);

        for (var b = 0; b < _toning.Length; b++) {

            _toning[b] = Acoustics.Absorption(ExhaustTone.Tones[b], warmth, moisture, pressure);

        }

    }

    private void Cover(double seconds) {

        var wanted = _session.Screen == GameScreen.Loading || _session.Hidden || _session.InHangar ? Covered
            : _session.Screen == GameScreen.Map ? OnMap
            : _aboard ? OnBoard
            : Open;

        var share = 1 - Math.Exp(-seconds / TrimEase);

        _cover.Trim += (wanted.Trim - _cover.Trim) * share;
        _cover.Treble += (wanted.Treble - _cover.Treble) * share;
        (_mixer.Trim, _mixer.Treble) = _cover;

    }

    private double3 ToBody(double3 world) => doubleQuat.Conjugate(_turn) * (world - _center);

    private double3 ToWorldWay(double3 way) => _turn * way;

    // How something at a place on the body arrives, once it does.
    private Arrival From(double level, double3 position, double size) {

        var way = position - _ear;
        var distance = way.Length();

        return new Arrival {

            Level = level + Carried(distance, size),
            Way = ToWorldWay(way),
            Treble = Dulled(distance),
            Width = size / Math.Max(distance, 1),

        };

    }

    // Decibels lost on the way, and to what little air there may be at the ear.
    private double Carried(double distance, double size) => Acoustics.Spread(distance, size) + Acoustics.Thinness(_air.Density) - distance * _fading;

    private double Dulled(double distance) => Acoustics.Ratio(-distance * _dulling);

    public void Dispose() {

        Remember();
        _loading.Wait();
        _player.Dispose();
        _mixer.Dispose();
        _loading.Result.Dispose();
        _device.Dispose();

    }

}
