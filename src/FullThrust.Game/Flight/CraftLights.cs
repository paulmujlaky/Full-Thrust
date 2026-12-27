using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Simulation;
using FullThrust.Core.Space;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Flight;

// Lamps that craft carry for the dark: a spotlight by the collar for docking, and a beacon on a capsule under its parachutes.
public sealed class CraftLights(FlightSimulation simulation, CelestialSystem bodies, FloatingOrigin origin, PointLights lights) {

    // Metres between the collars from which the spotlights are on, their candela and the cosine of half their beam.
    private const double Near = 150;
    private const float Spot = 9_000;
    private const float Beam = 0.82f;

    // Metres it stands off its collar's side, clear of the hull.
    private const double Aside = 0.9;

    // Candela of a beacon, metres it stands over the capsule, seconds from flash to flash, and what is left of it in between.
    private const float Beacon = 500;
    private const double Over = 1.2;
    private const double Beat = 2;
    private const float Rest = 0.35f;

    // Sine of the sun's height under which a beacon is lit.
    private const double Dusk = -0.03;

    private static readonly float3 Lamp = new(1.0f, 0.93f, 0.82f);

    public void Update(double time) {

        if (simulation.Focus is not { } vessel) {

            return;

        }

        if (DockSight.Of(vessel, simulation.Vessels) is { } sight && sight.Range < Near) {

            Shine(vessel);
            Shine(sight.Mate);

        }

        if (vessel.Canopies.Length > 0 && (Parachutes.Hanging(vessel) || vessel.Fate == VesselFate.Splashed)) {

            Flash(vessel, time);

        }

    }

    private void Shine(Vessel vessel) {

        if (FlightSimulation.Collar(vessel) < 0) {

            return;

        }

        var nose = vessel.Rotation * double3.UnitY;
        var place = vessel.Position + vessel.Rotation * (FlightSimulation.CollarPoint(vessel) + new double3(Aside, 0, 0));

        lights.Add(origin.ToLocal(place), 0.3f, Lamp * Spot, new float4(SpaceMath.ToFloat(nose), Beam), shadowless: true);

    }

    private void Flash(Vessel vessel, double time) {

        var up = double3.Normalize(vessel.CenterOfMass - bodies.StateAt(vessel.Environment.Body, time).Position);

        if (double3.Dot(up, bodies.Sun.DirectionAt(time)) > Dusk) {

            return;

        }

        var beat = (float)Math.Pow(0.5 + 0.5 * Math.Cos(time % Beat / Beat * Math.Tau), 6);
        var top = vessel.Vehicle.Stages[Math.Max(vessel.HighestStage, 0)].Top;

        lights.Add(origin.ToLocal(vessel.Position + vessel.Rotation * new double3(0, top + Over, 0)), 0.3f, Lamp * (Beacon * (Rest + (1 - Rest) * beat)), shadowless: true);

    }

}
