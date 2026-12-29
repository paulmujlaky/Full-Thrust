using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

public class AirflowTests {

    // One station that is not a number blanks the whole view once its shock is drawn.
    [Theory]
    [MemberData(nameof(TestData.Vehicles), MemberType = typeof(TestData))]
    public void AirRoundEveryVehicleIsMadeOfNumbers(string id) {

        foreach (var angle in new[] { 0.0, 8, 60 }) {

            foreach (var station in Read(NoseFirst: true, mach: 1.05, angle, out _, out _, id)) {

                Assert.True(double.IsFinite(station.Position.Length() + station.Outward.Length()));
                Assert.True(double.IsFinite(station.Suction + station.Shock + station.Fall + station.Recovery));
                Assert.True(station.Radius is > 0 and < 20);

            }

        }

    }

    // Isentropic expansion worked out by hand for air at -27 C.
    [Theory]
    [InlineData(1.0, 0.8, 0.055)]
    [InlineData(1.0, 0.5, 0.166)]
    [InlineData(1.0, 0.2, 0.346)]
    [InlineData(0.8, 0.5, 0.260)]
    public void DrierAirNeedsADeeperSuctionToCloudOver(double mach, double humidity, double suction) {

        Assert.Equal(suction, AirPhysics.CloudingSuction(mach, -27, humidity), 0.01);

    }

    [Fact]
    public void ExhaustLeavesATrailOnlyThroughTheColdUpperTroposphere() {

        var air = TestData.EarthMoon().Find("Earth")!;

        bool Trails(double altitude) {

            var sample = air.SampleAtmosphere(altitude);

            return sample.Temperature - 273.15 < AirPhysics.TrailTemperature(sample.Pressure, 0.4, 0.49, 10.9e6);

        }

        Assert.False(Trails(3_000));
        Assert.False(Trails(7_500));
        Assert.True(Trails(10_500));
        Assert.True(Trails(13_000));
        Assert.False(Trails(18_000));

    }

    [Fact]
    public void AscentCloudsOverAtTheShoulderBeforeItsShockMovesAft() {

        var stations = Read(NoseFirst: true, mach: 0.95, 0, out _, out var flow);
        var shoulder = stations.Single(s => s.Site == AirflowSite.Shoulder);
        var faster = Read(NoseFirst: true, mach: 1.05, 0, out _, out _).Single(s => s.Site == AirflowSite.Shoulder);
        var past = Read(NoseFirst: true, mach: 2, 0, out _, out _).Single(s => s.Site == AirflowSite.Shoulder);

        Assert.True(flow.NoseFirst);
        Assert.Contains(stations, s => s.Site == AirflowSite.Ring);
        Assert.DoesNotContain(stations, s => s.Site is AirflowSite.Engines or AirflowSite.Tip);

        // Its pressure begins to fall on the nose, by the forward flaps, and the shock stands less than a hull's width down the cylinder.
        Assert.InRange(shoulder.Position.Y, 109.2, 115);
        Assert.InRange(shoulder.Position.Y + shoulder.Fall, 115, 122);
        Assert.InRange(shoulder.Position.Y - shoulder.Shock, 100, 110);
        Assert.True(faster.Shock > shoulder.Shock);
        Assert.True(past.Suction < shoulder.Suction / 5);

    }

    [Fact]
    public void FallingEngineEndLeadsUntilItsExhaustBlowsTheAirAside() {

        var stations = Read(NoseFirst: false, mach: 1.5, 0, out var vessel, out var flow);
        var edge = stations.Single(s => s.Site == AirflowSite.Engines);

        Assert.False(flow.NoseFirst);
        Assert.Equal(3, stations.Count(s => s.Site == AirflowSite.Fin));
        Assert.True(stations.Single(s => s.Site == AirflowSite.Wake).Position.Y > edge.Position.Y + 60);

        foreach (var station in stations) {

            Assert.InRange(station.Suction, 0, Airflow.Vacuum(1.5));

        }

        vessel.Thrust = 3e7;
        Airflow.Stations(vessel, stations);

        Assert.True(stations.Single(s => s.Site == AirflowSite.Engines).Suction < edge.Suction / 4);

    }

    [Fact]
    public void OnlyALoadedFinShedsAVortex() {

        Assert.DoesNotContain(Read(NoseFirst: false, mach: 0.9, 0, out _, out _), s => s.Site == AirflowSite.Tip);

        var leaning = Read(NoseFirst: false, mach: 0.9, 12, out _, out var flow);

        Assert.InRange(flow.AngleOfAttack * 180 / Math.PI, 11.9, 12.1);
        Assert.Contains(leaning, s => s.Site == AirflowSite.Tip && s.Suction > 0.5);

    }

    // A vessel at 5 km, turned by an angle in degrees from flying straight; falling, it is the lone booster.
    private static List<AirflowStation> Read(bool NoseFirst, double mach, double angle, out Vessel vessel, out Airflow flow, string id = "starship-v3") {

        var vehicle = TestData.Vehicle(id);
        var air = TestData.EarthMoon().Find("Earth")!.SampleAtmosphere(5000);

        vessel = new Vessel(vehicle, 0, 0, "test");
        Array.Fill(vessel.Stages, true);
        Array.Fill(vessel.Parts, true);

        if (!NoseFirst) {

            vessel.Stages[1] = false;

            foreach (var part in vehicle.Stages[1].Parts) {

                vessel.Parts[part] = false;

            }

        }

        var speed = mach * air.SpeedOfSound;
        var turned = doubleQuat.CreateFromAxisAngle(double3.UnitX, angle * Math.PI / 180);

        vessel.UpdatePoses(0);
        vessel.Environment = new VesselEnvironment {

            Air = air,
            AirSpeed = speed,
            AirVelocity = turned * double3.UnitY * (NoseFirst ? speed : -speed),
            Mach = mach,
            DynamicPressure = 0.5 * air.Density * speed * speed,

        };

        var stations = new List<AirflowStation>();

        flow = Airflow.Of(vessel);
        Airflow.Stations(vessel, stations);

        return stations;

    }

}
