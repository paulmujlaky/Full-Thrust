using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Orbits;
using FullThrust.Core.Simulation;
using FullThrust.Core.Vehicles;
using FullThrust.Physics.Jolt;
using Xunit.Abstractions;

namespace FullThrust.Core.Tests;

// Whole flights as fast as the game lets them be, in frames of which some take far too long.
public class WarpFlightTests(ITestOutputHelper output) {

    private const double Frame = 1.0 / 60;
    private const double LongFrame = 0.25;
    private const int LongEvery = 7;

    // Seconds that engines may be late by: what they take to start.
    private const double Prompt = 8;

    [Fact]
    public void StarshipAndItsBoosterAreCaught() {

        using var run = new Run(TestData.Vehicle("starship-v3"));

        run.Fly(9_000, () => run.Simulation.Records.Count >= 2);
        run.Report(output);

        Assert.All(run.Simulation.Records, r => Assert.Equal(VesselFate.Caught, r.Fate));
        Assert.Equal(2, run.Simulation.Records.Count);
        run.AssertWarped("ship-orbit", 1_000);

        foreach (var phase in new[] { "booster-ascent", "booster-boostback", "booster-landing", "ship-deorbit", "ship-entry", "ship-landing" }) {

            run.AssertSimulated(phase);

        }

    }

    [Fact]
    public void TheShuttleWorksInOrbitAndLands() {

        using var run = new Run(TestData.Vehicle("space-shuttle", "sts-31"));

        run.Fly(400_000, () => run.Vessel.Fate != VesselFate.Flying);
        run.Report(output);

        Assert.Equal(VesselFate.Landed, run.Vessel.Fate);
        Assert.Single(run.Simulation.Deliveries);
        run.AssertWarped("orbiter-coast", 1_000);
        run.AssertWarped("orbiter-waiting", 1_000);
        run.AssertSimulated("orbiter-entry");
        run.AssertSimulated("orbiter-landing");

    }

    [Fact]
    public void TheShuttleWaitsForTheStationAndDocks() {

        using var run = new Run(TestData.Vehicle("space-shuttle", "sts-135"));

        run.Fly(200_000, () => run.Simulation.Guest(run.Vessel) is not null);
        run.Report(output);

        Assert.NotNull(run.Simulation.Guest(run.Vessel));
        run.AssertWarped("orbiter-chase", 1_000);
        run.AssertSimulated("orbiter-docking");

    }

    // From as far as the Moon, straight at the planet, in frames of any length.
    [Theory]
    [InlineData(Frame, true)]
    [InlineData(5, true)]
    [InlineData(5, false)]
    public void NothingFallsIntoTheAirOnRails(double seconds, bool far) {

        using var run = new Run(TestData.Vehicle("falcon-9"));

        var earth = run.System.Root;
        var away = far ? 3.5e8 : earth.Radius + 300_000;
        var low = earth.Radius + 40_000;
        var speed = Math.Sqrt(2 * earth.GravitationalParameter * low / (away * (away + low)));

        run.Place(double3.UnitZ * -away, double3.UnitX * speed);
        run.Warp.Ask(1_000_000);

        for (var i = 0; i < 100_000 && run.Warp.Warping; i++) {

            run.Pass(seconds);

        }

        // The pilot has it back just over the air.
        Assert.InRange(run.Vessel.Environment.Altitude - earth.AtmosphereModel!.Height, 0, 60_000);
        Assert.True(run.Lowest > 0, $"{run.Lowest:F0} m over the air on rails.");
        Assert.Equal("Entry", run.Warp.Reason.Replace("Near Earth", "Entry"));

        run.Warp.Step(1);
        run.Pass(Frame);
        Assert.Equal(2, run.Warp.Rate);

    }

    [Fact]
    public void ACraftOnItsWayIsNotHeldUpByTheAirItLeaves() {

        using var run = new Run(TestData.Vehicle("falcon-9"));

        var earth = run.System.Root;
        var radius = earth.Radius + 250_000;

        run.Place(double3.UnitZ * -radius, double3.UnitX * Math.Sqrt(2 * earth.GravitationalParameter / radius) * 0.999);
        run.Warp.Ask(1_000_000);

        for (var real = 0.0; real < 30; real += Frame) {

            run.Pass(Frame);

        }

        Assert.True(run.Vessel.Environment.Altitude > 5e7, $"Only {run.Vessel.Environment.Altitude / 1000:F0} km up.");

    }

    private sealed class Run : IDisposable {

        public readonly CelestialSystem System = TestData.EarthMoon();
        public readonly FlightSimulation Simulation;
        public readonly Vessel Vessel;
        public readonly TimeWarpController Warp = new();
        public readonly SimulationClock Clock;

        // Least height over the air on rails.
        public double Lowest = double.PositiveInfinity;

        private readonly JoltRigidBodyWorld _bodies = new();

        private readonly Dictionary<string, double> _rails = [];
        private readonly Dictionary<string, double> _simulated = [];
        private readonly Dictionary<int, (double Due, bool Lit)> _burns = [];

        private double _real;
        private int _frames;

        public Run(VehicleDefinition vehicle) {

            Simulation = new FlightSimulation(System, _bodies) { Autopilot = true };

            var pad = Simulation.Pads.FirstOrDefault(p => p.Name == vehicle.Data.Site) ?? Simulation.Pads[0];
            var start = vehicle.Data.Start ?? 0;

            Vessel = Simulation.Spawn(vehicle, pad.Body, pad.Mount, pad.Frame, start);
            Clock = new SimulationClock(Warp, start);
            Warp.AddConstraint(Simulation);

        }

        // Flown by hand from a place, as seen from the root.
        public void Place(double3 position, double3 velocity) {

            Simulation.Release(Vessel);
            Vessel.Position = position;
            Vessel.Velocity = velocity;
            Vessel.StateDirty = true;
            FlightDynamics.UpdateEnvironment(Vessel, System, Simulation.Time);

        }

        public void Fly(double until, Func<bool> done) {

            Simulation.Engage(Vessel, true);
            Warp.Ask(TimeWarpController.Rates[^1]);

            while (!done() && Clock.UniversalTime < until) {

                MissionTests.Commit(Simulation);

                // A pilot in a hurry.
                if (Warp.Mode == TimeWarpMode.Physics && Warp.Rate < TimeWarpController.Simulated) {

                    Warp.Step(1);

                }

                Pass(++_frames % LongEvery == 0 ? LongFrame : Frame);

                if (Simulation.Focus is not { Fate: VesselFate.Flying }) {

                    Simulation.Focus = Simulation.Vessels.FirstOrDefault(v => v.Fate == VesselFate.Flying && v.Phase is not null) ?? Simulation.Focus;

                }

            }

        }

        // One frame as the game has it.
        public void Pass(double seconds) {

            Warp.Update(Clock.UniversalTime, seconds);

            var steps = Clock.Advance(seconds, Warp.Limit);

            _real += seconds;

            if (Warp.Mode == TimeWarpMode.Rails) {

                Simulation.Coast(Clock.UniversalTime);

                foreach (var vessel in Simulation.Vessels) {

                    if (vessel.Situation == VesselSituation.Rails && vessel.RailsOrbit && !vessel.IsDebris) {

                        Lowest = Math.Min(Lowest, vessel.Environment.Altitude - (System[vessel.Environment.Body].AtmosphereModel?.Height ?? 0));

                    }

                    if (vessel.Phase is { } phase) {

                        _rails[phase.Id] = Math.Max(_rails.GetValueOrDefault(phase.Id), Warp.Rate);

                    }

                }

            }

            for (; steps > 0; steps--) {

                var step = Clock.NextFixedStep();

                Simulation.Step(step.DeltaTime, step.UniversalTime);
                Look();

            }

        }

        // Engines are to light when their burn is due, however fast time ran up to it.
        private void Look() {

            foreach (var vessel in Simulation.Vessels) {

                if (vessel.Phase is { } at) {

                    _simulated[at.Id] = Math.Max(_simulated.GetValueOrDefault(at.Id), Warp.Rate);

                }

                if (vessel.Phase is not { Program: "transfer" or "chase" or "match" or "runway-orbit" or "runway-deorbit" } phase || !vessel.Guide.Engaged) {

                    continue;

                }

                if (vessel.Thrust > 0) {

                    if (_burns.TryGetValue(vessel.Id, out var burn) && !burn.Lit) {

                        Assert.True(Math.Abs(Simulation.Time - burn.Due) < Prompt, $"{phase.Id} burned {Simulation.Time - burn.Due:F0} s after its time.");
                        _burns[vessel.Id] = (burn.Due, true);

                    }

                } else if (vessel.Guide is { Until: > 0, Throttle: 0 }) {

                    _burns[vessel.Id] = (vessel.Guide.EventTime, false);

                }

            }

        }

        public void AssertWarped(string phase, double rate) => Assert.True(_rails.GetValueOrDefault(phase) >= rate, $"{phase} ran at x{_rails.GetValueOrDefault(phase)} at most.");

        public void AssertSimulated(string phase) => Assert.Equal(TimeWarpController.Simulated, _simulated.GetValueOrDefault(phase));

        public void Report(ITestOutputHelper output) {

            output.WriteLine($"{Clock.UniversalTime:F0} s in {_real:F0} s, {Clock.Tick} steps, no lower than {Lowest:F0} m over the air on rails");

            foreach (var record in Simulation.Records) {

                output.WriteLine($"{record.Name} {record.Fate} {record.Reason} at {record.Time:F1} s, {record.Miss:F1} m off, {record.Speed:F2} m/s");

            }

            Assert.True(Lowest > 0);

        }

        public void Dispose() => _bodies.Dispose();

    }

}
