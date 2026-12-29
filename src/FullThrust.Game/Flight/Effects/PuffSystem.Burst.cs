using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Game.Flight.Exhaust;

namespace FullThrust.Game.Flight.Effects;

// What flies out of a burst: glowing shrapnel, burning lumps of solid propellant, and drops of molten engine.
public sealed partial class PuffSystem {

    private const int MostShrapnel = 220;

    // Lumps a motor's case throws out as it bursts.
    private const int Lumps = 130;

    // Drops a second out of an engine that burns itself up.
    private const double DropRate = 55;

    private static readonly float3 Soot = new(0.16f, 0.14f, 0.13f);

    private void Burst(double time) {

        foreach (var blast in _simulation.Blasts) {

            if (time - blast.Time < LongestStep) {

                Throw(blast, time);
                Sweep(blast);

            }

        }

        _simulation.Blasts.Clear();

    }

    // The blast blows away whatever hung in the air there.
    private void Sweep(in Blast blast) {

        if (blast.Mass <= 0) {

            return;

        }

        for (var i = 0; i < _count; i++) {

            ref var puff = ref _puffs[i];

            if (puff.Vessel is null && !puff.Solid && puff.Body == blast.Body && (puff.Position - blast.Position).Length() < blast.Radius * 2) {

                puff.Age = puff.Life;

            }

        }

    }

    private void Throw(in Blast blast, double time) {

        var up = double3.Normalize(blast.Position);
        var floor = blast.Position.Length() - blast.Height;
        var solid = blast.Kind == BlastKind.Solid;

        // The bigger it is the more it throws, and the farther.
        var count = blast.Kind switch {

            BlastKind.Solid => Lumps,
            BlastKind.Engine => 70,
            BlastKind.Charge => 40,
            _ => (int)Math.Min(40 + blast.Radius * 1.6, MostShrapnel),

        };

        var speed = blast.Kind switch {

            BlastKind.Solid => 75,
            BlastKind.Engine => 60,
            BlastKind.Charge => 120,
            _ => 25 + Math.Sqrt(blast.Radius) * 9,

        };

        var hot = blast.Mass > 0 || blast.Kind is BlastKind.Engine or BlastKind.Charge;

        for (var i = 0; i < count; i++) {

            var way = double3.Normalize(Stray() + up * 0.35);
            var size = blast.Kind is BlastKind.Engine or BlastKind.Charge ? Range(0.05, 0.16) : Range(0.07, 0.12 + Math.Min(blast.Radius * 0.003, 0.4));

            Add(new Puff {

                Body = blast.Body,
                Floor = floor,
                Heading = way,
                Position = blast.Position + way * (blast.Radius * 0.2 * _random.NextDouble()),
                Velocity = blast.Velocity * Range(0.75, 1) + way * (speed * Range(0.25, 1.35)),
                Radius = (float)(solid ? Range(0.3, 1.1) : size),
                Drag = (float)(solid ? Range(0.02, 0.08) : Range(0.08, 0.45)),
                Weight = 1,
                Life = (float)(solid ? Range(6, 13) : Range(1.5, 6)),
                Opacity = 1,
                Seed = (float)_random.NextDouble(),
                Albedo = Soot,

                // Propellant goes on burning as it falls; metal cools.
                Heat = (float)(!hot ? 0 : solid ? Range(4, 9) : Range(0.8, 4)),
                Slow = solid,
                Solid = true,

            });

        }

    }

    // An engine that burns through its own wall throws bits of it down its exhaust.
    private void ShedEngines(double deltaTime) {

        foreach (var vessel in _simulation.Vessels) {

            for (var e = 0; e < vessel.Engines.Length; e++) {

                ref readonly var engine = ref vessel.Engines[e];

                if (engine.Copper <= 0 || engine.Level <= 0) {

                    continue;

                }

                var (exit, axis) = ExhaustSystem.BellOf(vessel, e);

                for (var n = Births(DropRate * (0.25 + engine.Copper) * deltaTime); n > 0; n--) {

                    Add(new Puff {

                        Vessel = vessel,
                        Position = exit - vessel.CenterOfMass,
                        Velocity = axis * Range(60, 170) + Stray() * Range(3, 24),
                        Radius = (float)Range(0.05, 0.17),
                        Drag = (float)Range(1.5, 8),
                        Weight = 1,
                        Life = (float)Range(0.5, 1.6),
                        Opacity = 1,
                        Seed = (float)_random.NextDouble(),
                        Albedo = Cinder,
                        Heat = (float)Range(1, 3.5),
                        Solid = true,

                    });

                }

            }

        }

    }

    // Dust or spray where a piece comes down.
    private void Land(double deltaTime, double time) {

        foreach (var wreck in _simulation.Wrecks) {

            if (wreck.Struck <= 4 || time - wreck.StruckAt > deltaTime || time < wreck.StruckAt || !_bodies[wreck.Body].HasAtmosphere || Cloud?.Holds(wreck.Body, wreck.Position) == true) {

                continue;

            }

            var up = double3.Normalize(wreck.Position);
            var power = Math.Clamp(wreck.Struck / 60, 0.15, 1) * Math.Sqrt(wreck.Size);

            for (var i = 0; i < 6 + 5 * power && _dustCount < DustCapacity; i++) {

                var stray = Stray();
                var way = double3.Normalize(stray - up * double3.Dot(stray, up) + up * (wreck.Afloat ? 1.6 : 0.5));

                Add(new Puff {

                    Body = wreck.Body,
                    Floor = wreck.Position.Length() - 1,
                    Heading = way,
                    Position = wreck.Position + way * wreck.Size * 0.4,
                    Velocity = way * (Range(4, 13) * power),
                    Radius = (float)(wreck.Size * Range(0.25, 0.5)),
                    Growth = (float)(Range(1, 2.4) * power),
                    Drag = (float)Range(0.9, 1.6),
                    Weight = wreck.Afloat ? 0.8f : 0.03f,
                    Life = (float)(wreck.Afloat ? Range(1.6, 3) : Range(3, 7)),
                    Opacity = wreck.Afloat ? 0.7f : 0.45f,
                    Seed = (float)_random.NextDouble(),
                    Albedo = wreck.Afloat ? Steam : Dust * 0.8f,

                });

            }

        }

    }

}
