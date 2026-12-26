using Brutal.Numerics;
using FullThrust.Core.Audio;
using FullThrust.Core.Flight;

namespace FullThrust.Game.Audio;

// The nearest launch pad at work: its water, the vapor off its lines, and its machinery.
public sealed partial class AudioSystem {

    // Metres past which a pad is not heard.
    private const double PadReach = 8000;

    // Seconds from which something takes a crane's motor to move, rather than a spring.
    private const double Heavy = 5;

    private const double PadSize = 25;

    // Share of a vent that a loaded vehicle's lines let off.
    private const double Boiloff = 0.35;

    private Loop _deluge = null!;
    private Loop _runoff = null!;
    private Loop _crane = null!;
    private Loop _boiloff = null!;

    private (Sound Deluge, Sound Runoff, Sound Crane) _plant;

    private LaunchPad? _pad;
    private double[] _channels = [];

    private void MakePad(SoundLibrary library) {

        _plant = (library.Sound("deluge"), library.Sound("runoff"), library.Sound("crane"));

        _deluge = Hold(_plant.Deluge);
        _runoff = Hold(_plant.Runoff);
        _crane = Hold(_plant.Crane);
        _boiloff = Hold(_ride.Vent);

    }

    private void UpdatePad() {

        LaunchPad? nearest = null;
        var least = PadReach;

        foreach (var pad in _session.Simulation.Pads) {

            var distance = pad.Body == _body.Index ? (pad.Mount - _ear).Length() : PadReach;

            (nearest, least) = distance < least ? (pad, distance) : (nearest, least);

        }

        if (nearest != _pad) {

            _pad = nearest;
            _channels = nearest is null ? [] : new double[nearest.Data.Channels.Count];

            for (var i = 0; i < _channels.Length; i++) {

                _channels[i] = nearest!.Value(i);

            }

        }

        if (_pad is null) {

            return;

        }

        if (_pad.Flow() is > 0.01 and var flow) {

            _deluge.Play(From(_plant.Deluge.Level + Acoustics.Decibels(flow), _pad.Mount, PadSize));

        }

        if (_pad.Runoff > 0.01) {

            _runoff.Play(From(_plant.Runoff.Level + Acoustics.Decibels(_pad.Runoff), _pad.Center, PadSize * 2));

        }

        Work(_pad);
        Boil(_pad);

    }

    private void Work(LaunchPad pad) {

        for (var i = 0; i < _channels.Length; i++) {

            var channel = pad.Data.Channels[i];
            var (before, now) = (_channels[i], pad.Value(i));

            _channels[i] = now;

            if (before == now || channel.Name.StartsWith("water")) {

                continue;

            }

            if (channel.Seconds >= Heavy) {

                _crane.Play(From(_plant.Crane.Level, pad.Mount, 15));

            } else if (before == 0) {

                _waves.Add(new Wave { Sound = _latch, Time = _time, Position = pad.Mount, Level = _latch.Level + 6, Size = 10 });

            }

            // What is heavy stops with a clank.
            if (channel.Seconds >= Heavy && now is <= 0 or >= 1) {

                _waves.Add(new Wave { Sound = _latch, Time = _time, Position = pad.Mount, Level = _latch.Level, Size = 10 });

            }

        }

    }

    private void Boil(LaunchPad pad) {

        if (pad.Data.Vents.Count == 0) {

            return;

        }

        foreach (var vessel in _session.Simulation.Vessels) {

            if (vessel.Situation == VesselSituation.Held && !vessel.Flown && (ToBody(vessel.CenterOfMass) - pad.Mount).Length() < 200) {

                _boiloff.Play(From(_ride.Vent.Level + Acoustics.Decibels(Boiloff), pad.Mount + pad.Frame * new double3(0, vessel.Reach / 3, 0), 15));

                return;

            }

        }

    }

}
