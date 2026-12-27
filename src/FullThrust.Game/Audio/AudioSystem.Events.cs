using Brutal.Numerics;
using FullThrust.Core.Audio;
using FullThrust.Core.Flight;

namespace FullThrust.Game.Audio;

// Whatever happens once: it sends out a wave, which is heard when it gets here.
public sealed partial class AudioSystem {

    // Decibels that a bang on the hull loses on its way through it.
    private const double ThroughHull = -58;

    // Fireball in metres that the bank's explosion is for.
    private const double Fireball = 20;

    // Decibels that wheels set down more softly than legs.
    private const double WheelsSoft = -10;

    // Metres past which thunder only rolls.
    private const double ThunderFar = 5000;

    // Seconds between two warnings, and shares of what a hull can take from which there is one.
    private const double WarningGap = 9;
    private const double WarningLoad = 0.85;
    private const double WarningHeat = 0.6;

    // Metres a second at which tyres that touch down squeal.
    private const double ScreechSpeed = 30;

    private struct Wave {

        public Sound Sound;
        public double Time;
        public double3 Position;
        public double Level;
        public double Size;
        public Vessel? From;

    }

    // What was true of a vessel last frame.
    private sealed class Memory {

        public VesselFate Fate;
        public int Failed;
        public int Wheels;
        public required double[] Groups;
        public required CanopyPhase[] Canopies;

    }

    private readonly List<Wave> _waves = [];
    private readonly Dictionary<Vessel, Memory> _memories = [];
    private readonly List<Vessel> _forgotten = [];

    // Vessels seen first are all there was, rather than newly parted.
    private bool _fresh = true;

    private double _lastBurst;
    private double _lastFlash;
    private double _warned = double.NegativeInfinity;
    private bool _strained;

    private Sound _separation = null!;
    private Sound _explosion = null!;
    private Sound _touchdown = null!;
    private Sound _screech = null!;
    private Sound _catch = null!;
    private Sound _splash = null!;
    private Sound _latch = null!;
    private Sound _parachute = null!;
    private Sound _thunder = null!;
    private Sound _farThunder = null!;

    private void MakeEvents(SoundLibrary library) {

        _separation = library.Sound("separation");
        _explosion = library.Sound("explosion");
        _touchdown = library.Sound("touchdown");
        _screech = library.Sound("screech");
        _catch = library.Sound("catch");
        _splash = library.Sound("splash");
        _latch = library.Sound("latch");
        _parachute = library.Sound("parachute");
        _thunder = library.Sound("thunder");
        _farThunder = library.Sound("thunder-far");

    }

    private void ClearEvents() {

        _waves.Clear();
        _memories.Clear();
        _fresh = true;
        _lastBurst = _lastFlash = _session.Simulation.Time;
        _warned = double.NegativeInfinity;

    }

    // From a place in the world, now.
    private void Send(Sound sound, double level, double3 world, double size, Vessel? from) => _waves.Add(new Wave { Sound = sound, Time = _time, Position = ToBody(world), Level = level, Size = size, From = from });

    private void UpdateWaves() {

        NoteVessels();
        NoteBursts();
        NoteFlashes();

        for (var i = _waves.Count - 1; i >= 0; i--) {

            var wave = _waves[i];
            var ridden = wave.From is not null && wave.From == _ridden;
            var place = ridden ? ToBody(wave.From!.CenterOfMass) : wave.Position;
            var distance = (place - _ear).Length();
            var due = ridden || _air.IsVacuum || (_time - wave.Time) * _air.SpeedOfSound >= distance;

            if (!due) {

                continue;

            }

            _waves.RemoveAt(i);

            var arrival = From(wave.Level, place, wave.Size);
            var hull = wave.Level + ThroughHull - (_aboard ? 0 : HullAside);

            // Through the hull it needs no air, but there it is dull.
            if (ridden && hull > arrival.Level) {

                arrival = arrival with { Level = hull, Treble = 0.25, Width = 1, Inside = true };

            }

            _mixer.Shoot(wave.Sound, arrival);

        }

    }

    private void NoteVessels() {

        _forgotten.Clear();
        _forgotten.AddRange(_memories.Keys);

        var parted = false;

        foreach (var vessel in _session.Simulation.Vessels) {

            _forgotten.Remove(vessel);

            if (_memories.TryGetValue(vessel, out var memory)) {

                Compare(vessel, memory);

                continue;

            }

            _memories[vessel] = new Memory { Fate = vessel.Fate, Failed = Failed(vessel), Groups = [.. vessel.GroupFraction], Canopies = [.. vessel.Canopies.Select(c => c.Phase)] };

            // One bang, however many pieces it makes; both halves feel it.
            if (!_fresh && !parted) {

                parted = true;
                Send(_separation, _separation.Level + Acoustics.Thinness(vessel.Environment.Air.Density) * 0.5, vessel.CenterOfMass, 5, _ridden?.Spawn == vessel.Spawn ? _ridden : vessel);

            }

        }

        foreach (var vessel in _forgotten) {

            _memories.Remove(vessel);

        }

        _fresh = false;

        if (_session.Simulation.Focus is { } focus) {

            Watch(focus);

        }

    }

    private void Compare(Vessel vessel, Memory memory) {

        if (vessel.Fate != memory.Fate) {

            memory.Fate = vessel.Fate;

            var sound = vessel.Fate switch {

                VesselFate.Caught => _catch,
                VesselFate.Splashed => _splash,
                VesselFate.Landed when vessel.WheelsDown == 0 => _touchdown,
                _ => null,

            };

            if (sound is not null) {

                Send(sound, sound.Level, vessel.Position + vessel.Rotation * new double3(0, vessel.Sole, 0), 8, vessel);

            }

        }

        // The tyres of each leg as they are dragged up to speed.
        if (vessel.WheelsDown > memory.Wheels && vessel.Environment.AirSpeed > ScreechSpeed) {

            var place = vessel.Position + vessel.Rotation * new double3(0, vessel.Sole, 0);

            Send(_screech, _screech.Level, place, 8, vessel);
            Send(_touchdown, _touchdown.Level + WheelsSoft, place, 8, vessel);

        }

        memory.Wheels = vessel.WheelsDown;

        // What folds out locks with a clank.
        for (var g = 0; g < memory.Groups.Length; g++) {

            var (before, now) = (memory.Groups[g], vessel.GroupFraction[g]);

            memory.Groups[g] = now;

            if (before != now && now is <= 0 or >= 1) {

                Send(_latch, _latch.Level + Acoustics.Thinness(vessel.Environment.Air.Density), vessel.CenterOfMass, 5, vessel);

            }

        }

        for (var p = 0; p < memory.Canopies.Length; p++) {

            var phase = vessel.Canopies[p].Phase;

            if (phase == CanopyPhase.Out && memory.Canopies[p] == CanopyPhase.Packed) {

                Send(_parachute, _parachute.Level + Acoustics.Thinness(vessel.Environment.Air.Density), vessel.CenterOfMass, 5, vessel);

            }

            memory.Canopies[p] = phase;

        }

        var failed = Failed(vessel);

        if (failed > memory.Failed && vessel == _session.Simulation.Focus) {

            Warn();

        }

        memory.Failed = failed;

    }

    private static int Failed(Vessel vessel) {

        var count = 0;

        foreach (ref readonly var engine in vessel.Engines.AsSpan()) {

            count += engine.Failed ? 1 : 0;

        }

        return count;

    }

    // A beep as the hull nears what it can take, and none again until it has had some rest.
    private void Watch(Vessel vessel) {

        var strained = vessel.Fate == VesselFate.Flying && vessel.Flown && FlightDynamics.Strain(vessel) > WarningLoad || Hot(vessel);

        if (strained && !_strained) {

            Warn();

        }

        _strained = strained;

    }

    private static bool Hot(Vessel vessel) {

        for (var s = 0; s < vessel.Stages.Length; s++) {

            if (vessel.Stages[s] && vessel.StageHeat[s].Damage > WarningHeat) {

                return true;

            }

        }

        return false;

    }

    private void Warn() {

        if (_time - _warned > WarningGap) {

            _warned = _time;
            Tell("warning");

        }

    }

    private void NoteBursts() {

        var last = _lastBurst;

        foreach (var burst in _session.Simulation.Bursts) {

            if (burst.Time <= _lastBurst || burst.Body != _body.Index) {

                continue;

            }

            last = Math.Max(last, burst.Time);

            var density = _body.AtmosphereModel?.Sample(Math.Max(burst.Position.Length() - _body.Radius, 0)).Density ?? 0;

            _waves.Add(new Wave {

                Sound = _explosion,
                Time = burst.Time,
                Position = burst.Position,
                Level = _explosion.Level + Acoustics.Decibels(burst.Radius / Fireball) + Acoustics.Thinness(density),
                Size = burst.Radius,

            });

        }

        _lastBurst = last;

    }

    private void NoteFlashes() {

        if (Weather is not { } weather || weather.Body != _body) {

            return;

        }

        var last = _lastFlash;

        foreach (var flash in weather.Flashes) {

            var time = flash.Time - weather.Offset;

            if (time <= _lastFlash || time > _time || flash.Knots.Length == 0) {

                continue;

            }

            last = Math.Max(last, time);

            var nearest = flash.Knots[0].Position;

            foreach (var knot in flash.Knots) {

                nearest = (knot.Position - _ear).LengthSquared() < (nearest - _ear).LengthSquared() ? knot.Position : nearest;

            }

            var sound = (nearest - _ear).Length() > ThunderFar ? _farThunder : _thunder;

            _waves.Add(new Wave { Sound = sound, Time = time, Position = nearest, Level = sound.Level, Size = 50 });

        }

        _lastFlash = last;

    }

}
