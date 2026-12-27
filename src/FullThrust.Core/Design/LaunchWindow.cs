using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Core.Orbits;
using FullThrust.Core.Simulation;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// When to lift off for the Moon.
public static class LaunchWindow {

    // How long it looks ahead, and how finely, in seconds.
    private const double Ahead = 370 * 86_400;
    private const double Look = 900;

    // Seconds from liftoff to the parking orbit.
    private const double Climb = 700;

    // Seconds from liftoff at which the way it then flies settles the plane, the pad having turned on until then.
    public const double Steer = 230;

    // Degrees the sun has to stand over the pad, and between which it has to stand over the landing site on its way up.
    private const double Day = 8;
    private const double Lowest = 5;
    private const double Highest = 20;

    // Degrees the landing site may turn out of the orbit's plane until liftoff from there.
    private const double Astray = 0.4;

    // Radians round the planet a burn for the Moon lies short of being opposite to it, and metres up.
    private const double Short = 0.15;
    private const double Low = 185_000;

    // Degrees of a wrong sun over the landing site that are as bad as one over the pad.
    private const double Glare = 0.2;

    // Metres between the ends of a first orbit from which it matters where its low point is, radians past the pad that lies, and degrees from straight across the planet from the Moon that still do.
    private const double Stretched = 300_000;
    private const double LowPoint = -0.37;
    private const double Across = 12;

    // Degrees a landing site turns out of the plane of the orbit that brings a craft over it, by the end of its stay.
    private static double Drift(CelestialSystem system, CelestialBody moon, double3 normal, double arrive, double way, double3 place, double down, double stay) {

        var planet = system.Root;
        var there = system.RelativeState(moon, arrive);
        var level = double3.Normalize(there.Position - normal * double3.Dot(there.Position, normal));
        var from = doubleQuat.CreateFromAxisAngle(normal, Math.PI + Short) * level * (planet.Radius + Low);

        if (Lambert.Solve(from, level * there.Position.Length(), way, planet.GravitationalParameter, normal) is not { } flown) {

            return 90;

        }

        var plane = double3.Normalize(double3.Cross(flown.Arrive - there.Velocity, moon.RotationAt(down) * place));

        return Math.Abs(Math.Asin(double3.Dot(plane, moon.RotationAt(down + stay) * place))) * 180 / Math.PI;

    }

    // The first time from UT 0 on that puts the parking orbit through where the Moon will be, with the sun where it is wanted, or the closest there is to that; null without a Moon or a pad.
    public static double? Find(CelestialSystem system, MissionDesign mission, SiteChoice site) {

        var planet = system.Root;

        if (planet.Terrain?.Sites.FirstOrDefault(s => s.Name == site.Site) is not { Name: not null } pad || planet.Children.Count == 0 || mission.Steps.FindIndex(s => s.Do == "moon") is not (>= 0 and var leaving)) {

            return null;

        }

        var moon = planet.Children[0];
        var travel = Climb + Until(planet, mission, leaving);
        var stretched = mission.Steps.Take(leaving).LastOrDefault(s => s.Do is "reach" or "change") is { } first && Math.Abs(first.Apogee - first.Perigee) > Stretched;
        var landing = mission.Steps.Find(s => s.Do == "land");
        var place = landing is null ? double3.Zero : CelestialSystem.BodyFixedPoint(moon, landing.Latitude * Math.PI / 180, landing.Longitude * Math.PI / 180, 0) / moon.Radius;

        // How far the Moon will be out of the plane of an orbit begun at a time.
        double Off(double time) => double3.Dot(Plane(planet, planet.RotationAt(time + Steer) * pad.Direction, mission.Inclination), double3.Normalize(system.RelativeState(moon, time + travel).Position));

        double Wrong(double time) {

            var wrong = Math.Max(Day - Sun(system, planet.RotationAt(time) * pad.Direction, time), 0);

            if (stretched) {

                var up = planet.RotationAt(time) * pad.Direction;
                var low = doubleQuat.CreateFromAxisAngle(Plane(planet, planet.RotationAt(time + Steer) * pad.Direction, mission.Inclination), LowPoint) * up;
                var away = -double3.Normalize(system.RelativeState(moon, time + travel).Position);

                wrong += Math.Max(Math.Acos(Math.Clamp(double3.Dot(low, away), -1, 1)) * 180 / Math.PI - Across, 0);

            }

            if (landing is null) {

                return wrong;

            }

            var down = time + travel + MissionCompiler.UntilLanding * 3600;
            var sun = Sun(system, moon.RotationAt(down) * place, down);
            var rising = Sun(system, moon.RotationAt(down + 3600) * place, down + 3600) > sun;

            wrong += Math.Max(Drift(system, moon, Plane(planet, planet.RotationAt(time) * pad.Direction, mission.Inclination), time + travel, mission.Steps[leaving].Hours * 3600, place, down, landing.Hours * 3600) - Astray, 0);

            return wrong + (rising ? Math.Max(Math.Max(Lowest - sun, sun - Highest), 0) : 180) * Glare;

        }

        var best = (double?)null;
        var least = double.PositiveInfinity;
        var last = Off(0);

        for (var t = Look; t < Ahead; t += Look) {

            var off = Off(t);

            if (last > 0 != off > 0) {

                var time = Crossing(Off, t - Look, t, last);
                var wrong = Wrong(time);

                if (wrong <= 0) {

                    return time;

                }

                if (wrong < least) {

                    (best, least) = (time, wrong);

                }

            }

            last = off;

        }

        return best;

    }

    // Seconds to lift off later so that a parking orbit flown once, with this normal, reached at this time, holds the Moon as well as it can.
    public static double Later(CelestialSystem system, MissionDesign mission, double3 normal, double time) {

        const double Most = 3_600;

        var planet = system.Root;
        var axis = double3.Normalize(planet.AngularVelocity);
        var travel = Until(planet, mission, mission.Steps.FindIndex(s => s.Do == "moon"));

        double Off(double later) => double3.Dot(doubleQuat.CreateFromAxisAngle(axis, planet.AngularVelocity.Length() * later) * normal, double3.Normalize(system.RelativeState(planet.Children[0], time + later + travel).Position));

        var (low, high) = (Off(-Most), Off(Most));

        return low > 0 == high > 0 ? 0 : Crossing(Off, -Most, Most, low);

    }

    // The same by the burn itself: the liftoff after which it needs no push out of the orbit's plane.
    public static double Later(CelestialSystem system, PhaseData leaving, StateVector orbit, double time, Push push) {

        const double Most = 1_800;
        const double Step = 200;

        var planet = system.Root;
        var axis = double3.Normalize(planet.AngularVelocity);

        double? Aside(double later) {

            var turn = doubleQuat.CreateFromAxisAngle(axis, planet.AngularVelocity.Length() * later);
            var moved = new StateVector(turn * orbit.Position, turn * orbit.Velocity);

            return ToMoonProgram.Way(system, leaving, moved, time + later, push, ToMoonProgram.Arrival(leaving, time + later), null, out _)?.Speed.Y;

        }

        var (last, before) = (0.0, (double?)null);

        for (var later = -Most; later <= Most; later += Step) {

            var now = Aside(later);

            if (before is { } low && now is { } high && low > 0 != high > 0) {

                return Math.Round(last + (later - last) * low / (low - high));

            }

            (last, before) = (later, now);

        }

        return 0;

    }

    // Seconds from the parking orbit to the Moon, going by what the mission does in between.
    private static double Until(CelestialBody planet, MissionDesign mission, int leaving) {

        var seconds = (mission.Steps[leaving].Hours * 60 + mission.Steps[leaving].Minutes) * 60;
        var (low, high) = (0.0, 0.0);

        foreach (var step in mission.Steps.Take(leaving)) {

            if (step.Do == "coast") {

                seconds += step.Minutes * 60;

            }

            if (step.Do == "high") {

                seconds += step.Hours * 3600 + step.Minutes * 60;

            }

            // On average half a round goes by before one end of the orbit comes up.
            if (step.Do == "change" && step.At != "now") {

                seconds += Math.PI * Math.Sqrt(Math.Pow(planet.Radius + (low + high) / 2, 3) / planet.GravitationalParameter);

            }

            if (step.Do is "reach" or "change") {

                (low, high) = (step.Perigee, step.Apogee);

            }

        }

        return seconds;

    }

    // The normal of an orbit that leans so many degrees and goes north-east from a place; due east if it cannot lean so little.
    public static double3 Plane(CelestialBody planet, double3 up, double inclination) {

        var axis = double3.Normalize(planet.AngularVelocity);
        var east = double3.Normalize(double3.Cross(axis, up));
        var north = double3.Cross(up, east);
        var latitude = Math.Asin(Math.Clamp(double3.Dot(axis, up), -1, 1));
        var sine = Math.Min(Math.Cos(inclination * Math.PI / 180) / Math.Cos(latitude), 1);

        return double3.Normalize(double3.Cross(up, east * sine + north * Math.Sqrt(1 - sine * sine)));

    }

    // Degrees the sun stands over a place.
    private static double Sun(CelestialSystem system, double3 up, double time) => Math.Asin(Math.Clamp(double3.Dot(up, system.Sun.DirectionAt(time)), -1, 1)) * 180 / Math.PI;

    private static double Crossing(Func<double, double> off, double from, double to, double first) {

        while (to - from > 1) {

            var middle = (from + to) / 2;

            if (off(middle) > 0 == first > 0) {

                from = middle;

            } else {

                to = middle;

            }

        }

        return Math.Round((from + to) / 2);

    }

}
