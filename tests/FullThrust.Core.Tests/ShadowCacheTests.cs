using Brutal.Numerics;
using FullThrust.Core.Ecs;
using FullThrust.Core.Rendering;

namespace FullThrust.Core.Tests;

public class ShadowCacheTests {

    private const int Resolution = 2048;
    private const double BodyRadius = 6_371_000;
    private const double Spin = 7.2921e-5;

    private static readonly double[] Splits = [0.1, 81.3, 178, 500, 4000];

    // A camera on a turning body, laid out and drawn as ShadowMaps does.
    private sealed class Scene {

        public readonly ShadowCache Cache = new(Resolution);
        public readonly ShadowCasters Casters = new();
        public readonly List<(Entity Entity, double3 Place)> Objects = [];
        public readonly int[] Drawn = new int[ShadowCache.MaxMaps];

        public double3 Eye = new(0, BodyRadius + 10, 0);
        public double3 World;
        public double Yaw;
        public double Time;
        public ulong Stamp = 1;
        public double Swayed;

        public int Most { get; private set; }

        public ShadowSlice Slice(int map) {

            var back = new double3(Math.Sin(Yaw), 0, Math.Cos(Yaw));
            var up = double3.UnitY;
            var first = map == 0 ? Splits[0] : Splits[map] - 0.1 * (Splits[map] - (map == 1 ? 0 : Splits[map - 1]));

            return new ShadowSlice(double3.Cross(up, back), up, back, 1.026, 0.577, first, Splits[map + 1]);

        }

        public void Step(double seconds = 1 / 60.0) {

            Time += seconds;

            var rotation = doubleQuat.CreateFromAxisAngle(double3.UnitY, Spin * Time);
            var ground = new GroundFrame(0, rotation, World, World + rotation * Eye);

            Cache.Begin(ground, double3.Normalize(new double3(1, 1, 0.3)), ShadowCache.MaxMaps);
            Casters.Begin();

            foreach (var (entity, place) in Objects) {

                Casters.Meet(entity, ground.Point(World + rotation * place), ground.Turn(rotation), 5, 0, 1);

            }

            var whole = 0;

            for (var i = 0; i < ShadowCache.MaxMaps; i++) {

                Cache.Observe(i, Stamp, Swayed);
                Cache.Plan(i, Slice(i), Splits[i + 1] * Math.Sqrt(1.026 * 1.026 + 0.577 * 0.577), i == 0 ? 0.04 : 0.08, i == 0 ? 1 : 2);

            }

            Casters.Judge(Cache);
            Cache.Settle();
            Casters.Commit(Cache);

            for (var i = 0; i < ShadowCache.MaxMaps; i++) {

                if (Cache.Action(i) == ShadowAction.Whole) {

                    Drawn[i]++;
                    whole++;

                }

            }

            Most = Math.Max(Most, whole);

        }

        public void Run(int frames, double seconds = 1 / 60.0, Action? change = null) {

            Array.Clear(Drawn);

            for (var f = 0; f < frames; f++) {

                change?.Invoke();
                Step(seconds);

                if (f == 0) {

                    Most = 0;

                }

            }

        }

        public double3 Ahead(double depth) => Eye - Slice(0).Back * depth;

    }

    [Fact]
    public void AStillViewDrawsNothingUntilTheSunHasTurned() {

        var scene = new Scene();

        scene.Step();
        Assert.Equal([1, 1, 1, 1], scene.Drawn);

        scene.Run(150);
        Assert.Equal([0, 0, 0, 0], scene.Drawn);

        // A quarter texel at a map's half-width is some three seconds of a day.
        scene.Run(600);
        Assert.All(scene.Drawn, n => Assert.InRange(n, 2, 4));
        Assert.Equal(1, scene.Most);

    }

    [Fact]
    public void SwayingPlantsDrawFineMapsMoreOftenThanCoarseOnes() {

        var scene = new Scene();

        scene.Step();
        scene.Run(600, change: () => scene.Swayed += 0.31 / 60);

        Assert.InRange(scene.Drawn[0], 100, 200);
        Assert.InRange(scene.Drawn[1], 40, scene.Drawn[0]);
        Assert.True(scene.Drawn[3] < 10);
        Assert.Equal(1, scene.Most);

    }

    [Fact]
    public void ASlowPanKeepsMapsAndTheirTexels() {

        var scene = new Scene();

        scene.Step();

        var before = scene.Cache.Center(1);
        var (right, up, light) = scene.Cache.Axes(1);

        scene.Run(120, 0, () => {

            scene.Yaw += 0.01;

            AssertCovers(scene);

        });

        Assert.All(scene.Drawn, n => Assert.InRange(n, 0, 40));
        Assert.True(scene.Drawn[1] > 0);

        var moved = scene.Cache.Center(1) - before;
        var texel = scene.Cache.Texel(1);

        Assert.True(moved.Length() > texel);
        Assert.Equal(0, Fraction(double3.Dot(moved, right) / texel), 4);
        Assert.Equal(0, Fraction(double3.Dot(moved, up) / texel), 4);
        Assert.Equal(1, double3.Dot(light, scene.Cache.Axes(1).Light), 9);

    }

    private static double Fraction(double value) => Math.Abs(value - Math.Round(value));

    // Every corner of every slice lies in its map after a step.
    private static void AssertCovers(Scene scene) {

        scene.Step(0);

        for (var i = 0; i < ShadowCache.MaxMaps; i++) {

            var (right, up, light) = scene.Cache.Axes(i);

            foreach (var axis in new[] { right, up, light }) {

                var (low, high) = scene.Slice(i).Along(axis);
                var eye = double3.Dot(scene.Eye - scene.Cache.Center(i), axis);

                Assert.InRange(eye + low, -scene.Cache.Radius(i), scene.Cache.Radius(i));
                Assert.InRange(eye + high, -scene.Cache.Radius(i), scene.Cache.Radius(i));

            }

        }

    }

    [Theory]
    [InlineData(10)]
    [InlineData(100)]
    [InlineData(1000)]
    [InlineData(10000)]
    public void TimeWarpNeverDrawsMoreThanUncachedMaps(double rate) {

        var scene = new Scene();

        scene.Step();
        scene.Run(120, rate / 60);

        Assert.InRange(scene.Drawn[0], 1, 120);
        Assert.All(scene.Drawn[1..], n => Assert.InRange(n, 1, 61));

    }

    [Fact]
    public void ANewChunkIsDrawnWithinAFewFramesOneMapAtATime() {

        var scene = new Scene();

        scene.Step();
        scene.Run(10);
        scene.Stamp = 2;
        scene.Run(8);

        Assert.Equal([1, 1, 1, 1], scene.Drawn);
        Assert.Equal(1, scene.Most);

    }

    [Fact]
    public void TheFloatingOriginMayShiftFreely() {

        var scene = new Scene();

        scene.Step();
        scene.World = new double3(1e6, -2e5, 3e4);
        scene.Run(20);

        Assert.Equal([0, 0, 0, 0], scene.Drawn);

    }

    [Fact]
    public void AMoverIsDrawnOverMapsThatStayAndFollowsAcrossTheirBorder() {

        var scene = new Scene();
        var mover = new Entity(1, 1);

        scene.Objects.Add((mover, scene.Ahead(20)));
        scene.Step();

        Assert.True(scene.Casters.Draws(mover, 0, moving: false));

        // The first move takes it out of the maps that hold it as still; from then on they stay.
        var depth = 20.0;

        void Fly() => scene.Objects[0] = (mover, scene.Ahead(depth += 0.5));

        scene.Run(1, 0, Fly);
        Assert.Equal(1, scene.Drawn[0]);

        scene.Run(20, 0, () => {

            Fly();
            Assert.False(scene.Casters.Draws(mover, 0, moving: false));

        });

        Assert.Equal(0, scene.Drawn[0]);
        Assert.Equal(ShadowAction.Movers, scene.Cache.Action(0));
        Assert.False(scene.Casters.Rect(0).IsEmpty);

        scene.Run(600, 0, Fly);

        Assert.False(scene.Casters.Draws(mover, 0, moving: true));
        Assert.Equal(ShadowAction.Keep, scene.Cache.Action(0));
        Assert.True(scene.Casters.Draws(mover, 2, moving: true));
        Assert.Equal([0, 0, 0, 0], scene.Drawn);

    }

    [Fact]
    public void AMoverAtRestCostsNothingAndIsTakenInAtTheNextDraw() {

        var scene = new Scene();
        var mover = new Entity(1, 1);

        scene.Objects.Add((mover, scene.Ahead(30)));
        scene.Step();
        scene.Objects[0] = (mover, scene.Ahead(31));
        scene.Step();
        scene.Step();

        Assert.Equal(ShadowAction.Keep, scene.Cache.Action(0));
        Assert.True(scene.Casters.Draws(mover, 0, moving: true));

        scene.Run(ShadowCasters.Rest + 1, 0);
        scene.Stamp++;
        scene.Run(8, 0);

        Assert.True(scene.Casters.Draws(mover, 0, moving: false));

    }

    [Fact]
    public void ALostObjectLeavesNoShadow() {

        var scene = new Scene();

        scene.Objects.Add((new Entity(1, 1), scene.Ahead(20)));
        scene.Step();
        scene.Objects.Clear();
        scene.Run(1, 0);

        Assert.Equal(1, scene.Drawn[0]);

    }

    [Fact]
    public void FastFlightFallsBackAndComesToRestAgain() {

        var scene = new Scene();
        var vessel = new Entity(1, 1);

        scene.Objects.Add((vessel, scene.Ahead(75)));
        scene.Step();

        scene.Run(30, 0, () => {

            scene.Eye += new double3(0, 0.5, 0);
            scene.Objects[0] = (vessel, scene.Ahead(75));

        });

        // The view rides along with it in the maps whose texels its speed crosses.
        Assert.Equal(ShadowAction.Live, scene.Cache.Action(0));
        Assert.Equal(ShadowAction.Live, scene.Cache.Action(1));
        Assert.NotEqual(ShadowAction.Live, scene.Cache.Action(3));

        scene.Run(40, 0);

        Assert.Equal(1, scene.Drawn[0]);
        Assert.Equal(1, scene.Most);
        Assert.Equal(ShadowAction.Keep, scene.Cache.Action(0));

    }

    [Fact]
    public void AnotherLightDrawsEverythingAtOnce() {

        var scene = new Scene();

        scene.Step();

        var ground = new GroundFrame(0, doubleQuat.Identity, double3.Zero, scene.Eye);

        scene.Cache.Begin(ground, double3.UnitX, ShadowCache.MaxMaps);

        for (var i = 0; i < ShadowCache.MaxMaps; i++) {

            Assert.False(scene.Cache.Kept(i));

        }

    }

    [Fact]
    public void AFootprintHoldsTheTexelsOfABall() {

        var scene = new Scene();

        scene.Step();

        var (right, _, _) = scene.Cache.Axes(0);
        var texel = scene.Cache.Texel(0);
        var rect = scene.Cache.Footprint(0, scene.Cache.Center(0) + right * (100 * texel), 10 * texel);

        Assert.InRange(rect.X, 1024 + 90 - 4, 1024 + 90);
        Assert.InRange(rect.X + rect.Width, 1024 + 110, 1024 + 110 + 4);
        Assert.InRange(rect.Y, 1024 - 10 - 4, 1024 - 10);
        Assert.True(scene.Cache.Footprint(0, scene.Cache.Center(0) + right * (3000 * texel), 10 * texel).IsEmpty);

    }

}
