using FullThrust.Core.Simulation;

namespace FullThrust.Core.Tests;

public class TimeWarpTests {

    [Fact]
    public void OneXIsPhysicsAndHigherLevelsAreRails() {

        var warp = new TimeWarpController();

        Assert.Equal(1, warp.Rate);
        Assert.Equal(TimeWarpMode.Physics, warp.Mode);

        Assert.True(warp.Increase());
        Assert.Equal(5, warp.Rate);
        Assert.Equal(TimeWarpMode.Rails, warp.Mode);

        warp.Stop();
        Assert.Equal(TimeWarpMode.Physics, warp.Mode);

    }

    [Fact]
    public void LevelsClampToTable() {

        var warp = new TimeWarpController();

        warp.SetLevel(100);
        Assert.Equal(TimeWarpController.DefaultRailsRates[^1], warp.Rate);

        warp.SetLevel(-5);
        Assert.Equal(1, warp.Rate);

    }

    [Fact]
    public void ConstraintBlocksRailsWarp() {

        var gate = new Gate { Open = false };
        var warp = new TimeWarpController();

        warp.AddConstraint(gate);

        Assert.False(warp.CanWarp);
        Assert.False(warp.Increase());
        Assert.Equal(1, warp.Rate);
        Assert.NotNull(warp.BlockedReason);

        gate.Open = true;

        Assert.True(warp.Increase());

    }

    [Fact]
    public void ClosingAConstraintMidWarpDropsToRealTime() {

        var gate = new Gate { Open = true };
        var warp = new TimeWarpController();

        warp.AddConstraint(gate);
        warp.SetLevel(6);

        gate.Open = false;
        warp.Update();

        Assert.Equal(0, warp.Level);
        Assert.Equal(TimeWarpMode.Physics, warp.Mode);

    }

    [Fact]
    public void PhysicsTableIsSeparateFromRails() {

        var warp = new TimeWarpController(physicsRates: [1, 2, 4]);

        warp.SetLevel(5);
        warp.SelectMode(TimeWarpMode.Physics);

        Assert.Equal(1, warp.Rate);

        warp.Increase();

        Assert.Equal(2, warp.Rate);
        Assert.Equal(TimeWarpMode.Physics, warp.Mode);

    }

    [Fact]
    public void WarpingToATimeStopsThere() {

        var warp = new TimeWarpController();
        var clock = new SimulationClock(warp);
        var frames = 0;

        warp.WarpTo(5000);

        while (!double.IsPositiveInfinity(warp.Target) && frames++ < 2000) {

            warp.Seek(clock.UniversalTime);

            for (var steps = clock.Advance(0.02, warp.Target); steps > 0; steps--) {

                clock.NextFixedStep();

            }

        }

        Assert.Equal(5000, clock.UniversalTime, 0.1);
        Assert.Equal(1, warp.Rate);

    }

    [Fact]
    public void SteppingUpFallsBackToPhysicsWhereRailsAreClosed() {

        var warp = new TimeWarpController();

        warp.AddConstraint(new Gate { Open = false });
        warp.Step(1);

        Assert.Equal(TimeWarpMode.Physics, warp.RequestedMode);
        Assert.Equal(2, warp.Rate);

    }

    [Fact]
    public void RejectsTablesThatDoNotStartAtRealTime() {

        Assert.Throws<ArgumentException>(() => new TimeWarpController([2, 4]));

    }

    private sealed class Gate : IWarpConstraint {

        public bool Open;

        public bool Allows(TimeWarpMode mode, double rate, out string reason) {

            reason = "gate closed";

            return Open || mode != TimeWarpMode.Rails;

        }

    }

}
