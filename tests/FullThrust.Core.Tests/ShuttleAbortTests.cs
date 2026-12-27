using FullThrust.Core.Bodies;
using FullThrust.Core.Design;
using FullThrust.Core.Flight;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

// What the Shuttle does by itself when a main engine gives out on the way up.
public class ShuttleAbortTests {

    private const double Step = 0.1;

    [Fact]
    public void AnEngineLostEarlyBringsItBackToThePad() {

        var (simulation, vessel, system) = Launch("sts-135");
        var parted = 0.0;
        var pitch = 0.0;

        Fly(simulation, vessel, 2_000, 60, () => {

            if (vessel.Phase?.Program == "abort-recovery" && parted == 0) {

                parted = vessel.Environment.AirSpeed;

            }

            if (vessel.Phase?.Program == "abort-return" && vessel.Guide.Part == 1 && pitch == 0) {

                pitch = simulation.Time - vessel.LiftoffTime;

            }

        });

        Assert.Equal(AbortMode.Return, vessel.Guide.Abort);
        Assert.InRange(pitch, 300, 480);
        Assert.InRange(parted, 1_800, 2_200);
        Landed(simulation, vessel, system, "Kennedy");

    }

    [Fact]
    public void AnEngineLostLaterTakesItAcrossTheOcean() {

        var (simulation, vessel, system) = Launch("sts-31");

        Fly(simulation, vessel, 3_000, 200);

        Assert.Equal(AbortMode.Across, vessel.Guide.Abort);
        Landed(simulation, vessel, system, "Moron");

    }

    [Fact]
    public void AskedToItSettlesForALowerOrbitAndGoesHome() {

        var (simulation, vessel, system) = Launch("sts-31");
        var body = system.Find("Earth")!;

        Fly(simulation, vessel, 5_000, 300, () => {

            if (vessel.Guide.Abort == AbortMode.None && simulation.Time - vessel.LiftoffTime > 299) {

                Assert.True(simulation.Abort(vessel, AbortMode.Orbit));

            }

        }, "runway-orbit");

        var orbit = simulation.Orbit(vessel)!;

        Assert.Equal("runway-orbit", vessel.Phase?.Program);
        Assert.InRange(orbit.Periapsis - body.Radius, 180_000, 200_000);
        Assert.InRange(orbit.Apoapsis - body.Radius, 190_000, 225_000);

    }

    // Where the flight cards have it open and shut, within some seconds.
    [Fact]
    public void TheWaysOutOpenAndShutAsTheFlightCardsHaveThem() {

        var (simulation, vessel, _) = Launch("sts-31");
        var opened = new Dictionary<AbortMode, double>();
        var shut = new Dictionary<AbortMode, double>();

        Fly(simulation, vessel, 420, double.PositiveInfinity, () => {

            var open = simulation.AbortModes(vessel);
            var time = simulation.Time - vessel.LiftoffTime;

            foreach (var mode in open) {

                opened.TryAdd(mode, time);
                shut[mode] = time;

            }

        });

        Assert.InRange(opened[AbortMode.Return], 0, 3);
        Assert.InRange(shut[AbortMode.Return], 220, 260);
        Assert.InRange(opened[AbortMode.Across], 140, 185);
        Assert.False(simulation.Abort(vessel, AbortMode.Return));

    }

    private static (FlightSimulation Simulation, Vessel Vessel, CelestialSystem System) Launch(string mission) {

        var made = VehicleCompiler.Compile(StageBuilder.Copy(TestData.Catalog.Vehicle("space-shuttle")!), TestData.Catalog.Mission(mission)!, TestData.Library, new MissionTuning());
        var system = TestData.EarthMoon();
        var simulation = new FlightSimulation(system, new Physics.FreeRigidBodyWorld()) { Autopilot = true };
        var pad = simulation.Pads.First(p => p.Name == made.Data.Site);
        var vessel = simulation.Spawn(VehicleDefinition.Build(made.Data), pad.Body, pad.Mount, pad.Frame, 0);

        simulation.Engage(vessel, true);

        return (simulation, vessel, system);

    }

    // Flies until it is down, a time has gone by or a kind of phase begins, and loses an engine on the way.
    private static void Fly(FlightSimulation simulation, Vessel vessel, double until, double lost, Action? each = null, string? phase = null) {

        while (simulation.Time < until && vessel.Fate == VesselFate.Flying && (phase is null || vessel.Phase?.Program != phase)) {

            simulation.FlyTo(simulation.Time + Step, Step);

            if (vessel.Situation != VesselSituation.Flying) {

                continue;

            }

            if (simulation.Time - vessel.LiftoffTime >= lost) {

                EngineFailures.Fail(vessel, vessel.Vehicle.Stages[vessel.HighestStage].Engines[1]);
                lost = double.PositiveInfinity;

            }

            each?.Invoke();

        }

    }

    private static void Landed(FlightSimulation simulation, Vessel vessel, CelestialSystem system, string where) {

        var strip = Assert.IsType<Runway>(simulation.Target(vessel));
        var place = strip.Offset(vessel, system, simulation.Time);

        Assert.StartsWith(where, strip.Name);
        Assert.Equal(VesselFate.Landed, vessel.Fate);
        Assert.InRange(place.X, 0, strip.Length);
        Assert.InRange(place.Z, -10, 10);
        Assert.InRange(vessel.SinkAtTouch, 0, 1.5);

    }

}
