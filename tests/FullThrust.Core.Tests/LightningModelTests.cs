using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;

namespace FullThrust.Core.Tests;

public class LightningModelTests {

    [Fact]
    public void SpawnGeneratesBranching3DBoltWithinBudget() {

        var model = new LightningModel();
        var start = new double3(0, 4200, 0);
        var end = new double3(400, 0, -250);
        var bolt = model.Spawn(100.0, 42ul, LightningKind.CloudToGround, start, end, double3.UnitY);

        Assert.Single(model.ActiveBolts);
        Assert.InRange(bolt.Segments.Length, 32, LightningBolt.MaxSegments);
        Assert.Contains(bolt.Segments, s => s.BranchLevel == 0);
        Assert.Contains(bolt.Segments, s => s.BranchLevel >= 1);
        Assert.All(bolt.Segments, s => Assert.True(s.EndProgress >= s.StartProgress));

    }

    [Fact]
    public void FlashEnvelopePeaksDuringStrikeAndDecaysToZeroAfterDuration() {

        var model = new LightningModel();
        var bolt = model.Spawn(50.0, 99ul, LightningKind.Intracloud, new double3(0, 5000, 0), new double3(3000, 5200, 1000), double3.UnitY);

        Assert.Equal(0f, bolt.EvaluateFlash(49.5));

        var leaderMid = bolt.EvaluateFlash(50.0 + bolt.LeaderDuration * 0.5, out var leaderProgress, out _);

        Assert.InRange(leaderMid, 0.15f, 0.6f);
        Assert.InRange(leaderProgress, 0.35f, 0.65f);

        var peak = bolt.EvaluateFlash(50.0 + bolt.LeaderDuration + 0.005, out var postProgress, out _);

        Assert.True(peak > 0.7f);
        Assert.Equal(1.0f, postProgress);
        Assert.Equal(0f, bolt.EvaluateFlash(50.0 + bolt.Duration + 0.1));

        model.Prune(50.0 + bolt.Duration + 0.1);
        Assert.Empty(model.ActiveBolts);

    }

    [Fact]
    public void ChannelFollowsTrunkThenBranchesWithinKnotBudget() {

        var model = new LightningModel();
        var bolt = model.Spawn(20.0, 7ul, LightningKind.AnvilCrawler, new double3(0, 9000, 0), new double3(30000, 9000, 0), double3.UnitY);
        var channel = bolt.Channel;

        Assert.InRange(channel.Length, 2, LightningModel.ChannelKnots);
        Assert.False(channel[0].StartsBranch);
        Assert.Equal(0f, channel[0].Progress);

        var trunkEnd = Array.FindIndex(channel, k => k.StartsBranch);
        var trunk = trunkEnd < 0 ? channel : channel[..trunkEnd];

        Assert.Equal(1f, trunk[^1].Progress, 3);

        for (var i = 1; i < trunk.Length; i++) {

            Assert.True(trunk[i].Progress > trunk[i - 1].Progress);

        }

        // Crawlers spread through the canopy: the channel stays within a couple of kilometres of its height while running thirty across.
        Assert.All(channel, k => Assert.InRange(k.Position.Y, 6000.0, 12000.0));

    }

    [Fact]
    public void ActiveBoltCountCapsAtMaxBolts() {

        var model = new LightningModel();

        for (var i = 0; i < LightningModel.MaxBolts + 3; i++) {

            model.Spawn(10.0 + i * 0.02, (ulong)(i + 1), LightningKind.AnvilCrawler, new double3(0, 8000, 0), new double3(4000, 8200, 0), double3.UnitY);

        }

        Assert.Equal(LightningModel.MaxBolts, model.ActiveBolts.Count);

    }

}
