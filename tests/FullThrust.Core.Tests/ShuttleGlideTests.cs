using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Design;
using FullThrust.Core.Flight;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Core.Physics;
using FullThrust.Core.Simulation;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

// The Shuttle's way home on its own, from orbit to a stop on the runway.
public class ShuttleGlideTests {

    private const double Degree = Math.PI / 180;
    private const double Step = 0.02;
    private const double Knot = 0.5144;

    [Fact]
    public void ComesHomeFromOrbit() {

        var flight = new Flight("Edwards 22", "runway-orbit", 85_800, 5_500);
        var earth = flight.Earth;
        var axis = double3.Normalize(earth.AngularVelocity);
        var node = double3.Normalize(double3.Cross(axis, double3.UnitX));
        var ahead = double3.Cross(axis, node) * Math.Cos(28.5 * Degree) + axis * Math.Sin(28.5 * Degree);
        var radius = earth.Radius + 610_000;

        flight.Place(node * radius, ahead * Math.Sqrt(earth.GravitationalParameter / radius), GuideMath.Attitude(ahead, -node));

        var slope = 0.0;
        var range = 0.0;

        flight.Run(400_000, Step, () => {

            var place = flight.Vessel.CenterOfMass;

            if (range == 0 && place.Length() < earth.Radius + AirMeeting.Interface) {

                slope = Math.Asin(double3.Dot(double3.Normalize(place), double3.Normalize(flight.Vessel.Velocity))) / Degree;
                range = GuideMath.Angle(flight.System.WorldToBodyFixed(earth.Index, place, flight.Simulation.Time), flight.Strip.Center) * earth.Radius;

            }

        });

        Assert.InRange(slope, -2.3, -1.8);
        Assert.InRange(range, 8_070_000, 8_250_000);
        flight.AssertLanded();
        Assert.Equal(0, flight.Vessel.StageHeat[flight.Stage].Damage);
        Assert.InRange(flight.MostLoad, 1.2, 2);

    }

    // The planner flies it in coarse steps, and in the wind.
    [Theory]
    [InlineData(102_700, 400_000, 0.1, 0)]
    [InlineData(90_000, -900_000, 0.1, 10)]
    public void FliesAnEntry(double mass, double aside, double step, double wind) {

        var flight = new Flight("Kennedy 15", "glide-entry", mass, 2_000);
        var axis = double3.Normalize(flight.Earth.AngularVelocity);
        var there = double3.Normalize(flight.System.BodyFixedToWorld(flight.Earth.Index, flight.Strip.Center, 0).Position);
        var east = double3.Normalize(double3.Cross(axis, there));
        var way = east * Math.Cos(40 * Degree) + double3.Cross(there, east) * Math.Sin(40 * Degree);
        var radius = flight.Earth.Radius;

        there = there * Math.Cos(aside / radius) + double3.Cross(way, there) * Math.Sin(aside / radius);

        var back = 8_150_000 / radius;
        var up = there * Math.Cos(back) - way * Math.Sin(back);
        var along = way * Math.Cos(back) + there * Math.Sin(back);

        flight.Wind = wind;
        flight.Place(up * (radius + AirMeeting.Interface), (along * Math.Cos(1.2 * Degree) - up * Math.Sin(1.2 * Degree)) * 7_880, Belly(along, up, 40 * Degree));
        flight.Run(4_000, step);
        flight.AssertLanded();

    }

    // As an abort may hand it over: high and fast, turned away, low, and falling. Not all of them reach the runway, but none goes astray in the sums.
    [Theory]
    [InlineData(-60, 0, 25, 762, 0, true)]
    [InlineData(-60, 10, 30, 700, 0, true)]
    [InlineData(30, -40, 25, 760, 180, true)]
    [InlineData(-60, 0, 2, 140, 0, false)]
    [InlineData(-60, 10, 20, 5, 0, false)]
    public void TakesUpTheApproachFromAnywhere(double along, double side, double height, double speed, double heading, bool lands) {

        var flight = new Flight("Kennedy 15", "glide-energy", 90_000, 2_000);

        flight.Approach(along * 1000, side * 1000, height * 1000, speed, heading);
        flight.Run(1_500, 0.04, () => Assert.True(double.IsFinite(flight.Vessel.Guide.Glide.Range + flight.Vessel.Guide.Glide.Surplus + flight.Vessel.Guide.Glide.BankWanted + flight.Vessel.Velocity.Length())));

        if (lands) {

            flight.AssertLanded();

        } else {

            Assert.NotEqual(VesselFate.Flying, flight.Vessel.Fate);

        }

    }

    [Fact]
    public void ThePilotTakesItAndGivesItBack() {

        var flight = new Flight("Kennedy 15", "glide-energy", 90_000, 2_000);
        var vessel = flight.Vessel;

        flight.Approach(-60_000, 5_000, 18_000, 420, 0);
        flight.Run(20, Step);
        flight.Simulation.Engage(vessel, false);

        var from = vessel.Guide.Glide.Bank;

        vessel.Controls.Input = new double3(0, 1, 0);
        flight.Run(22, Step);

        var rolled = (vessel.Guide.Glide.Bank - from) / Degree;

        vessel.Controls.Input = double3.Zero;
        flight.Run(24, Step);

        var held = vessel.Guide.Glide.Bank;

        flight.Run(29, Step);

        Assert.InRange(rolled, 15, 45);
        Assert.InRange(vessel.Guide.Glide.Bank - held, -3 * Degree, 3 * Degree);

        // However hard it is pulled, it keeps within what it may be flown to.
        vessel.Controls.Input = new double3(0, 0, 1);

        var steepest = 0.0;

        flight.Run(44, Step, () => steepest = Math.Max(steepest, vessel.Guide.Glide.Alpha));

        Assert.InRange(steepest, 8 * Degree, 28 * Degree);
        Assert.InRange(flight.MostLoad, 1, 3);
        Assert.True(vessel.Guide.Glide.Range > 0);

        vessel.Controls.Input = double3.Zero;
        flight.Simulation.Engage(vessel, true);
        flight.Run(1_500, Step);
        flight.AssertLanded();

    }

    [Fact]
    public void ThePilotKeepsItNearTheGround() {

        var flight = new Flight("Kennedy 15", "glide-landing", 90_000, 2_000);

        flight.Approach(-3_600, 0, 500, 160, 0, -18);
        flight.Run(0.5, Step);
        flight.Simulation.Engage(flight.Vessel, false);
        flight.Simulation.Engage(flight.Vessel, true);

        Assert.False(flight.Vessel.Guide.Engaged);

    }

    [Fact]
    public void ShowsTheWayAhead() {

        var flight = new Flight("Kennedy 15", "glide-energy", 90_000, 2_000);
        var places = new double3[40];

        flight.Approach(-60_000, 20_000, 22_000, 560, 0);
        flight.Run(1, Step);

        var glide = flight.Vessel.Guide.Glide;
        var count = GlideWay.Points(glide, flight.Strip, places);
        var length = 0.0;

        for (var i = 1; i < count - 1; i++) {

            length += (places[i] - places[i - 1]).Length();

        }

        Assert.InRange(count, 10, places.Length);
        Assert.InRange(length / glide.Range, 0.9, 1.1);
        Assert.InRange((places[count - 1] - flight.Strip.At(flight.Strip.Length, 0, 0)).Length(), 0, 1);

    }

    // Its belly to the flow at an angle, wings level.
    private static doubleQuat Belly(double3 way, double3 up, double alpha) {

        return GuideMath.Attitude(way * Math.Cos(alpha) + up * Math.Sin(alpha), way * Math.Sin(alpha) - up * Math.Cos(alpha));

    }

    // An orbiter by itself, with one of its programs at work.
    private sealed class Flight {

        public readonly FlightSimulation Simulation;
        public readonly CelestialSystem System = TestData.EarthMoon();
        public readonly CelestialBody Earth;
        public readonly Vessel Vessel;
        public readonly Runway Strip;
        public readonly int Stage;

        public double Wind;
        public double MostLoad;

        public Flight(string runway, string program, double empty, double propellant) {

            var library = TestData.Library;
            var catalog = TestData.Catalog;
            var mission = StageBuilder.Copy(catalog.Mission("shuttle-satellite")!);

            mission.Runway = runway;
            mission.Steps = [mission.Steps[0], new OrbitStepDesign { Do = "runway" }];

            var data = VehicleCompiler.Compile(StageBuilder.Copy(catalog.Vehicle("space-shuttle")!), mission, library, new MissionTuning()).Data;

            data.Stages.Find(s => s.Wing is not null)!.DryMass = empty - 1_500;

            var vehicle = VehicleDefinition.Build(data);

            Simulation = new FlightSimulation(System, new FreeRigidBodyWorld()) { Autopilot = true };
            Earth = System.Find("Earth")!;

            var pad = Simulation.Pads[0];

            Vessel = Simulation.Spawn(vehicle, pad.Body, pad.Mount, pad.Frame, 0);
            Stage = Array.FindIndex(vehicle.Stages, s => s.Data.Wing is not null);
            Array.Fill(Vessel.StageLit, false);

            for (var s = 0; s < Vessel.Stages.Length; s++) {

                Vessel.Stages[s] = s == Stage;

            }

            for (var p = 0; p < Vessel.Parts.Length; p++) {

                Vessel.Parts[p] = vehicle.Parts[p].Stage == Stage;

            }

            var own = Enumerable.Range(0, Vessel.Tanks.Length).Where(t => vehicle.Tanks[t].Stage == Stage && !vehicle.Tanks[t].Bottle).ToArray();
            var full = own.Sum(t => Vessel.Tanks[t]);

            for (var t = 0; t < Vessel.Tanks.Length; t++) {

                Vessel.Tanks[t] *= own.Contains(t) ? propellant / full : vehicle.Tanks[t].Stage == Stage ? 1 : 0;

            }

            Vessel.Pending.Clear();
            Vessel.UpdatePoses(0);
            Vessel.UpdateMass();
            Vessel.Situation = VesselSituation.Flying;
            Vessel.Flown = true;
            Vessel.ShapeDirty = Vessel.StateDirty = true;
            Vessel.Guide = new GuideState { Phase = data.Phases.FindIndex(p => p.Program == program), Engaged = true };
            Vessel.Spot = Simulation.Spots.ToList().FindIndex(s => s.Name == runway);
            Vessel.Controls.Throttle = 0;
            Strip = (Runway)Simulation.Target(Vessel)!;

        }

        public void Place(double3 place, double3 velocity, doubleQuat attitude) {

            Vessel.Rotation = Vessel.SasTarget = attitude;
            Vessel.Position = place - attitude * Vessel.Mass.CenterOfMass;
            Vessel.Velocity = velocity;
            Vessel.AngularVelocity = double3.Zero;
            Vessel.StateDirty = true;

        }

        // Beside the runway, by its own axes, gliding along a heading from the strip's.
        public void Approach(double along, double side, double height, double speed, double heading, double climb = -5) {

            var state = System.BodyFixedToWorld(Earth.Index, Strip.At(along, height, side), 0);
            var up = double3.Normalize(state.Position);
            var turn = Earth.RotationAt(0) * Strip.Frame;
            var level = SpaceMath.FromTo(turn * double3.UnitY, up) * (turn * new double3(Math.Cos(heading * Degree), 0, Math.Sin(heading * Degree)));
            var way = level * Math.Cos(climb * Degree) + up * Math.Sin(climb * Degree);

            Place(state.Position, state.Velocity + way * speed, Belly(way, up * Math.Cos(climb * Degree) - level * Math.Sin(climb * Degree), 8 * Degree));

        }

        public void Run(double until, double step, Action? look = null) {

            while (Vessel.Fate == VesselFate.Flying && Simulation.Time < until) {

                Simulation.Wind = Earth.RotationAt(Simulation.Time) * Strip.Frame * double3.UnitZ * -Wind;

                if (Simulation.Allows(TimeWarpMode.Rails, 100, out _) && double.IsFinite(Simulation.WarpLimit) && Simulation.WarpLimit - Simulation.Time > 90) {

                    Simulation.Coast(Simulation.WarpLimit - 60);

                } else {

                    Simulation.Step(step, Simulation.Time + step);

                }

                MostLoad = Vessel.WheelsDown > 0 ? MostLoad : Math.Max(MostLoad, Vessel.Load / 9.80665);
                look?.Invoke();

            }

        }

        // Down softly near the middle of the strip, and stopped there.
        public void AssertLanded() {

            var stop = Strip.Along(System.WorldToBodyFixed(Earth.Index, Vessel.CenterOfMass, Simulation.Time));

            Assert.Equal(VesselFate.Landed, Vessel.Fate);
            Assert.InRange(Vessel.SinkAtTouch, 0, 1.3);
            Assert.InRange(Vessel.SpeedAtTouch / Knot, 165, 225);
            Assert.InRange(stop.X, 1_000, Strip.Length);
            Assert.InRange(stop.Z, -15, 15);

        }

    }

}
