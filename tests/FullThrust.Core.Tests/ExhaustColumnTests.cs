using Brutal.Numerics;
using FullThrust.Core.Flight;

namespace FullThrust.Core.Tests;

public class ExhaustColumnTests {

    [Theory]
    [InlineData(20)]
    [InlineData(45)]
    [InlineData(90)]
    public void WhatStrikesATurningHullSlidesAlongItWithoutJumps(double gap) {

        const double Length = 70;
        const double Radius = 4.5;
        const double Step = 0.25;

        var column = new ExhaustColumn(double3.Zero, new double3(0, -1, 0), 3.5, 0.25, 1.2e7);
        var before = double.NaN;
        var hardest = 0.0;
        var furthest = 0.0;
        var first = double.NaN;
        var last = double.NaN;

        // Turns about its middle, nose up at first and tail up at the end.
        for (var degrees = 0.0; degrees <= 180; degrees += Step) {

            var angle = degrees * Math.PI / 180;
            var up = new double3(Math.Sin(angle), Math.Cos(angle), 0);
            var middle = new double3(0, -gap - Length * 0.5, 0);
            var pressure = column.PressOn(middle + up * (Length * 0.5), middle - up * (Length * 0.5), Radius, out var point, out var normal);
            var along = double3.Dot(point - middle, up);

            Assert.True(pressure > 0);
            Assert.InRange(normal.Length(), 0.999, 1.001);

            furthest = double.IsNaN(before) ? 0 : Math.Max(furthest, Math.Abs(along - before));
            hardest = Math.Max(hardest, pressure);
            first = double.IsNaN(first) ? along : first;
            last = before = along;

        }

        Assert.True(first > Length * 0.45);
        Assert.True(last < -Length * 0.45);
        Assert.True(furthest < 2, $"jumped {furthest:F2} m in {Step} degrees");

    }

}
