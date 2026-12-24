using Brutal.Numerics;
using FullThrust.Core.Flight;

namespace FullThrust.Game.Flight.Effects;

// The fireball and smoke of a vehicle breaking up.
public sealed partial class PuffSystem {

    private const int FirePuffs = 170;
    private const int SmokePuffs = 130;
    private const int Splinters = 90;

    private static readonly float3 Soot = new(0.16f, 0.14f, 0.13f);

    private void Burst(double time) {

        foreach (var burst in _simulation.Bursts) {

            if (time - burst.Time < LongestStep) {

                Explode(burst, time);

            }

        }

        _simulation.Bursts.Clear();

    }

    private void Explode(in Burst burst, double time) {

        var body = _bodies[burst.Body];
        var carried = doubleQuat.Conjugate(body.RotationAt(time)) * burst.Velocity;
        var ground = body.Radius + body.GroundHeight(burst.Position);
        var size = burst.Radius;

        for (var i = 0; i < FirePuffs + SmokePuffs + Splinters; i++) {

            var way = double3.Normalize(new double3(Range(-1, 1), Range(-1, 1), Range(-1, 1)) + double3.Normalize(burst.Position) * 0.25);
            var reach = Math.Cbrt(_random.NextDouble());

            var puff = new Puff {

                Body = burst.Body,
                Floor = ground,
                Heading = way,
                Seed = (float)_random.NextDouble(),

            };

            if (i < FirePuffs) {

                puff.Position = burst.Position + way * (size * 0.35 * reach);
                puff.Velocity = carried * 0.55 + way * (size * Range(0.5, 1.5) * reach);
                puff.Radius = (float)(size * Range(0.10, 0.22));
                puff.Growth = (float)(size * Range(0.10, 0.22));
                puff.Drag = 1.5f;
                puff.Weight = -0.45f;
                puff.Life = (float)Range(5, 10);
                puff.Opacity = 0.9f;
                puff.Albedo = Soot * (float)Range(0.8, 1.6);
                puff.Heat = (float)Range(1.5, 5);

            } else if (i < FirePuffs + SmokePuffs) {

                puff.Position = burst.Position + way * (size * 0.6 * reach);
                puff.Velocity = carried * Range(0.2, 0.6) + way * (size * Range(0.3, 0.9));
                puff.Radius = (float)(size * Range(0.14, 0.30));
                puff.Growth = (float)(size * Range(0.06, 0.16));
                puff.Drag = 0.9f;
                puff.Weight = -0.14f;
                puff.Life = (float)Range(14, 26);
                puff.Opacity = 0.7f;
                puff.Albedo = Soot * (float)Range(1.2, 3);

            } else {

                puff.Position = burst.Position + way * (size * 0.2 * reach);
                puff.Velocity = carried * Range(0.7, 1) + way * (size * Range(1.2, 4));
                puff.Radius = (float)Range(0.25, 1.1);
                puff.Drag = 0.12f;
                puff.Weight = 1;
                puff.Life = (float)Range(6, 12);
                puff.Opacity = 1;
                puff.Albedo = Soot * 2;
                puff.Heat = (float)Range(0, 3);
                puff.Solid = true;

            }

            Add(puff);

        }

    }

}
