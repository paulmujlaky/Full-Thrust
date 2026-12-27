using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Vehicles;

namespace FullThrust.Game.Flight.Effects;

// Rubber that burns off a tyre while it is dragged up to speed.
public sealed partial class PuffSystem {

    // Metres a second a tread slips from which it smokes, and puffs a second for every one of them.
    private const double SmokingSlip = 12;
    private const double RubberRate = 1.6;

    private static readonly float3 Rubber = new(0.62f, 0.63f, 0.66f);

    private void BurnTyres(double deltaTime) {

        foreach (var vessel in _simulation.Vessels) {

            if (vessel.WheelsDown == 0) {

                continue;

            }

            var over = vessel.Environment.AirVelocity + vessel.Environment.Wind;
            var speed = over.Length();

            for (var p = 0; p < vessel.Wheels.Length; p++) {

                var slip = speed - vessel.Wheels[p].Speed;

                if (vessel.Wheels[p].Load <= 0 || slip < SmokingSlip || vessel.Vehicle.Parts[p].Data.Wheel is not { } wheel) {

                    continue;

                }

                var body = _bodies[vessel.Environment.Body];
                var toBody = doubleQuat.Conjugate(body.RotationAt(_simulation.Time));
                var pose = vessel.PartPoses[p];
                var foot = vessel.Rotation * (pose.Position + pose.Rotation * VehicleDefinition.Vector(wheel.Point, "wheel point") - vessel.Mass.CenterOfMass);
                var up = double3.NormalizeOrZero(-vessel.Environment.Gravity);
                var place = _bodies.WorldToBodyFixed(body.Index, vessel.CenterOfMass + foot, _simulation.Time);

                for (var n = Births(slip * RubberRate * deltaTime); n > 0; n--) {

                    Add(new Puff {

                        Body = body.Index,
                        Floor = place.Length(),
                        Position = place + toBody * (over * (-_random.NextDouble() * deltaTime) + up * 0.3) + Stray() * 0.4,
                        Velocity = toBody * (over * Range(0.1, 0.35) + up * Range(0.5, 2.5)) + Stray() * 1.5,
                        Heading = toBody * up,
                        Radius = (float)Range(0.4, 0.9),
                        Growth = (float)Range(1.2, 2.6),
                        Drag = 1.3f,
                        Weight = -0.05f,
                        Life = (float)Range(1.6, 3.4),
                        Opacity = (float)Range(0.35, 0.6),
                        Albedo = Rubber,
                        Seed = (float)_random.NextDouble(),

                    });

                }

            }

        }

    }

}
