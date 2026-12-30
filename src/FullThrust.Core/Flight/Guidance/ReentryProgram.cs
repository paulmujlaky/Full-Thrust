using Brutal.Numerics;

namespace FullThrust.Core.Flight.Guidance;

// A capsule's way back into the air: blunt end first and a little askew, which lifts it, and rolled so that the lift takes it to where it is to come down.
public sealed class ReentryProgram : GuideProgram {

    // Degrees it is askew by its own weight, and those of bank it starts out with, unless the phase says otherwise.
    private const double Askew = 18;
    private const double Middle = 62;

    // Gravities it is not to pull if banking less can help it, and degrees a second that the bank asked for changes.
    private const double MostLoad = 7;
    private const double Rate = 4;

    // Pascals from which the air turns it, and radians its way may point past the mark before it rolls over to the other side.
    private const double Bite = 5;
    private const double Band = 0.02;

    // Seconds before the air at which it begins to turn for it.
    private const double Early = 60;

    // Metres a second under which it only falls.
    private const double Slow = 900;

    public override bool Update(GuideContext context, ref GuideState state) {

        var phase = context.Phase;
        var environment = context.Vessel.Environment;
        var askew = phase.Get("askew", Askew) * Math.PI / 180;
        var along = context.AirVelocity / Math.Max(environment.AirSpeed, 1);
        var lift = double3.NormalizeOrZero(context.Up - along * double3.Dot(context.Up, along));
        var side = double3.Cross(along, lift);

        state.Throttle = 0;
        state.Engines = 0;
        state.HasAttitude = !Parachutes.Hanging(context.Vessel);

        if (context.First) {

            state.Bank = phase.Get("bank", Middle);
            state.BankSign = 1;
            state.ImpactAge = 0;

        }

        state.ImpactAge -= context.DeltaTime;

        if (state.ImpactAge <= 0 && double3.Dot(context.Position, context.Velocity) < 0) {

            Look(context, ref state, askew, along);
            state.ImpactAge = environment.DynamicPressure > Bite ? 1 : 20;

        }

        // Still on its way up, only the air stops it.
        state.Until = double3.Dot(context.Position, context.Velocity) >= 0 ? double.PositiveInfinity : state.EventTime - Early;

        if (environment.AirSpeed < Slow && environment.DynamicPressure > Bite) {

            state.Attitude = GuideMath.Attitude(-along, context.Vessel.Rotation * double3.UnitX);

            return false;

        }

        var lean = state.Bank * Math.PI / 180 * state.BankSign;
        var pull = lift * Math.Cos(lean) + side * Math.Sin(lean);

        state.Attitude = GuideMath.Attitude(pull * Math.Sin(askew) - along * Math.Cos(askew), pull * Math.Cos(askew) + along * Math.Sin(askew));

        return false;

    }

    // The capsule as it will be once it is alone, blunt end first and askew.
    public static FallShape Shape(Vessel vessel, double askew) {

        var alone = vessel;

        if (vessel.LowestStage != vessel.HighestStage) {

            alone = vessel.Copy();

            for (var s = 0; s < vessel.HighestStage; s++) {

                alone.Stages[s] = false;

            }

            for (var p = 0; p < alone.Parts.Length; p++) {

                var part = vessel.Vehicle.Parts[p];

                alone.Parts[p] &= part.Stage == vessel.HighestStage && part.Data.Body is null;

            }

            alone.UpdateMass();

        }

        var shape = FallPredictor.At(alone, Math.PI - askew);

        shape.LiftArea = Math.Abs(shape.LiftArea);

        return shape;

    }

    private static void Look(GuideContext context, ref GuideState state, double askew, double3 along) {

        const double Probe = 5;

        var shape = Shape(context.Vessel, askew);
        var below = context.Vessel.Environment.Altitude - context.Vessel.Environment.GroundAltitude;
        var normal = double3.Normalize(double3.Cross(context.Position, context.Velocity));

        FallResult Fall(double bank) {

            var flown = shape;

            // To and fro from one side to the other only what points up counts for the length of it.
            flown.LiftArea *= Math.Cos(bank * Math.PI / 180);

            return FallPredictor.Run(context.Body, context.Position, context.Velocity, context.Time, below + 7_000, flown);

        }

        var fall = Fall(state.Bank);

        if (state.Mark == double3.Zero) {

            state.Mark = fall.Point;

        }

        var mark = state.Mark;

        double Long(in FallResult fall) {

            var turn = context.Body.RotationAt(fall.Time);

            return EntryProgram.Split(context.Body, double3.Normalize(turn * fall.Point), double3.Normalize(turn * mark), normal).X;

        }

        var now = Long(fall);
        var slope = (Long(Fall(state.Bank + Probe)) - now) / Probe;

        state.Impact = fall.Point;
        state.ImpactTime = fall.Time;
        state.HasImpact = true;
        state.EventTime = fall.AirTime > context.Time ? fall.AirTime : fall.Time;
        state.Shape = shape;
        state.MissAlong = now;

        // Heavier loads than the crew should bear come before the mark.
        var change = fall.PeakLoad > context.Phase.Get("mostLoad", MostLoad) * Vehicles.EngineDefinition.StandardGravity ? -Rate : Math.Abs(slope) > 1 ? Math.Clamp(-now / slope, -Rate, Rate) : 0;

        if (context.Vessel.Environment.DynamicPressure > Bite) {

            state.Bank = Math.Clamp(state.Bank + change, 0, 150);

        }

        var site = context.Body.RotationAt(state.ImpactTime) * state.Mark - context.Position;
        var level = GuideMath.Horizontal(along, context.Up);
        var way = GuideMath.Horizontal(site, context.Up);
        var right = double3.Cross(along, context.Up);
        var off = Math.Atan2(double3.Dot(way, right), double3.Dot(way, level));

        state.MissAcross = off * way.Length();

        if (off * state.BankSign < -Band) {

            state.BankSign = -state.BankSign;

        }

    }

}
