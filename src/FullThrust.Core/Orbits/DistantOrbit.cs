using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Simulation;

namespace FullThrust.Core.Orbits;

// Wide rounds about the Moon against its own way round the planet, which both of them pull into shape. They keep to themselves for months.
public static class DistantOrbit {

    // Metres a second between which the speed at the far crossing is looked for, seen from the Moon.
    private const double Slowest = 20;
    private const double Fastest = 700;
    private const double Step = 40;

    private const double Longest = 20 * 86_400;

    // The state on such an orbit as it crosses the line from the planet through the Moon, a distance behind it. It crosses the near side square to that line again.
    public static StateVector Crossing(CelestialSystem system, CelestialBody moon, double time, double size) {

        var frame = system.StateAt(moon.Index, time);
        var (up, along) = Line(system, moon, time);

        StateVector At(double speed) => new(frame.Position + up * size, frame.Velocity - along * speed);

        var (low, high) = (double.NaN, double.NaN);
        var last = double.NaN;

        // The slower it starts the sooner it falls inwards.
        for (var speed = Slowest; speed <= Fastest; speed += Step) {

            var climb = Climb(system, moon, At(speed), time);

            if (last < 0 && climb >= 0) {

                (low, high) = (speed - Step, speed);

                break;

            }

            last = climb;

        }

        for (var i = 0; i < 30; i++) {

            var middle = (low + high) / 2;

            if (Climb(system, moon, At(middle), time) < 0) {

                low = middle;

            } else {

                high = middle;

            }

        }

        return At((low + high) / 2);

    }

    // The burn along the flight, about where a craft is closest to the Moon, that leads to such an orbit, and when it gets there. `far` and `size` are of the crossing behind the Moon.
    public static (Burn Burn, double Time)? Join(CelestialSystem system, CelestialBody moon, StateVector state, double time, Push push, double middle, double far, double size) {

        // Metres a second taken off at most, days before the far crossing between which it may get there, and metres that are as good as none.
        const double Hardest = 320;
        const double Early = 5 * 86_400;
        const double Late = 2 * 86_400;
        const double Between = 0.25 * 86_400;
        const double Close = 2_000;

        var crossing = Crossing(system, moon, far, size);
        var there = new List<(StateVector State, double Time)>();

        for (var t = far - Late; t >= Math.Max(far - Early, middle + 86_400); t -= Between) {

            there.Add((SpacePath.Advance(system, there.Count > 0 ? there[^1].State : crossing, there.Count > 0 ? there[^1].Time : far, t), t));

        }

        there.Reverse();

        // Off to the side the push it would take is far more than the little that is off is worth.
        double[] Off(double3 position, double3 wanted, double now) {

            var (up, along) = Line(system, moon, now);

            return [double3.Dot(position - wanted, up) / Close, double3.Dot(position - wanted, along) / Close];

        }

        Burn At(double speed) => new(middle - push.Seconds(Math.Abs(speed)) / 2, new double3(speed, 0, 0));

        var (best, arrive, least) = (0.0, 0.0, double.PositiveInfinity);

        for (var speed = -Hardest; speed < 0; speed += Hardest / 16) {

            var (at, now) = At(speed).Fly(system, moon, state, time, push);

            foreach (var goal in there) {

                (at, now) = (SpacePath.Advance(system, at, now, goal.Time), goal.Time);

                if (Off(at.Position, goal.State.Position, now) is var off && Math.Sqrt(off[0] * off[0] + off[1] * off[1]) is var miss && miss < least) {

                    (best, arrive, least) = (speed, now, miss);

                }

            }

        }

        var found = Root.Find(at => {

            var (after, end) = At(at[0]).Fly(system, moon, state, time, push);

            return at[1] <= end ? null : Off(SpacePath.Advance(system, after, end, at[1]).Position, SpacePath.Advance(system, crossing, far, at[1]).Position, at[1]);

        }, [best, arrive], [0.01, 10], [20, 20_000], 40);

        return found is null ? null : (At(found[0]), found[1]);

    }

    // How fast it moves away from the Moon as it crosses the near side; not a number if it never does.
    private static double Climb(CelestialSystem system, CelestialBody moon, in StateVector start, double time) {

        var climb = double.NaN;
        var (last, before) = (0.0, double.NaN);

        SpacePath.Advance(system, start, time, time + Longest, (state, now) => {

            var seen = SpacePath.From(system, moon, state, now);
            var (up, along) = Line(system, moon, now);
            var aside = double3.Dot(seen.Position, along);
            var rate = double3.Dot(seen.Position, seen.Velocity) / seen.Position.Length();

            if (last < 0 && aside >= 0 && double3.Dot(seen.Position, up) < 0) {

                climb = before + (rate - before) * last / (last - aside);

                return false;

            }

            (last, before) = (aside, rate);

            return true;

        });

        return climb;

    }

    // From the planet out through the Moon, and the way the Moon goes.
    private static (double3 Up, double3 Along) Line(CelestialSystem system, CelestialBody moon, double time) {

        var place = system.RelativeState(moon, time);
        var up = double3.Normalize(place.Position);

        return (up, double3.Cross(double3.Normalize(double3.Cross(place.Position, place.Velocity)), up));

    }

}
