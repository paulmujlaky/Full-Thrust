using Brutal.Numerics;
using FullThrust.Core.Audio;
using FullThrust.Core.Flight;
using FullThrust.Core.Simulation;
using FullThrust.Core.Vehicles;

namespace FullThrust.Game.Audio;

// Engines, the air that rushes past hulls, and the shock waves off them.
public sealed partial class AudioSystem {

    // Share of its thrust from which an engine counts as lit.
    private const double LitLevel = 0.05;

    // Times faster than life up to which a flight can be heard.
    private const double Audible = 10;

    // Engines from which many of them make one roar.
    private const int Cluster = 5;

    // Seconds between two starts, stops or booms of one stage that are heard as two.
    private const double StartGap = 1.5;
    private const double BoomGap = 3;

    // Seconds the sound skips ahead by, at least, as a shock wave comes in, and how fast its source then went.
    private const double BoomSkip = 0.25;
    private const double BoomMach = 0.97;

    // Seconds from the wave off a winged craft's nose to the one off its tail (PUB), which the ear tells apart.
    private const double BoomTwice = 0.5;

    // Metres past which a boom is a rumble.
    private const double BoomFar = 6000;

    // What is left of a shock wave for whoever crosses it along with the vessel.
    private const double RiddenBoom = -22;

    // Pascals of airstream at which it starts to roar, and at which it does nothing else.
    private const double RoarStart = 3000;
    private const double RoarFull = 25_000;

    // Metres of flame that the sound of one engine comes from; that of more is wider.
    private const double FlameSize = 12;

    // How far to either side of a flame its two halves are heard, for its size over its distance, at least and at most.
    private const double Narrow = 0.05;
    private const double Wide = 1.2;

    // Decibels that each of two halves lies under the whole.
    private const double Halved = -3;

    // An engine's recording twice over: the deep in the middle, and the rest from either side at another second of it.
    private static readonly (int Band, int Side)[] Parts = [(0, 0), (1, -1), (2, -1), (1, 1), (2, 1)];

    private sealed record Layer(EngineLayerData Data, Loop[] Loops);

    // One stage, wherever it goes: its sound goes on arriving from where it was, whatever vessel it was part of.
    private sealed class Emitter {

        public required int Spawn;
        public required int Stage;
        public required EngineSoundData? Sounds;
        public required Layer[] Layers;
        public required Loop Light;
        public required Loop Heavy;

        public readonly SoundTrail Trail = new();

        public Vessel? Vessel;
        public double Length;
        public double Since;

        public int Lit;
        public double Changed = double.NegativeInfinity;

        // When what was heard last had left it, or NaN if nothing was.
        public double Heard = double.NaN;
        public double Mach;
        public double Boomed = double.NegativeInfinity;

        // The second wave, when it is due.
        public double Again = double.PositiveInfinity;
        public Arrival Tail;

    }

    private readonly List<Emitter> _emitters = [];

    private void ClearVessels() {

        foreach (var emitter in _emitters) {

            Drop(emitter);

        }

        _emitters.Clear();

    }

    private void Drop(Emitter emitter) {

        foreach (var loop in emitter.Layers.SelectMany(l => l.Loops)) {

            _mixer.Drop(loop);

        }

        _mixer.Drop(emitter.Light);
        _mixer.Drop(emitter.Heavy);

    }

    private void UpdateVessels() {

        // On rails nothing burns, and much faster than life nothing can be made out.
        if (_warp.Mode == TimeWarpMode.Rails || _warp.Rate > Audible) {

            ClearVessels();

            return;

        }

        foreach (var emitter in _emitters) {

            emitter.Vessel = null;

        }

        foreach (var vessel in _session.Simulation.Vessels) {

            if (vessel.Environment.Body != _body.Index) {

                continue;

            }

            for (var s = 0; s < vessel.Stages.Length; s++) {

                if (vessel.Stages[s]) {

                    Emit(vessel, s);

                }

            }

        }

        for (var i = _emitters.Count - 1; i >= 0; i--) {

            var emitter = _emitters[i];

            if (emitter.Vessel is null && _time - emitter.Trail.Latest.Time > SoundTrail.Longest) {

                Drop(emitter);
                _emitters.RemoveAt(i);

                continue;

            }

            Hear(emitter);

        }

    }

    private Emitter Find(Vessel vessel, int stage) {

        foreach (var emitter in _emitters) {

            if (emitter.Spawn == vessel.Spawn && emitter.Stage == stage) {

                return emitter;

            }

        }

        var data = vessel.Vehicle.Stages[stage];
        var sounds = data.Engines is [var first, ..] ? _library!.Bank.Engine(vessel.Vehicle.Engines[first].Engine.Data) : null;

        var made = new Emitter {

            Spawn = vessel.Spawn,
            Stage = stage,
            Sounds = sounds,
            Layers = sounds is null ? [] : [.. sounds.Layers.Select(MakeLayer)],
            Light = _mixer.Loop(_library!.Sound("air-light").Clips.FirstOrDefault()),
            Heavy = _mixer.Loop(_library!.Sound("air-heavy").Clips.FirstOrDefault()),
            Length = data.Top - data.Base,
            Since = _time,
            Lit = -1,

        };

        _emitters.Add(made);

        return made;

    }

    private Layer MakeLayer(EngineLayerData data) {

        Clip Of(int band) => _library!.Clip(data.FileOf(ExhaustTone.Names[band]));

        return new Layer(data, [.. _mixer.Chord(Of(0), Of(1), Of(2)), .. _mixer.Chord(Of(1), Of(2))]);

    }

    // Notes down what a stage is up to.
    private void Emit(Vessel vessel, int stage) {

        var emitter = Find(vessel, stage);
        var data = vessel.Vehicle.Stages[stage];
        var environment = vessel.Environment;

        var thrust = 0.0;
        var speed = 0.0;
        var power = 0.0;
        var width = 0.0;
        var lit = 0;

        foreach (var e in data.Engines) {

            ref readonly var engine = ref vessel.Engines[e];

            if (engine.Level < LitLevel) {

                continue;

            }

            thrust += engine.Thrust;
            speed += engine.Thrust * vessel.Vehicle.Engines[e].Engine.Data.IspVacuum * EngineDefinition.StandardGravity;
            power += engine.Level * engine.Throttle;
            width += vessel.Vehicle.Engines[e].Engine.Data.ExitDiameter;
            lit++;

        }

        var thinness = Acoustics.Thinness(environment.Air.Density);
        var engines = thrust > 0 ? Acoustics.Exhaust(thrust, speed / thrust) + thinness : Acoustics.Silence;

        // The whole stack parts the air at its lowest stage, or at one that hangs on its side: with its end, or with all of its length.
        var along = Math.Abs(double3.Dot(vessel.Rotation * double3.UnitY, double3.NormalizeOrZero(environment.AirVelocity)));
        var area = Math.PI * data.Radius * data.Radius * along + 2 * data.Radius * emitter.Length * Math.Sqrt(Math.Max(1 - along * along, 0));
        var air = stage == vessel.LowestStage || vessel.Aside(stage) ? Acoustics.Airstream(environment.DynamicPressure, area) : Acoustics.Silence;

        var toBody = doubleQuat.Conjugate(_turn);

        emitter.Vessel = vessel;
        emitter.Trail.Add(new Emission {

            Time = _time,
            Position = ToBody(vessel.Position + vessel.Rotation * data.Origin),
            Velocity = toBody * environment.AirVelocity,
            Exhaust = toBody * (vessel.Rotation * -double3.UnitY),
            Engines = engines,
            Air = air,
            Power = lit > 0 ? power / lit : 0,
            Lit = lit,
            Tone = lit > 0 ? ExhaustTone.Peak(speed / thrust, width / lit, lit, environment.Air.Pressure) : emitter.Trail.Empty ? 0 : emitter.Trail.Latest.Tone,
            Mach = environment.Mach,
            Density = environment.Air.Density,
            Pressure = environment.Air.Pressure,

        });

        if (emitter.Sounds is { } sounds) {

            Switch(emitter, sounds, vessel, data, lit, thinness);

        }

        emitter.Lit = lit;

    }

    // The bangs of engines that start and stop.
    private void Switch(Emitter emitter, EngineSoundData sounds, Vessel vessel, StageDefinition stage, int lit, double thinness) {

        if (emitter.Lit < 0 || emitter.Lit == lit || _time - emitter.Changed < StartGap) {

            return;

        }

        var full = 0.0;
        var speed = 0.0;
        var coming = 0;

        foreach (var e in stage.Engines) {

            var starts = vessel.Engines[e].Phase is EnginePhase.Starting or EnginePhase.Running;

            if (starts == lit > emitter.Lit) {

                full += vessel.Vehicle.Engines[e].Engine.Data.ThrustVacuum;
                speed = vessel.Vehicle.Engines[e].Engine.Data.IspVacuum * EngineDefinition.StandardGravity;
                coming++;

            }

        }

        // Some engines of many that go out are not heard over the rest.
        if (full <= 0 || lit < emitter.Lit && lit > 0) {

            return;

        }

        var name = lit < emitter.Lit ? sounds.Stop : coming >= Cluster ? sounds.ClusterStart : sounds.Start;
        var sound = _library!.Sound(name);

        emitter.Changed = _time;
        Send(sound, sound.Level + Acoustics.Exhaust(full, speed) + thinness, vessel.Position + vessel.Rotation * stage.Origin, FlameSize, vessel);

    }

    private void Hear(Emitter emitter) {

        if (_time >= emitter.Again) {

            emitter.Again = double.PositiveInfinity;
            _mixer.Shoot(_library!.Sound("boom"), emitter.Tail);

        }

        if (_air.IsVacuum || emitter.Trail.Empty) {

            return;

        }

        var trail = emitter.Trail;
        var ridden = emitter.Vessel is not null && emitter.Vessel == _ridden;
        var pitch = 1.0;

        Emission heard;
        double3 way;

        if (ridden) {

            // The air goes along with the vessel, as far as this ear is concerned.
            way = trail.Latest.Position - _ear;
            heard = trail.At(_time - way.Length() / _air.SpeedOfSound);
            CrossSound(emitter, trail.Latest, way);

        } else {

            if (!trail.Hear(_ear, _time, _air.SpeedOfSound, out heard)) {

                emitter.Heard = double.NaN;

                return;

            }

            way = heard.Position - _ear;
            Boom(emitter, heard, way);

            var line = double3.NormalizeOrZero(way);

            pitch = Acoustics.Doppler(-double3.Dot(heard.Velocity, line), -double3.Dot(EarVelocity(), line), _air.SpeedOfSound);

        }

        if (pitch <= 0) {

            return;

        }

        Roar(emitter, heard, way, pitch);
        Rush(emitter, heard, way, pitch);

    }

    private double3 EarVelocity() => _ridden is { } vessel ? doubleQuat.Conjugate(_turn) * vessel.Environment.AirVelocity : double3.Zero;

    private void Roar(Emitter emitter, in Emission heard, double3 way, double pitch) {

        if (heard.Engines <= 0 || heard.Tone <= 0) {

            return;

        }

        var distance = way.Length();
        var total = 0.0;

        foreach (var layer in emitter.Layers) {

            total += Math.Pow(layer.Data.Share(heard.Lit, distance), 2);

        }

        if (total <= 0) {

            return;

        }

        var toEar = double3.Dot(heard.Exhaust, way) / -Math.Max(distance, 1e-3);
        var size = FlameSize * Math.Sqrt(Math.Max(heard.Lit, 1));
        var level = heard.Engines + Acoustics.Directivity(toEar) + Acoustics.Spread(distance, size) + Acoustics.Thinness(_air.Density);

        // Engines deepen as they are throttled down, and climb as they start.
        pitch *= 0.85 + 0.15 * Math.Sqrt(Math.Clamp(heard.Power, 0, 1));

        var straight = way / Math.Max(distance, 1e-3);
        var aside = double3.NormalizeOrZero(double3.Cross(straight, _ear)) * Math.Clamp(size / Math.Max(distance, 1), Narrow, Wide);

        foreach (var (data, loops) in emitter.Layers) {

            var share = data.Share(heard.Lit, distance);

            if (share <= 0) {

                continue;

            }

            // What air there was between it and the microphone has done its work on the recording already.
            var further = distance - data.From;
            var bent = Math.Clamp(Math.Pow(heard.Tone / data.Tone, 0.2), 0.8, 1.25);

            for (var p = 0; p < Parts.Length; p++) {

                var (band, side) = Parts[p];

                loops[p].Play(new Arrival {

                    Level = level + Acoustics.Decibels(share / Math.Sqrt(total)) + (side == 0 ? 0 : Halved)
                        + ExhaustTone.Shift(band, heard.Tone, data.Tone) + ExhaustTone.Travel(further, _toning[band]) + ExhaustTone.Rarefied(band, Acoustics.Thinness(heard.Density)),

                    Way = ToWorldWay(straight + aside * side),
                    Pitch = pitch * bent,
                    Treble = Dulled(Math.Max(further, 0)),

                });

            }

        }

    }

    private void Rush(Emitter emitter, in Emission heard, double3 way, double pitch) {

        if (heard.Air <= 0) {

            return;

        }

        var distance = way.Length();
        var pressure = 0.5 * heard.Density * heard.Velocity.LengthSquared();
        var roar = Math.Clamp((pressure - RoarStart) / (RoarFull - RoarStart), 0, 1);

        var arrival = new Arrival {

            Level = heard.Air + Carried(distance, emitter.Length / 3) + Acoustics.Decibels(Math.Cos(roar * Math.PI / 2)),
            Way = ToWorldWay(way),
            Pitch = pitch * (0.85 + 0.2 * Math.Min(heard.Mach, 2)),
            Treble = Dulled(distance),
            Width = emitter.Length / Math.Max(distance, 1),

        };

        emitter.Light.Play(arrival);

        arrival.Level = heard.Air + Carried(distance, emitter.Length / 3) + Acoustics.Decibels(Math.Sin(roar * Math.PI / 2));
        emitter.Heavy.Play(arrival);

    }

    // Sound piles up ahead of what outruns it, and comes in all at once: until then nothing newer has been heard.
    private void Boom(Emitter emitter, in Emission heard, double3 way) {

        var skipped = double.IsNaN(emitter.Heard) ? _time - emitter.Since > BoomGap : heard.Time - emitter.Heard > BoomSkip + _seconds * 4;

        emitter.Heard = heard.Time;

        if (skipped && heard.Mach > BoomMach && _time - emitter.Boomed > BoomGap) {

            Bang(emitter, heard, way, 0);

        }

    }

    private void CrossSound(Emitter emitter, in Emission now, double3 way) {

        var crossed = emitter.Mach > 0 && emitter.Mach < 1 != now.Mach < 1;

        emitter.Mach = now.Mach;
        emitter.Heard = double.NaN;

        if (crossed && emitter.Vessel!.LowestStage == emitter.Stage && _time - emitter.Boomed > BoomGap) {

            Bang(emitter, now, way, RiddenBoom);

        }

    }

    private void Bang(Emitter emitter, in Emission from, double3 way, double less) {

        var distance = way.Length();
        var level = Acoustics.Boom(from.Mach, emitter.Length, distance, from.Pressure, _air.Pressure) + less;

        var winged = emitter.Vessel is { Winged: true };
        var arrival = new Arrival {

            Level = level,
            Way = ToWorldWay(way),
            Treble = Math.Max(Dulled(distance / 3), 0.05) * (less < 0 ? 0.3 : 1),
            Width = 0.5,

        };

        emitter.Boomed = _time;

        // One recording has both.
        if (winged && _library!.Sound("boom-shuttle") is { Clips.Length: > 0 } both) {

            _mixer.Shoot(both, arrival);
            return;

        }

        _mixer.Shoot(_library!.Sound(winged || distance <= BoomFar ? "boom" : "boom-far"), arrival);
        (emitter.Again, emitter.Tail) = winged ? (_time + BoomTwice, arrival) : (double.PositiveInfinity, arrival);

    }

}
