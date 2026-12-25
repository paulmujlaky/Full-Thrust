using Brutal.Numerics;
using FullThrust.Core.Bodies;

namespace FullThrust.Core.Flight.Guidance;

// How the air holds a falling vessel back and up, for predicting where it comes down.
public struct FallShape {

    // Drag and lift areas in m^2, as fixed by the angle to the flow it is flown at.
    public double DragArea;
    public double LiftArea;

    // Falls end first instead, with drag that follows the Mach number, and more from fins that does not.
    public bool EndFirst;

    public double FinArea;

    // Below this speed it falls flat instead: no lift, and this much drag.
    public double FlatSpeed;
    public double FlatArea;

    public double Mass;

    // Radians the lift leans from straight up, positive to the right of the path.
    public double Bank;

}

// `AirTime` is when it first meets the air.
public readonly record struct FallResult(double3 Point, double Time, double Speed, double PeakLoad, bool Landed, double AirTime);

// Steps a point mass down through the air to where it meets a height.
public static class FallPredictor {

    private const int MaxSteps = 2500;

    // `position` and `velocity` are from the body's middle along the world's axes; the point returned is fixed to the body.
    public static FallResult Run(CelestialBody body, double3 position, double3 velocity, double time, double endAltitude, in FallShape shape) {

        var end = body.Radius + endAltitude;
        var mu = body.GravitationalParameter;
        var spin = body.AngularVelocity;
        var ceiling = body.AtmosphereModel?.Height ?? 0;
        var peak = 0.0;
        var airTime = position.Length() - body.Radius < ceiling ? time : double.PositiveInfinity;
        var last = position;
        var lastRadius = position.Length();
        var lastStep = 0.0;

        for (var i = 0; i < MaxSteps; i++) {

            var radius = position.Length();
            var altitude = radius - body.Radius;

            if (radius <= end && double3.Dot(position, velocity) < 0) {

                // Back along the last step to where it crossed.
                var share = Math.Clamp((lastRadius - end) / Math.Max(lastRadius - radius, 1e-6), 0, 1);
                var landed = double3.Lerp(last, position, share);

                // The body turns hundreds of metres in a step, so the moment matters as much as the place.
                time -= lastStep * (1 - share);

                return new FallResult(doubleQuat.Conjugate(body.RotationAt(time)) * landed, time, velocity.Length(), peak, true, airTime);

            }

            var step = altitude > ceiling + 20_000 ? 20 : altitude > 100_000 ? 4 : altitude > 60_000 ? 1 : 0.5;
            var middle = position + velocity * (step * 0.5);
            var middleRadius = middle.Length();
            var acceleration = middle * (-mu / (middleRadius * middleRadius * middleRadius));

            if (altitude < ceiling) {

                airTime = Math.Min(airTime, time);

                var air = body.SampleAtmosphere(middleRadius - body.Radius);
                var flow = velocity - double3.Cross(spin, middle);
                var speed = flow.Length();
                var push = 0.5 * air.Density * speed * speed / shape.Mass;

                if (shape.EndFirst) {

                    var drag = push * (shape.DragArea * FlightDynamics.AxialDrag(air.SpeedOfSound > 0 ? speed / air.SpeedOfSound : 0, 0) + shape.FinArea);

                    acceleration -= flow * (drag / ((1 + drag * step / Math.Max(speed, 1)) * Math.Max(speed, 1e-3)));

                } else if (speed < shape.FlatSpeed) {

                    acceleration -= flow * (push * shape.FlatArea / ((1 + push * shape.FlatArea * step / Math.Max(speed, 1)) * Math.Max(speed, 1e-3)));

                } else if (push * shape.DragArea > 1e-6) {

                    var along = flow / speed;
                    var up = middle / middleRadius;
                    var lift = double3.NormalizeOrZero(up - along * double3.Dot(up, along));
                    var side = double3.Cross(along, lift);

                    // Steps of half a second blow up in a steep fall unless drag is taken implicitly.
                    var drag = push * shape.DragArea;

                    acceleration += (lift * Math.Cos(shape.Bank) + side * Math.Sin(shape.Bank)) * (push * shape.LiftArea) - along * (drag / (1 + drag * step / speed));
                    peak = Math.Max(peak, push * Math.Sqrt(shape.DragArea * shape.DragArea + shape.LiftArea * shape.LiftArea));

                }

            }

            last = position;
            lastRadius = radius;
            lastStep = step;
            velocity += acceleration * step;
            position = last + (velocity - acceleration * (step * 0.5)) * step;
            time += step;

        }

        return new FallResult(doubleQuat.Conjugate(body.RotationAt(time)) * position, time, velocity.Length(), peak, false, airTime);

    }

    // The air's hold on the vessel as it is now, at an angle between its nose and the flow, belly first.
    public static FallShape At(Vessel vessel, double angle) {

        const double Speed = 1000;

        var local = new double3(Math.Sin(angle), Math.Cos(angle), 0) * Speed;
        var force = FlightDynamics.AirForce(vessel, local, 1, 5) / (0.5 * Speed * Speed);
        var along = local / Speed;
        var drag = -double3.Dot(force, along);
        var lift = force + along * drag;

        // Lift counts as positive when it pushes away from the belly.
        return new FallShape { DragArea = drag, LiftArea = lift.Length() * Math.Sign(-lift.X), Mass = vessel.Mass.Mass };

    }

    public static FallShape EndFirst(Vessel vessel) {

        var radius = vessel.Vehicle.Stages[Math.Max(vessel.LowestStage, 0)].Radius;

        var fins = 0.0;

        for (var p = 0; p < vessel.Parts.Length; p++) {

            fins += vessel.Parts[p] && vessel.Vehicle.Parts[p].Data.Surface is { } surface ? surface.Area * surface.Drag : 0;

        }

        return new FallShape { DragArea = Math.PI * radius * radius, FinArea = fins, EndFirst = true, Mass = vessel.Mass.Mass };

    }

}
