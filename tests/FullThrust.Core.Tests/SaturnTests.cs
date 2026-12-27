using FullThrust.Core.Design;
using FullThrust.Core.Flight;
using FullThrust.Core.Physics;
using FullThrust.Core.Vehicles;
using Xunit.Abstractions;

namespace FullThrust.Core.Tests;

// Saturn V as it flew Apollo 11, against the times and weights in NASA SP-4029.
public class SaturnTests(ITestOutputHelper output) {

    private const double Step = 0.02;

    private static VehicleData Compiled() {

        var compiled = VehicleCompiler.Compile(TestData.Catalog.Vehicle("saturn-v")!, TestData.Catalog.Mission("apollo-parking")!, TestData.Library);

        Assert.Empty(compiled.Problems);

        return compiled.Data;

    }

    [Fact]
    public void WeighsWhatApolloElevenDid() {

        var vehicle = VehicleDefinition.Build(Compiled());

        Assert.InRange(vehicle.LiftoffMass, 2_938_315 * 0.998, 2_938_315 * 1.002);
        Assert.InRange(vehicle.Height, 100, 102);

    }

    // The planner looks for the climb by itself, and must not end up with a worse one.
    [Fact]
    public void PlannedClimbLeavesEnoughForTheMoon() {

        var plan = new MissionPlanner(TestData.EarthMoon(), TestData.Library) { Threads = 4 }.Plan(StageBuilder.Copy(TestData.Catalog.Vehicle("saturn-v")!), TestData.Catalog.Mission("apollo-parking")!);

        output.WriteLine($"plan {plan.Tuning.EndPitch} deg, {plan.Rehearsal.Left:F0} kg left, {string.Join(" ", plan.Problems)}");

        Assert.Empty(plan.Problems);
        Assert.InRange(plan.Rehearsal.Left, 73_000, 78_000);

    }

    [Fact]
    public void ReachesItsParkingOrbitOnTime() {

        var system = TestData.EarthMoon();
        var simulation = new FlightSimulation(system, new FreeRigidBodyWorld()) { Autopilot = true };
        var vehicle = VehicleDefinition.Build(Compiled());

        simulation.Raise(vehicle.Data.Site);

        var pad = simulation.Pads.First(p => p.Name == vehicle.Data.Site);
        var stack = simulation.Spawn(vehicle, pad.Body, pad.Mount, pad.Frame * Brutal.Numerics.doubleQuat.CreateFromAxisAngle(Brutal.Numerics.double3.UnitY, vehicle.Data.Pad.YawDeg * Math.PI / 180), 0);
        var third = vehicle.StageIndex("s-ivb");
        var liftoff = 0.0;
        var stages = stack.Stages.Count(s => s);
        var parts = stack.Parts.Count(p => p);
        var staged = new List<double>();
        var load = 0.0;
        var next = 0.0;

        simulation.Engage(stack, true);

        while (simulation.Time < 1000 && !stack.Spent) {

            simulation.Step(Step, simulation.Time + Step);

            var vessel = simulation.Vessels.First(v => v.Stages[third] && !v.IsDebris);
            var clock = simulation.Time - liftoff;

            if (liftoff == 0) {

                liftoff = vessel.Situation == VesselSituation.Held ? 0 : simulation.Time;

                continue;

            }

            load = Math.Max(load, vessel.Thrust / vessel.Mass.Mass / 9.80665);

            if (vessel.Stages.Count(s => s) != stages || vessel.Parts.Count(p => p) != parts) {

                output.WriteLine($"{clock:F1} s: {vessel.Stages.Count(s => s)} stages, {vessel.Parts.Count(p => p)} parts, {vessel.Environment.Altitude / 1000:F1} km, {vessel.Environment.AirSpeed:F0} m/s, {vessel.Velocity.Length():F0} m/s inertial");

                if (vessel.Stages.Count(s => s) != stages) {

                    staged.Add(clock);

                }

                (stages, parts) = (vessel.Stages.Count(s => s), vessel.Parts.Count(p => p));

            }

            if (clock >= next) {

                next += 20;
                output.WriteLine($"{clock:F0} {vessel.Phase?.Id} {vessel.Environment.Altitude / 1000:F1} km {vessel.Velocity.Length():F0} m/s up {Brutal.Numerics.double3.Dot(vessel.Velocity, vessel.Position) / vessel.Position.Length():F0}, {vessel.Thrust / 1000:F0} kN {vessel.Thrust / vessel.Mass.Mass / 9.80665:F2} g q {vessel.Environment.DynamicPressure / 1000:F1} kPa, {vessel.Mass.Mass:F0} kg, {string.Join('/', vehicle.Tanks.Select((t, i) => t.Bottle ? (int)vessel.Tanks[i] : 0).Where(m => m > 0))}");

            }

            stack = vessel;

        }

        var orbit = simulation.Orbit(stack);
        var radius = system[stack.Environment.Body].Radius;
        var left = stack.Propellant(third);

        output.WriteLine($"orbit {(orbit.Periapsis - radius) / 1000:F1} x {(orbit.Apoapsis - radius) / 1000:F1} km, {orbit.Inclination * 180 / Math.PI:F2} deg, {left:F0} kg left at {simulation.Time - liftoff:F1} s, {load:F2} g");
        output.WriteLine($"gas {string.Join(" / ", vehicle.Tanks.Where(t => t.Bottle).Select((t, i) => $"{stack.Gas[Array.IndexOf(vehicle.Tanks, t)].Mass:F0} of {t.Capacity:F0}"))} kg");
        output.WriteLine(string.Join("\n", simulation.Log));

        Assert.Equal(2, staged.Count);
        Assert.InRange(staged[0], 159, 166);
        Assert.InRange(staged[1], 543, 556);
        Assert.InRange(simulation.Time - liftoff, 690, 720);
        Assert.InRange(orbit.Periapsis - radius, 180_000, 190_000);
        Assert.InRange(orbit.Apoapsis - radius, 180_000, 192_000);

        // 75.7 t were left on Apollo 11, enough for the way to the Moon.
        Assert.InRange(left, 73_000, 78_000);
        Assert.InRange(load, 3.7, 4.05);

        var after = stack.Mass.Mass;

        Assert.True(424 * 9.80665 * Math.Log(after / (after - left + 2_000)) > 3_150);

    }

}
