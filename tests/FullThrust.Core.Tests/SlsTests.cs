using FullThrust.Core.Design;
using FullThrust.Core.Flight;
using FullThrust.Core.Orbits;
using FullThrust.Core.Physics;
using FullThrust.Core.Simulation;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

// SLS with Orion up to the high orbit it leaves for the Moon from, against how Artemis I went.
public class SlsTests {

    [Fact]
    public void ItsOwnMissionIsAccepted() {

        var vehicle = TestData.Catalog.Vehicle("sls")!;
        var plan = new MissionPlanner(TestData.EarthMoon(), TestData.Library) { Threads = 4 }.Plan(StageBuilder.Copy(vehicle), TestData.Catalog.Mission(vehicle.Mission)!);

        Assert.Empty(plan.Problems);

    }

    [Fact]
    public void ReachesTheOrbitOfArtemisOne() {

        var system = TestData.EarthMoon();
        var earth = system.Find("Earth")!;
        var plan = new MissionPlanner(system, TestData.Library) { Threads = 4 }.Plan(StageBuilder.Copy(TestData.Catalog.Vehicle("sls")!), TestData.Catalog.Mission("artemis-insertion")!);

        Assert.Empty(plan.Problems);
        Assert.InRange(plan.Rehearsal.Pressure, 26_000, 36_000);

        var simulation = new FlightSimulation(system, new FreeRigidBodyWorld()) { Autopilot = true };
        var pad = simulation.Pads.First(p => p.Name == plan.Data.Site);
        var vessel = simulation.Spawn(VehicleDefinition.Build(plan.Data), pad.Body, pad.Mount, pad.Frame, 0);
        var icps = Array.FindIndex(vessel.Vehicle.Stages, s => s.Data.Id == "icps");
        var core = Array.FindIndex(vessel.Vehicle.Stages, s => s.Data.Id == "core");
        var times = new Dictionary<string, double>();
        var height = 0.0;

        void Note(string name, bool now) {

            if (now && times.TryAdd(name, simulation.Time - vessel.LiftoffTime) && name == "core off") {

                height = vessel.Environment.Altitude;

            }

        }

        bool Gone(string part) => !vessel.Parts[Array.FindIndex(vessel.Vehicle.Parts, p => p.Data.Id == part)];

        simulation.Engage(vessel, true);

        MissionTests.Fly(simulation, 7200, () => vessel.Spent, () => {

            Note("boosters", !vessel.Stages[0]);
            Note("panels", Gone("panel"));
            Note("escape", Gone("escape"));
            Note("core off", vessel.LiftoffTime > 0 && !vessel.StageLit[core]);
            Note("core", !vessel.Stages[core]);
            Note("raise", vessel.EnginesRunning(icps) > 0);

        });

        // Against 2:12, 3:11, 3:16, 8:03, 8:15 and 52:56 (REP).
        Assert.InRange(times["boosters"], 127, 138);
        Assert.InRange(times["panels"], 189, 193);
        Assert.InRange(times["escape"], 194, 198);
        Assert.InRange(times["core off"], 468, 500);
        Assert.InRange(times["core"], 478, 512);
        Assert.InRange(times["raise"], 3000, 3350);
        Assert.InRange(height, 150_000, 175_000);

        var orbit = OrbitalElements.FromState(new StateVector(vessel.CenterOfMass, vessel.Velocity), earth.GravitationalParameter);

        Assert.InRange(orbit.Periapsis - earth.Radius, 170_000, 200_000);
        Assert.InRange(orbit.Apoapsis - earth.Radius, 1_750_000, 1_880_000);
        Assert.InRange(plan.Rehearsal.Inclination * 180 / Math.PI, 29, 32);

        // What is left has to send it on to the Moon, which took some 2,900 m/s.
        var full = vessel.Mass.Mass;
        var push = 465.5 * EngineDefinition.StandardGravity * Math.Log(full / (full - vessel.Propellant(icps)));

        Assert.InRange(push, 2_800, 3_050);

    }

}
