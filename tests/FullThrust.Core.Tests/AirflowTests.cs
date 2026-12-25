using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

public class AirflowTests {

    private static readonly AirColumn Humid = new(28, 0.8, 0, 700, 6500, 0.6, 14000);
    private static readonly AirColumn Dry = new(24, 0.25, 0, 3000, 3000, 0, 14000);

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
    public void WarmLowAirHoldsFarMoreCloudThanThinHighAir() {

        var low = AirPhysics.CloudWater(1, 15, 0.8, 80_000, 0.4);
        var high = AirPhysics.CloudWater(1, -45, 0.8, 28_000, 0.4);

        Assert.InRange(low, 1e-3, 8e-3);
        Assert.InRange(high, 1e-6, low / 10);
        Assert.Equal(0, AirPhysics.CloudWater(1, 15, 0.2, 80_000, 0.2));

    }

    // Air is round a nose for a few hundredths of a second: too short a time to fill the cloud with all the water it could hold.
    [Fact]
    public void CloudRoundANoseStaysThinEnoughToSeeThrough() {

        var water = AirPhysics.CloudWater(1, -24, 0.6, 44_000, 0.44);
        var droplets = AirPhysics.CloudDroplets(1, -24, 0.6, 0.44);
        var growth = AirPhysics.CloudGrowth(water, droplets, -24, 44_000, 315);
        var densest = AirPhysics.CloudExtinction(water, droplets);

        Assert.InRange(growth, 0.03, 0.15);
        Assert.InRange(growth * 3, 0, 0.75 * densest);
        Assert.Equal(growth / 2, AirPhysics.CloudGrowth(water, droplets, -24, 44_000, 630), 1e-6);

    }

    [Fact]
    public void AirIsMoistUnderTheCloudsAndDryInTheStratosphere() {

        Assert.InRange(Humid.HumidityAt(0), 0.79, 0.81);
        Assert.True(Humid.HumidityAt(690) > 0.9);

        for (var altitude = 0; altitude < 30_000; altitude += 100) {

            Assert.InRange(Humid.HumidityAt(altitude), 0, 1);
            Assert.True(altitude > 13_000 || Humid.HumidityAt(altitude) > Dry.HumidityAt(altitude));

        }

        Assert.True(Humid.HumidityAt(20_000) < 0.05);

    }

    // Mach 1 comes at about 6.5 km on the way up.
    [Fact]
    public void OnlyAnOvercastDayCloudsTheShoulderOverEasily() {

        var clear = new AirColumn(26, 0.73, 0, 820, 2800, 0, 14000);
        var overcast = clear with { CloudTop = 4000, Cover = 0.96 };

        for (var altitude = 6000; altitude < 7000; altitude += 50) {

            Assert.True(clear.HumidityAt(altitude) < 0.2);
            Assert.True(AirPhysics.CloudingSuction(1, -18, overcast.HumidityAt(altitude)) < 0.5 * AirPhysics.CloudingSuction(1, -18, clear.HumidityAt(altitude)));

        }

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

    [Fact]
    public void FallingShipShedsVaporFromTheEndsOfItsFlapsOnlyInMoistAir() {

        Read(NoseFirst: true, mach: 0.22, 0, out var ship, out _);

        ship.Stages[0] = false;

        foreach (var part in ship.Vehicle.Stages[0].Parts) {

            ship.Parts[part] = false;

        }

        foreach (var part in ship.Vehicle.Stages[1].Parts) {

            ship.Steer[part] = (ship.Vehicle.Parts[part].Data.Motions.Find(m => m.Kind == "steer")?.NeutralDeg ?? 0) * Math.PI / 180;

        }

        Array.Fill(ship.GroupTarget, 1);
        ship.UpdatePoses(1000);
        ship.Environment = ship.Environment with { AirSpeed = 75, AirVelocity = double3.UnitX * 75 };

        var stations = new List<AirflowStation>();

        Airflow.Stations(ship, stations);

        Assert.Equal(8, stations.Count);

        foreach (var station in stations) {

            // Off the hull, and between the ends of the straight outer edges of the aft and the forward flaps.
            Assert.Equal(AirflowSite.Tip, station.Site);
            Assert.True(new double2(station.Position.X, station.Position.Z).Length() > 5);
            Assert.True(station.Position.Y - 72.03 is > -0.2 and < 7.5 or > 41 and < 45);

            // At 75 m/s near the ground it takes air all but saturated; the same load at twice the speed clouds drier air over.
            Assert.True(station.Suction < AirPhysics.CloudingSuction(0.22, 23, 0.75));
            Assert.True(station.Suction > 0.5 * AirPhysics.CloudingSuction(0.22, 23, 0.95));
            Assert.True(AirPhysics.CloudingSuction(0.44, 23, 0.75) < 0.3 * AirPhysics.CloudingSuction(0.22, 23, 0.75));

        }

    }

    [Fact]
    public void ASlightChillWakesFewDroplets() {

        var slight = AirPhysics.CloudDroplets(0.22, 23, 0.9, 1);
        var sharp = AirPhysics.CloudDroplets(1, -24, 0.6, 0.44);

        Assert.InRange(slight, 1e8, sharp / 10);
        Assert.Equal(AirPhysics.CloudDroplets(2, -10, 0.6, 0.3), AirPhysics.CloudDroplets(2, -10, 0.9, 0.3));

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
