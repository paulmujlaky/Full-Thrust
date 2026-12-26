using Brutal.Numerics;

namespace FullThrust.Core.Flight.Guidance;

// Falls blunt end first until its parachutes hold it, and softens the last metre with the thrusters under it. The plan's steps throw the parachutes out.
public sealed class ParachuteProgram : GuideProgram {

    // Metres per second it touches down at, and metres to spare for that.
    private const double Soft = 0.9;
    private const double Early = 0.1;

    // Seconds between looks at where the fall ends, and the air's pressure from which it can be turned into the flow.
    private const double Interval = 0.5;
    private const double Bite = 20;

    // Share of its weight the canopies still carry while it brakes.
    private const double Carried = 0.5;

    public override bool Update(GuideContext context, ref GuideState state) {

        var vessel = context.Vessel;
        var environment = vessel.Environment;
        var sink = -double3.Dot(context.AirVelocity, context.Up);

        Fall(context, ref state);

        state.Throttle = 0;
        state.Engines = 0;
        state.HasAttitude = !Parachutes.Hanging(vessel);
        state.Loose = environment.DynamicPressure < Bite;
        state.Attitude = GuideMath.Attitude(sink > 0 && environment.DynamicPressure > Bite ? -context.AirVelocity / environment.AirSpeed : context.Up, vessel.Rotation * double3.UnitX);

        var sole = environment.GroundAltitude + double3.Dot(vessel.Rotation * new double3(0, vessel.Sole - vessel.Mass.CenterOfMass.Y, 0), context.Up);
        var brake = Thrusters.Brake(vessel) / context.Mass - context.Gravity * (1 - Carried);

        vessel.Braking = brake > 0 && sink > Soft && !state.HasAttitude && (vessel.Braking || sole < (sink * sink - Soft * Soft) / (2 * brake) + Early);

        return false;

    }

    // Where it comes down, and when the next step of the plan is due.
    private static void Fall(GuideContext context, ref GuideState state) {

        state.ImpactAge += context.DeltaTime;

        if (state.HasImpact && state.ImpactAge < Interval && !context.First) {

            return;

        }

        var steps = context.Phase.Steps;
        var next = state.Step < steps.Count && steps[state.Step].When is { Of: "height" } when ? when.Value : 0;
        var ground = context.Vessel.Environment.Altitude - context.Vessel.Environment.GroundAltitude;

        state.Shape = FallPredictor.EndFirst(context.Vessel);

        var fall = FallPredictor.Run(context.Body, context.Position, context.Velocity, context.Time, ground + next, state.Shape);

        state.Impact = fall.Point;
        state.ImpactTime = fall.Time;
        state.ImpactAge = 0;
        state.HasImpact = true;
        state.EventTime = fall.Time;

    }

}
