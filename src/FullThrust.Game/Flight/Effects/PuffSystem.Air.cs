using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;

namespace FullThrust.Game.Flight.Effects;

// What the day's own air makes of cold tanks: how much mist, and how the wind of flight draws it out.
public sealed partial class PuffSystem {

    // Kilograms of vapour in a cubic metre of the wettest air.
    private const double WettestAir = 0.018;

    // Metres a second at which mist is drawn out to twice its width, and how far it ever is.
    private const double DrawingSpeed = 6;
    private const double LongestStretch = 9;

    public AirColumn Air { get; set; }

    // 0 to 1 of what ice on a tank can wring out of the air round a vessel.
    private double Moisture(Vessel vessel) {

        var environment = vessel.Environment;

        if (environment.Air.IsVacuum) {

            return 0;

        }

        var celsius = Air.TemperatureAt(environment.Altitude, environment.Air.Temperature - AirPhysics.Freezing);

        return Math.Clamp(AirPhysics.VaporDensity(celsius, Air.HumidityAt(environment.Altitude)) / WettestAir, 0, 1);

    }

    // Still, it hangs in soft clumps; in the airstream it is torn thin before it leaves the wall.
    private Puff Mist(Vessel vessel, in Puff puff) {

        var rush = Math.Clamp(vessel.Environment.AirSpeed / 45, 0, 1);

        return puff with {

            Radius = (float)(Range(0.6, 1.3) * (1 - 0.45 * rush)),
            Growth = (float)(Range(0.7, 1.5) * (1 - 0.5 * rush)),
            Drag = (float)(0.55 + 2.2 * rush),
            Weight = 0.13f,
            Life = (float)(Range(2.2, 4.6) * (1 - 0.55 * rush)),
            Opacity = (float)(Range(0.10, 0.20) * (1 - 0.35 * rush)),
            Albedo = Steam,

        };

    }

    private static float4 Drawn(in Puff puff) {

        var speed = puff.Velocity.Length();

        if (puff.Solid || speed < 0.5) {

            return default;

        }

        return new float4(SpaceMath.ToFloat(puff.Velocity / speed), (float)Math.Min(speed / DrawingSpeed, LongestStretch));

    }

}
