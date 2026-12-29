using Brutal.Numerics;
using FullThrust.Core.Audio;
using FullThrust.Core.Flight;

namespace FullThrust.Game.Audio;

// Things that go wrong: what bursts and what goes up after it, metal that gives way and lands, and fires.
public sealed partial class AudioSystem {

    // Metres of fireball that the bank's explosions are for, and of burst engines, and of fire.
    private const double Fireball = 20;
    private const double Burster = 6;
    private const double Blaze = 10;

    // Metres past which an explosion rolls.
    private const double ExplosionFar = 1800;

    // Seconds in which what is left goes on popping off.
    private const double Cooking = 55;

    // Most pieces heard to land in one frame.
    private const int MostLandings = 5;

    private readonly Random _chance = new(7);

    private (Sound Near, Sound Far, Sound After, Sound Burst, Sound Tear, Sound Debris, Sound Fire) _ruin;

    private Loop _blaze = null!;

    private double _lastStruck;

    private void MakeFailures(SoundLibrary library) {

        _ruin = (library.Sound("explosion"), library.Sound("explosion-far"), library.Sound("blast"), library.Sound("burst"), library.Sound("tear"), library.Sound("debris"), library.Sound("blaze"));
        _blaze = Hold(_ruin.Fire);

    }

    private double Thinness(double3 position) => Acoustics.Thinness(_body.AtmosphereModel?.Sample(Math.Max(position.Length() - _body.Radius, 0)).Density ?? 0);

    private void NoteBursts() {

        var last = _lastBurst;

        foreach (var blast in _session.Simulation.Blasts) {

            if (blast.Time <= _lastBurst || blast.Body != _body.Index) {

                continue;

            }

            last = Math.Max(last, blast.Time);

            var thin = Thinness(blast.Position);

            if (blast.Mass <= 0 || blast.Kind is BlastKind.Engine or BlastKind.Charge) {

                Ring(_ruin.Burst, blast, 0, Acoustics.Decibels(blast.Radius / Burster) * 0.5 + thin);

                if (blast.Kind == BlastKind.Rupture) {

                    Ring(_ruin.Tear, blast, 0, thin);

                }

                continue;

            }

            var far = (blast.Position - _ear).Length() > ExplosionFar;

            Ring(far ? _ruin.Far : _ruin.Near, blast, 0, Acoustics.Decibels(blast.Radius / Fireball) + thin);
            Ring(_ruin.Tear, blast, 0, thin);

            if (blast.Height > blast.Radius || blast.Radius < Fireball * 0.6) {

                continue;

            }

            // Bottles, tanks and lines go one by one in the fire.
            for (var i = _chance.Next(4, 10); i > 0; i--) {

                Ring(_ruin.After, blast, blast.Seconds + Cooking * Math.Pow(_chance.NextDouble(), 1.6), -14 * _chance.NextDouble() + thin);

            }

        }

        _lastBurst = last;

    }

    private void Ring(Sound sound, in Blast blast, double after, double louder) => _waves.Add(new Wave { Sound = sound, Time = blast.Time + after, Position = blast.Position, Level = sound.Level + louder, Size = blast.Radius });

    private void NoteWrecks() {

        var last = _lastStruck;
        var heard = 0;

        foreach (var wreck in _session.Simulation.Wrecks) {

            if (wreck.Struck <= 3 || wreck.StruckAt <= _lastStruck || wreck.Body != _body.Index) {

                continue;

            }

            last = Math.Max(last, wreck.StruckAt);

            if (heard++ >= MostLandings) {

                continue;

            }

            var sound = wreck.Afloat ? _splash : _ruin.Debris;

            _waves.Add(new Wave { Sound = sound, Time = wreck.StruckAt, Position = wreck.Position, Level = sound.Level + Acoustics.Decibels(wreck.Struck / 30) + Acoustics.Decibels(wreck.Size / 2) * 0.5, Size = wreck.Size });

        }

        _lastStruck = last;

    }

    // One roar, from whichever fire is loudest here.
    private void UpdateFires() {

        var simulation = _session.Simulation;
        var (loudest, place, wide) = (0.0, double3.Zero, 0.0);

        foreach (var scar in simulation.Scars) {

            Weigh(scar.Body, scar.Position, scar.Radius * 0.6 * scar.Fire(_time));

        }

        foreach (var wreck in simulation.Wrecks) {

            Weigh(wreck.Body, wreck.Position, wreck.Size * wreck.Fire);

        }

        foreach (var vessel in simulation.Vessels) {

            for (var s = 0; s < vessel.Fires.Length; s++) {

                if (vessel.Stages[s] && vessel.Fires[s].Heat > 0) {

                    Weigh(vessel.Environment.Body, ToBody(vessel.CenterOfMass), vessel.Vehicle.Stages[s].Radius * 2 * vessel.Fires[s].Heat);

                }

            }

        }

        if (loudest > 0) {

            _blaze.Play(From(_ruin.Fire.Level + Acoustics.Decibels(wide / Blaze) + Thinness(place), place, wide));

        }

        void Weigh(int body, double3 position, double size) {

            var heard = body == _body.Index ? size / Math.Max((position - _ear).Length(), size) : 0;

            if (heard > loudest) {

                (loudest, place, wide) = (heard, position, size);

            }

        }

    }

}
