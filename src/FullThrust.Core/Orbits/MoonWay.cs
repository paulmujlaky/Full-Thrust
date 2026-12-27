using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Simulation;

namespace FullThrust.Core.Orbits;

// How a craft comes to a body: where and when it is closest, seen from it, and the way it came in from far off with how wide of the middle it would have passed.
public readonly record struct Arrival(StateVector Seen, double Time, double Radius, double3 From, double3 Wide, double Fast);

// Ways to the Moon and back.
public static class MoonWay {

    private const double Day = 86_400;

    // Metres from the Moon that count as having got there at all.
    private const double Near = 1.6e8;

    // Metres and seconds of miss that are as good as none.
    private const double Fine = 300;
    private const double Prompt = 5;

    // How a state gets to the Moon if left alone; null if it does not.
    public static Arrival? Arrive(CelestialSystem system, CelestialBody moon, in StateVector state, double time, double most = 9 * Day) {

        if (SpacePath.Closest(system, moon, state, time, most, Near) is not { } closest) {

            return null;

        }

        var seen = SpacePath.From(system, moon, closest.State, closest.Time);
        var mu = moon.GravitationalParameter;
        var radius = seen.Position.Length();
        var speed = seen.Velocity.Length();
        var energy = speed * speed - 2 * mu / radius;

        if (energy <= 0) {

            return null;

        }

        var fast = Math.Sqrt(energy);
        var normal = double3.Normalize(double3.Cross(seen.Position, seen.Velocity));
        var out_ = seen.Position / radius;
        var along = double3.Cross(normal, out_);
        var eccentricity = 1 + radius * energy / mu;

        // The way in leans back from the closest point by the angle whose cosine is one over the eccentricity.
        var cosine = 1 / eccentricity;
        var from = double3.Normalize(out_ * cosine + along * Math.Sqrt(1 - cosine * cosine));
        var wide = double3.Cross(from, normal) * (radius * Math.Sqrt(1 + 2 * mu / (radius * energy)));

        return new Arrival(seen, closest.Time, radius, from, wide, fast);

    }

    // How wide of the middle to come in so as to pass closest at a radius, in the plane that also holds a place seen from the Moon, against its turn or with it.
    public static double3 Aim(CelestialBody moon, in Arrival arrival, double radius, double3 over, bool against) {

        var normal = double3.Normalize(double3.Cross(arrival.From, over));

        if (double3.Dot(normal, moon.AngularVelocity) > 0 == against) {

            normal = -normal;

        }

        return double3.Cross(arrival.From, normal) * (radius * Math.Sqrt(1 + 2 * moon.GravitationalParameter / (radius * arrival.Fast * arrival.Fast)));

    }

    // Finds the burn after which a craft passes the Moon at a radius and a time, in the plane that holds `over`. With `slide` the moment it lights is free and the push outwards is not.
    public static Burn? Reach(CelestialSystem system, CelestialBody moon, CelestialBody about, StateVector state, double time, Push push, Burn guess, double radius, double arrive, double3 over, bool slide) {

        double[]? Miss(double[] at) {

            var burn = slide ? new Burn(guess.Start + at[0], new double3(at[1], at[2], 0)) : new Burn(guess.Start, new double3(at[1], at[2], at[0]));

            if (burn.Start < time) {

                return null;

            }

            var (after, end) = burn.Fly(system, about, state, time, push);

            if (Arrive(system, moon, after, end) is not { } arrival) {

                return null;

            }

            var off = arrival.Wide - Aim(moon, arrival, radius, over, true);
            var (one, two) = Across(arrival.From);

            return [double3.Dot(off, one) / Fine, double3.Dot(off, two) / Fine, (arrival.Time - arrive) / Prompt];

        }

        var found = Root.Find(Miss, [slide ? 0 : guess.Speed.Z, guess.Speed.X, guess.Speed.Y], [slide ? 0.5 : 0.02, 0.02, 0.02], [slide ? 60 : 50, 25, 50]);

        return found is null ? null : slide ? new Burn(guess.Start + found[0], new double3(found[1], found[2], 0)) : new Burn(guess.Start, new double3(found[1], found[2], found[0]));

    }

    // Out of a low orbit: the place on it, within a time, from which the way to where the Moon will be asks the least speed. The burn is spread evenly about that place.
    public static Burn? Leave(CelestialSystem system, CelestialBody moon, CelestialBody about, in StateVector state, double time, double within, in Push push, double arrive) {

        var best = (Burn?)null;
        var least = double.PositiveInfinity;
        var target = system.StateAt(moon.Index, arrive).Position - system.StateAt(about.Index, arrive).Position;

        for (var t = time; t < time + within; t += 10) {

            var seen = SpacePath.From(system, about, SpacePath.Advance(system, state, time, t), t);

            // In the plane it is in, as the last bit out of it would swing a way half round to one side.
            var normal = double3.Normalize(double3.Cross(seen.Position, seen.Velocity));
            var level = double3.Normalize(target - normal * double3.Dot(target, normal)) * target.Length();

            if (Lambert.Solve(seen.Position, level, arrive - t, about.GravitationalParameter, normal) is not { } way) {

                continue;

            }

            var speed = way.Leave - seen.Velocity;

            if (speed.Length() < least) {

                least = speed.Length();
                best = new Burn(t - push.Seconds(least) * 0.52, Burn.Turned(seen, speed));

            }

        }

        return best is { } burn && burn.Start > time ? burn with { Speed = new double3(burn.Speed.Length(), 0, 0) } : best;

    }

    // What a way home needs: how it leaves the Moon's neighbourhood seen from there, the normal of its plane and where in the sky it would pass closest to the planet.
    private static (double3 Fast, double3 Normal, double3 Closest)? Homeward(CelestialSystem system, CelestialBody moon, double leave, double arrive, double radius) {

        var planet = moon.Parent!;
        var mu = planet.GravitationalParameter;
        var place = system.RelativeState(moon, leave);
        var far = place.Position.Length();
        var way = place.Position / far;

        double Seconds(double energy, out double eccentricity) {

            var spin = 2 * radius * radius * (energy + mu / radius);

            eccentricity = Math.Sqrt(Math.Max(1 + 2 * energy * spin / (mu * mu), 0));

            var axis = -mu / (2 * energy);

            if (energy < 0) {

                var angle = Math.Acos(Math.Clamp((1 - far / axis) / eccentricity, -1, 1));

                return Math.Sqrt(axis * axis * axis / mu) * (angle - eccentricity * Math.Sin(angle));

            }

            var stretch = Math.Acosh(Math.Max((1 - far / axis) / eccentricity, 1));

            return Math.Sqrt(-axis * axis * axis / mu) * (eccentricity * Math.Sinh(stretch) - stretch);

        }

        // From one that only just reaches out there to one that comes in as fast as anything would.
        var low = -mu / (far + radius) * 0.99999;
        var high = 2.0e6;
        var wanted = arrive - leave;

        if (wanted > Seconds(low, out _) || wanted < Seconds(high, out _)) {

            return null;

        }

        for (var i = 0; i < 80; i++) {

            var middle = (low + high) / 2;

            if (Math.Abs(middle) < 1e-3) {

                middle = 1e-3;

            }

            if (Seconds(middle, out _) > wanted) {

                low = middle;

            } else {

                high = middle;

            }

        }

        Seconds(low, out var round);

        var turning = Math.Sqrt(2 * radius * radius * (low + mu / radius));
        var across = turning / far;
        var inward = -Math.Sqrt(Math.Max(2 * (low + mu / far) - across * across, 0));
        var pole = double3.Normalize(planet.AngularVelocity);
        var normal = double3.Normalize(pole - way * double3.Dot(pole, way));
        var past = Math.Acos(Math.Clamp((turning * turning / mu / far - 1) / round, -1, 1));

        return (way * inward + double3.Cross(normal, way) * across - place.Velocity, normal, doubleQuat.CreateFromAxisAngle(normal, past) * way);

    }

    // The time, about so many hours after leaving, at which a way home passes closest to the planet over a longitude, in radians.
    public static double Return(CelestialSystem system, CelestialBody moon, double leave, double hours, double radius, double longitude) {

        const double Look = 13 * 3600;
        const double Step = 300;

        var planet = moon.Parent!;
        var middle = leave + hours * 3600;
        var (best, least) = (middle, double.PositiveInfinity);

        for (var t = middle - Look; t < middle + Look; t += Step) {

            if (Homeward(system, moon, leave, t, radius) is not { } way) {

                continue;

            }

            var place = doubleQuat.Conjugate(planet.RotationAt(t)) * way.Closest;
            var off = Math.Abs(Math.IEEERemainder(Math.Atan2(-place.Z, place.X) - longitude, 2 * Math.PI));

            // Half a degree further off is as bad as an hour more or less on the way.
            var cost = off * 180 / Math.PI * 2 + Math.Abs(t - middle) / 3600;

            if (cost < least) {

                (best, least) = (t, cost);

            }

        }

        return best;

    }

    // The burn out of an orbit round the Moon that comes home at a time, passing the planet at a radius, worked out as if it were done at once and the planets did not pull together.
    public static Burn? Depart(CelestialSystem system, CelestialBody moon, in StateVector state, double from, double within, in Push push, double radius, double arrive) {

        const double Step = 20;

        var seen = SpacePath.From(system, moon, state, from);
        var mu = moon.GravitationalParameter;
        var (best, least) = ((Burn?)null, double.PositiveInfinity);

        for (var t = from; t < from + within; t += Step) {

            if (Homeward(system, moon, t, arrive, radius) is not { } way) {

                continue;

            }

            var here = system.Propagator.Propagate(seen, mu, t - from);
            var distance = here.Position.Length();
            var up = here.Position / distance;
            var fast = way.Fast.Length();
            var towards = way.Fast / fast;
            var cosine = double3.Dot(up, towards);

            // Straight over the far side there is no one way out, and behind it the Moon is in the way.
            if (cosine < -0.95) {

                continue;

            }

            var d = Math.Sqrt(mu / (distance * (1 + cosine)) + fast * fast / 4);
            var speed = towards * (d + fast / 2) + up * (d - fast / 2) - here.Velocity;

            if (speed.Length() < least) {

                least = speed.Length();
                best = new Burn(t - push.Seconds(least) / 2, Burn.Turned(here, speed));

            }

        }

        return best;

    }

    // The normal of the plane a way home lies in.
    public static double3 HomePlane(CelestialSystem system, CelestialBody moon, double leave, double arrive, double radius) => Homeward(system, moon, leave, arrive, radius)?.Normal ?? double3.UnitY;

    // Finds the push at a moment after which a craft passes the planet at a radius and a time, in a plane. Its directions are those about `about`.
    public static Burn? Home(CelestialSystem system, CelestialBody about, StateVector state, double time, Push push, Burn guess, double radius, double arrive, double3 normal) {

        var planet = system.Root;

        double[]? Miss(double[] at) {

            var (after, end) = new Burn(guess.Start, new double3(at[0], at[1], at[2])).Fly(system, about, state, time, push);

            if (SpacePath.Closest(system, planet, after, end, 12 * Day, 2.0e8) is not { } closest) {

                return null;

            }

            var spin = double3.Normalize(double3.Cross(closest.State.Position, closest.State.Velocity));
            var way = double3.Normalize(double3.Cross(normal, system.StateAt(system.Root.Children[0].Index, guess.Start).Position));

            // Far off, metres of height count for less than the width it passes at, which grows with their root.
            return [(Math.Sqrt(closest.State.Position.Length()) - Math.Sqrt(radius)) / 0.05, (closest.Time - arrive) / 10, double3.Dot(spin, way) * 2000];

        }

        var found = Root.Find(Miss, [guess.Speed.X, guess.Speed.Y, guess.Speed.Z], [0.01, 0.01, 0.01], [40, 40, 40], 40);

        return found is null ? null : new Burn(guess.Start, new double3(found[0], found[1], found[2]));

    }

    // The push square to the flight, in its plane, that moves the closest point to the planet to a radius.
    public static Burn? Raise(CelestialSystem system, StateVector state, double time, Burn guess, double radius) {

        double[]? Miss(double[] at) {

            var (after, end) = new Burn(guess.Start, new double3(0, 0, at[0])).Fly(system, system.Root, state, time, new Push(0, 0, 1));

            return SpacePath.Closest(system, system.Root, after, end, 12 * Day) is { } closest ? [(closest.State.Position.Length() - radius) / 100] : null;

        }

        return Root.Find(Miss, [guess.Speed.Z], [0.01], [20]) is { } found ? new Burn(guess.Start, new double3(0, 0, found[0])) : null;

    }

    // Two directions square to one another and to a third.
    public static (double3, double3) Across(double3 way) {

        var one = double3.Normalize(double3.Cross(way, Math.Abs(way.Y) < 0.9 ? double3.UnitY : double3.UnitX));

        return (one, double3.Cross(way, one));

    }

}
