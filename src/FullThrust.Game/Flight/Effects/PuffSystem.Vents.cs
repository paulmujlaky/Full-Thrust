using Brutal.Numerics;
using FullThrust.Core.Flight;

namespace FullThrust.Game.Flight.Effects;

// Cold vapour off a pad's lines while they feed a vehicle, until their arm lets go.
public sealed partial class PuffSystem {

    private const double VentRate = 11;

    // Metres from the pad beyond which it is too small to see.
    private const double VentSight = 9000;

    private void VentLines(double deltaTime, double time, double3 camera) {

        foreach (var vessel in _simulation.Vessels) {

            if (vessel.Situation != VesselSituation.Held || _simulation.PadAt(vessel.AnchorBody, vessel.AnchorPosition) is not { } pad) {

                continue;

            }

            if ((_bodies.BodyFixedToWorld(pad.Body, pad.Center, time).Position - camera).Length() > VentSight) {

                continue;

            }

            foreach (var vent in pad.Data.Vents) {

                if (vent.Channel is not null && pad.Value(vent.Channel) > 0) {

                    continue;

                }

                var size = Math.Sqrt(vent.Rate);

                for (var n = Births(VentRate * vent.Rate * deltaTime); n > 0 && _dustCount < DustCapacity; n--) {

                    var drift = Stray() * 1.4;

                    Add(new Puff {

                        Body = pad.Body,
                        Position = pad.FromPad(LaunchPad.Vector(vent.Position) + drift * (_random.NextDouble() * deltaTime)),
                        Velocity = pad.Frame * drift,
                        Heading = pad.Frame * double3.NormalizeOrZero(drift),
                        Floor = pad.Center.Length(),
                        Seed = (float)_random.NextDouble(),

                        Radius = (float)(Range(0.4, 0.8) * size),
                        Growth = (float)(Range(0.9, 1.7) * size),
                        Drag = 0.7f,
                        Weight = 0.06f,
                        Life = (float)(Range(2.5, 5) * size),
                        Opacity = (float)Range(0.18, 0.29),
                        Albedo = Steam,

                    });

                }

            }

        }

    }

}
