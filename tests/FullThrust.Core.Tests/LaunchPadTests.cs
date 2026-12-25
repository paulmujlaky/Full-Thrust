using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Physics;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Physics.Jolt;

namespace FullThrust.Core.Tests;

public class LaunchPadTests {

    private const double Step = 0.02;

    private static (FlightSimulation Simulation, LaunchPad Pad, Vessel Vessel) OnMount(IRigidBodyWorld bodies) {

        var system = TestData.EarthMoon();
        var simulation = new FlightSimulation(system, bodies);
        var pad = Assert.Single(simulation.Pads, p => p.Data.Catch is not null);
        var vehicle = TestData.Vehicle("starship-v3");
        var vessel = simulation.Spawn(vehicle, pad.Body, pad.Mount, pad.Frame, 0);

        return (simulation, pad, vessel);

    }

    private static double Run(FlightSimulation simulation, double time, double seconds) {

        for (var end = time + seconds; time < end;) {

            time += Step;
            simulation.Step(Step, time);

        }

        return time;

    }

    // The coast is coarser than the sites, so each brings its own ground.
    [Fact]
    public void EverySiteStandsOnLand() {

        var system = TestData.EarthMoon();
        var simulation = new FlightSimulation(system, new FreeRigidBodyWorld());

        foreach (var pad in simulation.Pads) {

            var earth = system[pad.Body];

            for (var turn = 0; turn < 8; turn++) {

                var (sine, cosine) = Math.SinCos(turn * Math.PI / 4);
                var around = pad.FromPad(new double3(cosine * 180, 0, sine * 180));

                Assert.True(earth.GroundHeight(around) > 2, $"{pad.Name} at {turn * 45} degrees: {earth.GroundHeight(around):F1} m");
                Assert.True(earth.SurfaceHeight(around) - earth.GroundHeight(around) < 0.1, $"{pad.Name} is under water at {turn * 45} degrees");

            }

        }

    }

    [Fact]
    public void SequenceWorksThePad() {

        var (simulation, pad, vessel) = OnMount(new FreeRigidBodyWorld());

        vessel.Controls.Throttle = 1;

        Assert.True(simulation.Stage(vessel));

        var time = Run(simulation, 0, 16);

        Assert.Equal(1, pad.Flow(), 6);
        Assert.Equal(1, pad.Value("ship-arm"));
        Assert.Equal(0, pad.Value("clamps"));
        Assert.InRange(pad.Wetness, 0.8, 1);
        Assert.Equal(0, pad.Scorch);

        Assert.True(simulation.Stage(vessel));
        time = Run(simulation, time, 4);
        Assert.True(pad.Scorch > 0);

        Assert.True(simulation.Stage(vessel));
        Assert.Equal(VesselSituation.Held, vessel.Situation);
        time = Run(simulation, time, 3);

        Assert.Equal(VesselSituation.Flying, vessel.Situation);
        Assert.Equal(1, pad.Value("clamps"));
        Assert.Equal(1, pad.Value("booster-qd"));

        // The water is shut off once the vehicle is away, and then drains.
        time = Run(simulation, time, 30);
        Assert.Equal(0, pad.Value("water-trench"));
        Assert.InRange(pad.Runoff, 0.3, 0.99);

        Run(simulation, time, 90);
        Assert.True(pad.Runoff < 0.05);
        Assert.True(pad.Wetness > 0.7);

        simulation.Spawn(vessel.Vehicle, pad.Body, pad.Mount, pad.Frame, 200);
        Assert.Equal(0, pad.Value("ship-arm"));

    }

    [Fact]
    public void SurfacesFollowTheMountAndItsTrench() {

        var (_, pad, _) = OnMount(new FreeRigidBodyWorld());
        var trench = pad.Data.Trench!;

        Assert.Equal(trench.Ridge, pad.SurfaceBelow(new double3(0, 60, 0)));
        Assert.Equal(5.1, pad.SurfaceBelow(new double3(0, 60, -30))!.Value, 6);

        // Its ramps climb to the platform with no step, at about 22 degrees.
        Assert.Equal(12.1, pad.SurfaceBelow(new double3(0, 60, 47.99))!.Value, 1);
        Assert.InRange(Math.Atan((trench.HeightAt(44) - trench.HeightAt(34)) / 10) * 180 / Math.PI, 20, 24);
        Assert.Equal(28.4, pad.SurfaceBelow(new double3(8, 60, 0)));
        Assert.Equal(12.1, pad.SurfaceBelow(new double3(-60, 60, 0)));
        Assert.Null(pad.SurfaceBelow(new double3(400, 60, 0)));

        // Under the deck there is only the platform.
        Assert.Equal(12.1, pad.SurfaceBelow(new double3(-15, 15, 0)));

    }

    [Fact]
    public void ReleasedWithoutThrustItStandsOnTheMount() {

        using var bodies = new JoltRigidBodyWorld();

        var (simulation, pad, vessel) = OnMount(bodies);

        simulation.Release(vessel);
        Run(simulation, 0, 5);

        var height = vessel.Environment.GroundAltitude;

        Assert.Equal(VesselSituation.Flying, vessel.Situation);
        Assert.InRange(vessel.Environment.AirSpeed, 0, 0.2);
        Assert.True(height > pad.Data.Height, $"It sank to {height:F2} m.");

    }

}
