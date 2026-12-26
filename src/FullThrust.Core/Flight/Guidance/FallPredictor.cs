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

    // An entry burn still to come: below a height, or sooner if it takes longer than that to be done over another, it brakes at a rate until it is down to a speed, burning mass at its exhaust's speed.
    public double BrakeAltitude;
    public double BrakeFloor;
    public double BrakeSpeed;
    public double BrakeRate;
    public double BrakeExhaust;

    // A landing burn at the end that keeps to this, pushing straight back along the fall; null leaves it out.
    public LandingProfile? Landing;

    // The same burn whether or not the fall takes it in: only its start is worked out.
    public LandingProfile? Burn;

    // Radians the lift leans from straight up, positive to the right of the path.
    public double Bank;

    // Whether the entry burn has to be under way, at an altitude, a speed and a rate of descent.
    public readonly bool Brakes(double altitude, double speed, double sink) => sink > 0 && altitude < Math.Max(BrakeAltitude, BrakeFloor + sink * Math.Max(speed - BrakeSpeed, 0) / BrakeRate * StillSinking);

    // Of the descent it starts with, what is left on average while it burns.
    private const double StillSinking = 0.9;

}

// `AirTime` is when it first meets the air, `BurnTime` when its landing burn is due or 0, `Points` how many of the path asked for were filled in.
public readonly record struct FallResult(double3 Point, double Time, double Speed, double PeakLoad, bool Landed, double AirTime, double BurnTime, int Points);

// Steps a point mass down through the air to where it meets a height.
public static class FallPredictor {

    private const int MaxSteps = 2500;

    // Metres under which a landing burn is looked for, and the speed it ends at.
    private const double LandingBelow = 8_000;
    private const double Touch = 3;

    // Room for the longest path, and radians round the body one is followed for.
    public const int PathPoints = MaxSteps + 1;
    public const double PathArc = Math.PI / 3;

    // `position` and `velocity` are from the body's middle along the world's axes; the point returned and the path, if one is wanted, are fixed to the body.
    public static FallResult Run(CelestialBody body, double3 position, double3 velocity, double time, double endAltitude, in FallShape shape, Span<double3> path = default) {

        var end = body.Radius + endAltitude;
        var mu = body.GravitationalParameter;
        var spin = body.AngularVelocity;
        var ceiling = body.AtmosphereModel?.Height ?? 0;
        var mass = shape.Mass;
        var braking = shape.BrakeRate > 0;
        var slowing = false;
        var peak = 0.0;
        var airTime = position.Length() - body.Radius < ceiling ? time : double.PositiveInfinity;
        var burnTime = 0.0;
        var last = position;
        var lastRadius = position.Length();
        var lastStep = 0.0;

        var start = double3.Normalize(position);
        var lastArc = 0.0;
        var points = 0;

        for (var i = 0; i < MaxSteps; i++) {

            var radius = position.Length();
            var altitude = radius - body.Radius;

            if (radius <= end && double3.Dot(position, velocity) < 0) {

                // Back along the last step to where it crossed.
                var share = Math.Clamp((lastRadius - end) / Math.Max(lastRadius - radius, 1e-6), 0, 1);
                var landed = double3.Lerp(last, position, share);

                // The body turns hundreds of metres in a step, so the moment matters as much as the place.
                time -= lastStep * (1 - share);

                var point = Fixed(body, landed, time);

                if (!path.IsEmpty) {

                    path[points++] = point;

                }

                return new FallResult(point, time, velocity.Length(), peak, true, airTime, burnTime, points);

            }

            if (!path.IsEmpty) {

                var arc = Math.Acos(Math.Clamp(double3.Dot(position, start) / radius, -1, 1));

                if (arc > PathArc) {

                    var share = (PathArc - lastArc) / (arc - lastArc);
                    var point = Fixed(body, double3.Lerp(last, position, share), time - lastStep * (1 - share));

                    path[points++] = point;

                    return new FallResult(point, time, velocity.Length(), peak, false, airTime, burnTime, points);

                }

                path[points++] = Fixed(body, position, time);
                lastArc = arc;

            }

            var step = altitude > ceiling + 20_000 ? 20 : altitude > 100_000 ? 4 : altitude > 60_000 ? 1 : shape.Landing is not null && altitude < LandingBelow ? 0.2 : 0.5;
            var middle = position + velocity * (step * 0.5);
            var middleRadius = middle.Length();
            var acceleration = middle * (-mu / (middleRadius * middleRadius * middleRadius));

            if (altitude < ceiling) {

                airTime = Math.Min(airTime, time);

                var air = body.SampleAtmosphere(middleRadius - body.Radius);
                var flow = velocity - double3.Cross(spin, middle);
                var speed = flow.Length();
                var push = 0.5 * air.Density * speed * speed / mass;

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

            if (braking && double3.Dot(position, velocity) < 0 && (slowing || shape.Brakes(altitude, (velocity - double3.Cross(spin, middle)).Length(), -double3.Dot(position, velocity) / radius))) {

                var flow = velocity - double3.Cross(spin, middle);
                var speed = flow.Length();

                slowing = true;
                var change = Math.Min(shape.BrakeRate * step, Math.Max(speed - shape.BrakeSpeed, 0));

                acceleration -= flow * (change / (step * Math.Max(speed, 1)));
                mass *= Math.Exp(-change / shape.BrakeExhaust);
                braking = change >= shape.BrakeRate * step;

            }

            if (shape.Landing is { } landing && altitude < LandingBelow) {

                var flow = velocity - double3.Cross(spin, middle);
                var speed = flow.Length();

                var above = Math.Max(radius - end, 0);

                if (speed > Math.Max(landing.Speed(above), Touch)) {

                    var weight = middle * (-mu / (middleRadius * middleRadius * middleRadius));

                    acceleration = weight - flow / speed * (landing.Brake(above, speed) + double3.Dot(weight, flow) / speed);

                }

            }

            if (burnTime == 0 && shape.Burn is { } burn && altitude < LandingBelow && (velocity - double3.Cross(spin, position)).Length() > burn.Speed(Math.Max(radius - end, 0))) {

                burnTime = time;

            }

            last = position;
            lastRadius = radius;
            lastStep = step;
            velocity += acceleration * step;
            position = last + (velocity - acceleration * (step * 0.5)) * step;
            time += step;

        }

        return new FallResult(Fixed(body, position, time), time, velocity.Length(), peak, false, airTime, burnTime, points);

    }

    private static double3 Fixed(CelestialBody body, double3 position, double time) => doubleQuat.Conjugate(body.RotationAt(time)) * position;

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

        var fins = Parachutes.DragArea(vessel);

        for (var p = 0; p < vessel.Parts.Length; p++) {

            fins += vessel.Parts[p] && vessel.Vehicle.Parts[p].Data.Surface is { } surface ? surface.Area * surface.Drag : 0;

        }

        return new FallShape { DragArea = Math.PI * radius * radius, FinArea = fins, EndFirst = true, Mass = vessel.Mass.Mass };

    }

}
