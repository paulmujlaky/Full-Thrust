using FullThrust.Core.Simulation;

namespace FullThrust.Core.Tests;

public class TimeWarpTests {

    private const double Frame = 1.0 / 60;

    private readonly TimeWarpController _warp = new();
    private readonly SimulationClock _clock;
    private readonly Ahead _ahead = new();

    public TimeWarpTests() {

        _clock = new SimulationClock(_warp);
        _warp.AddConstraint(_ahead);

    }

    // One frame as the game has it.
    private void Pass(double seconds = Frame) {

        _warp.Update(_clock.UniversalTime, seconds);

        for (var steps = _clock.Advance(seconds, _warp.Limit); steps > 0; steps--) {

            _clock.NextFixedStep();

        }

    }

    [Fact]
    public void RatesGoOneByOneAndAreSimulatedWhereACraftIsStillHandled() {

        Pass();
        Assert.Equal(1, _warp.Rate);

        foreach (var rate in TimeWarpController.Rates.Skip(1)) {

            _warp.Step(1);
            Pass();

            Assert.Equal(rate, _warp.Rate);
            Assert.Equal(rate > TimeWarpController.Handled ? TimeWarpMode.Rails : TimeWarpMode.Physics, _warp.Mode);
            Assert.Empty(_warp.Reason);

        }

        _warp.Step(1);
        Pass();
        Assert.Equal(TimeWarpController.Rates[^1], _warp.Rate);

        _warp.Step(-1);
        Pass();
        Assert.Equal(TimeWarpController.Rates[^2], _warp.Rate);

    }

    [Theory]
    [InlineData(Frame)]
    [InlineData(0.25)]
    [InlineData(10)]
    public void AGateIsNeverPassedOnRails(double seconds) {

        _ahead.Until(50_000);
        _warp.Ask(1_000_000);

        while (_clock.UniversalTime < 50_000) {

            Pass(seconds);
            Assert.True(_warp.Mode == TimeWarpMode.Physics || _clock.UniversalTime <= 50_000);

        }

        Pass(seconds);
        Assert.Equal(TimeWarpMode.Physics, _warp.Mode);
        Assert.Equal(TimeWarpController.Usual, _warp.Rate);
        Assert.Equal("burn", _warp.Reason);

        // Once that is over it goes on as fast as was asked for.
        _ahead.Gate = WarpGate.Open;
        Pass(seconds);
        Assert.Equal(1_000_000, _warp.Rate);

    }

    [Fact]
    public void TimeSlowsStepByStepBeforeAGate() {

        _ahead.Until(200_000);
        _warp.Ask(1_000_000);

        var last = double.PositiveInfinity;
        var real = 0.0;

        for (; _clock.UniversalTime < 200_000; real += Frame) {

            Pass();
            Assert.True(_warp.Rate <= last);
            last = _warp.Rate;

        }

        Assert.InRange(real, 1, 10);

    }

    // A craft that docks always has something to do a second from now.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void WhatHappensIsSimulatedAsFastAsIsAskedForThen(double soon) {

        void Go() {

            _ahead.Gate = new WarpGate(0, _clock.UniversalTime + soon, "burn", false);
            Pass();

        }

        _warp.Ask(1_000);
        Go();
        Assert.Equal(TimeWarpController.Usual, _warp.Rate);

        foreach (var rate in new[] { 25, 50, 100, 100 }) {

            _warp.Step(1);
            Go();
            Assert.Equal(rate, _warp.Rate);
            Assert.Equal(TimeWarpMode.Physics, _warp.Mode);

        }

        _warp.Step(-1);
        Go();
        Assert.Equal(50, _warp.Rate);

    }

    [Fact]
    public void WhatHappensToOthersIsPassedOverFaster() {

        _ahead.Gate = new WarpGate(0, double.PositiveInfinity, "air", false);
        _warp.Ask(1_000);
        Pass();

        Assert.Equal(TimeWarpController.Simulated, _warp.Rate);
        Assert.Equal("air", _warp.Reason);

    }

    [Fact]
    public void APilotGetsTheCraftBackAtRealTime() {

        _ahead.Gate = new WarpGate(5_000, 5_000, "air", true);
        _warp.Ask(100_000);

        for (var i = 0; i < 2_000 && _warp.Warping; i++) {

            Pass();

        }

        Assert.Equal(1, _warp.Rate);
        Assert.Equal("air", _warp.Reason);
        Assert.Equal(5_000, _clock.UniversalTime, 0.5);

        // By hand it goes on from there.
        _warp.Step(1);
        Pass();
        Assert.Equal(2, _warp.Rate);

    }

    [Fact]
    public void TimeDoesNotRunAheadOfAPlan() {

        _ahead.Until(0);
        _ahead.Planning = true;
        _warp.Ask(100);
        Pass();

        Assert.Equal(1, _warp.Rate);
        Assert.Equal("planning", _warp.Reason);

        _ahead.Planning = false;
        Pass();
        Assert.Equal(TimeWarpController.Usual, _warp.Rate);

    }

    [Fact]
    public void WarpingToATimeStopsThere() {

        foreach (var gate in new[] { double.PositiveInfinity, 0 }) {

            var from = _clock.UniversalTime;

            _ahead.Gate = new WarpGate(gate, gate, "", false);
            _warp.WarpTo(from + 500);

            for (var i = 0; i < 100_000 && _warp.Warping; i++) {

                Pass();

            }

            Assert.Equal(from + 500, _clock.UniversalTime, 0.1);
            Assert.Equal(1, _warp.Rate);

        }

    }

    [Fact]
    public void StepsThatThereIsNoTimeForAreLeftOut() {

        _ahead.Until(0);
        _warp.Ask(10);

        for (var i = 0; i < 300; i++) {

            _warp.Update(_clock.UniversalTime, Frame);

            var steps = _clock.Advance(Frame, _warp.Limit);

            for (var s = 0; s < steps / 2; s++) {

                _clock.NextFixedStep();

            }

            _clock.Skip();

        }

        Assert.InRange(_clock.Pace, 4, 6);
        Assert.Equal(_clock.UniversalTime, _clock.Tick * _clock.FixedDeltaTime, 1e-6);
        Assert.InRange(_clock.UniversalTime, 15, 30);

    }

    private sealed class Ahead : IWarpConstraint {

        public bool Planning;

        public WarpGate Gate { get; set; } = WarpGate.Open;

        public void Until(double time) => Gate = new WarpGate(time, time, "burn", false);

        public bool Allows(TimeWarpMode mode, double rate, out string reason) {

            reason = "planning";

            return !Planning;

        }

    }

}
