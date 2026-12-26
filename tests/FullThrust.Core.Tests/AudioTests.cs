using Brutal.Numerics;
using FullThrust.Core.Audio;

namespace FullThrust.Core.Tests;

public class AudioTests {

    private const double SoundSpeed = 340;

    private static string AudioPath => Path.Combine(AppContext.BaseDirectory, "data", "audio");

    private static Emission Moment(double time, double3 position, double3 velocity) => new() { Time = time, Position = position, Velocity = velocity, Mach = velocity.Length() / SoundSpeed };

    // Along x at a steady speed, passing the origin a hundred metres up at ten seconds.
    private static SoundTrail Flyby(double speed, double until) {

        var trail = new SoundTrail();

        for (var t = 0.0; t <= until; t += 0.02) {

            trail.Add(Moment(t, new double3((t - 10) * speed, 100, 0), new double3(speed, 0, 0)));

        }

        return trail;

    }

    [Theory]
    [InlineData(125, 0.00045, 0.1)]
    [InlineData(1000, 0.0047, 0.1)]
    [InlineData(4000, 0.0297, 0.1)]
    public void AirTakesOffWhatTheStandardSays(double frequency, double expected, double share) {

        Assert.InRange(Acoustics.Absorption(frequency, 20, 0.5, 101_325), expected * (1 - share), expected * (1 + share));

    }

    [Fact]
    public void LaunchesAreAsLoudAsMeasured() {

        // The Space Launch System: 39 MN and 202 dB of sound power.
        Assert.InRange(Acoustics.Exhaust(39.1e6, 2600) + 11, 201, 204);

        // Starship at 10 km was some 105 dB.
        var starship = Acoustics.Exhaust(75e6, 3300) + Acoustics.Spread(10_000, 1);

        Assert.InRange(starship, 105, 125);

    }

    [Fact]
    public void BoomsAreAsStrongAsMeasured() {

        // A Falcon booster's, some kilometres up at a little over the speed of sound: a few hundred pascals at most.
        Assert.InRange(Acoustics.Boom(1.2, 47, 4000, 6e4, 1e5), 125, 142);

    }

    [Fact]
    public void SoundTakesItsTime() {

        var trail = new SoundTrail();

        for (var t = 0.0; t <= 20; t += 0.02) {

            trail.Add(Moment(t, new double3(3400, 0, 0), double3.Zero) with { Engines = t < 5 ? -200 : 150 });

        }

        Assert.True(trail.Hear(double3.Zero, 14.9, SoundSpeed, out var before));
        Assert.True(before.Engines < 0);

        Assert.True(trail.Hear(double3.Zero, 15.1, SoundSpeed, out var after));
        Assert.Equal(150, after.Engines, 3);
        Assert.Equal(5.1, after.Time, 2);

    }

    [Fact]
    public void WhatIsHeardLeftFromWhereTheSourceWasThen() {

        var trail = Flyby(200, 12);

        Assert.True(trail.Hear(double3.Zero, 12, SoundSpeed, out var heard));
        Assert.Equal((12 - heard.Time) * SoundSpeed, heard.Position.Length(), 0);
        Assert.True(heard.Position.X < trail.Latest.Position.X);

    }

    [Fact]
    public void NothingIsHeardAheadOfASonicBoom() {

        var trail = new SoundTrail();
        var heardAt = double.NaN;

        for (var t = 0.0; t <= 20; t += 0.02) {

            trail.Add(Moment(t, new double3((t - 10) * 680, 100, 0), new double3(680, 0, 0)));

            if (double.IsNaN(heardAt) && trail.Hear(double3.Zero, t, SoundSpeed, out _)) {

                heardAt = t;

            }

        }

        // The cone of Mach 2 trails by the height over the speed of sound, times the cosine of its angle.
        Assert.Equal(10 + 100 / SoundSpeed * Math.Sqrt(1 - 0.25), heardAt, 1);

    }

    [Fact]
    public void WhatIsGoneFallsSilentOnceItsLastSoundHasPassed() {

        var trail = new SoundTrail();

        for (var t = 0.0; t <= 5; t += 0.02) {

            trail.Add(Moment(t, new double3(3400, 0, 0), double3.Zero));

        }

        Assert.True(trail.Hear(double3.Zero, 14.9, SoundSpeed, out _));
        Assert.False(trail.Hear(double3.Zero, 16, SoundSpeed, out _));

    }

    [Fact]
    public void TrailsForgetWhatIsTooLongAgo() {

        var trail = Flyby(1, 300);

        Assert.Equal(300, trail.Latest.Time, 1);
        Assert.False(trail.Hear(new double3(0, 0, 60_000), 300, SoundSpeed, out _));
        Assert.True(trail.Hear(new double3(0, 0, 20_000), 300, SoundSpeed, out _));

    }

    [Fact]
    public void PitchRisesOnTheWayInAndFallsOnTheWayOut() {

        Assert.Equal(1, Acoustics.Doppler(0, 0, SoundSpeed), 6);
        Assert.Equal(2, Acoustics.Doppler(SoundSpeed / 2, 0, SoundSpeed), 6);
        Assert.Equal(1 / 1.5, Acoustics.Doppler(-SoundSpeed / 2, 0, SoundSpeed), 6);

        // Side by side at any speed nothing changes, and an ear that outruns the sound hears none.
        Assert.Equal(1, Acoustics.Doppler(100, 100, SoundSpeed), 6);
        Assert.Equal(0, Acoustics.Doppler(0, 400, SoundSpeed));

    }

    [Fact]
    public void TheLoudestSoundSinksTheOthers() {

        var ear = new Ear();

        for (var i = 0; i < 200; i++) {

            ear.Update(45, 0.02);

        }

        var alone = ear.Hear(42);

        for (var i = 0; i < 50; i++) {

            ear.Update(150, 0.02);

        }

        Assert.True(ear.Hear(150) > -16);
        Assert.True(ear.Hear(42) < Ear.Inaudible);
        Assert.True(alone > -45);

        // And they come back a while after it has gone.
        for (var i = 0; i < 1000; i++) {

            ear.Update(45, 0.02);

        }

        Assert.Equal(alone, ear.Hear(42), 1);

    }

    [Fact]
    public void EngineLayersCoverEveryDistance() {

        var bank = SoundBank.LoadFile(Path.Combine(AudioPath, "sounds.json"));

        foreach (var engine in bank.Engines) {

            foreach (var lit in (ReadOnlySpan<double>)[1, 3, 5, 9, 13, 33]) {

                for (var distance = 5.0; distance < 50_000; distance *= 1.3) {

                    Assert.True(engine.Layers.Sum(l => l.Share(lit, distance)) > 0.3, $"{engine.For[0]} with {lit} lit is not heard at {distance:F0} m.");

                }

            }

        }

    }

    [Fact]
    public void EveryEngineHasASoundOfItsOwn() {

        var bank = SoundBank.LoadFile(Path.Combine(AudioPath, "sounds.json"));

        foreach (var engine in TestData.Catalog.Vehicles.SelectMany(v => TestData.Vehicle(v.Id).Engines).Select(e => e.Engine.Data).DistinctBy(e => e.Id)) {

            Assert.Contains(bank.Engines, e => e.For.Contains(engine.Id) || e.For.Contains(engine.Exhaust));

        }

    }

    private static MusicBook Music() => MusicBook.LoadFile(Path.Combine(AudioPath, "music.json"));

    [Theory]
    [InlineData("countdown", 17.5)]
    [InlineData("countdown", 11)]
    [InlineData("staging", 60)]
    [InlineData("staging", 20)]
    [InlineData("landing", 75)]
    [InlineData("landing", 20)]
    public void MusicBreaksOnTheMomentItLeadsUpTo(string moment, double until) {

        for (var seed = 0; seed < 40; seed++) {

            var book = Music();
            var score = new Score(book, new Random(seed));
            var left = until;

            for (; left > 0; left -= 0.02) {

                score.Update(moment, left, double.NaN, 0.02);

            }

            var track = book.Find(score.Track!)!;

            Assert.Contains(track.Rises, r => Math.Abs(r - score.At) < 0.1);

        }

    }

    [Fact]
    public void MusicMovesByWholeBarsWhenALandingComesSooner() {

        var moved = 0;

        for (var seed = 0; seed < 40; seed++) {

            var book = Music();
            var score = new Score(book, new Random(seed));
            var left = 45.0;
            var plays = 0;

            for (var t = 0.0; left > 0; t += 0.02, left -= 0.02) {

                // On the way there it turns out to be eight seconds nearer.
                left -= Math.Abs(t - 20) < 0.01 ? 8 : 0;
                plays += score.Update("landing", left, double.NaN, 0.02) is { Track: not null } ? 1 : 0;

            }

            var track = book.Find(score.Track!)!;

            Assert.InRange(plays, 1, 2);
            Assert.Contains(track.Rises, r => Math.Abs(r - score.At) < 4 * 60 / track.Bpm);

            moved += plays - 1;

        }

        Assert.True(moved > 0);

    }

    [Fact]
    public void TheMenuTrackPlaysOnForAWhileInTheHangar() {

        var book = Music();

        book.Find("main-menu-01")!.Starts = [0];

        var score = new Score(book, new Random(2));

        void Pass(string moment, double seconds) {

            for (var t = 0.0; t < seconds; t += 0.02) {

                score.Update(moment, double.NaN, double.NaN, 0.02);

            }

        }

        Pass("menu", 20);
        Pass("planning", 40);

        Assert.Equal("main-menu-01", score.Track);

        Pass("menu", 60);

        Assert.Equal("main-menu-01", score.Track);
        Assert.InRange(score.At, 118, 121);

        Pass("planning", 125);

        Assert.NotEqual("main-menu-01", score.Track);

    }

    [Fact]
    public void MoreEnginesAndThinnerAirSoundDeeper() {

        var one = ExhaustTone.Peak(2800, 0.93, 1, 101_325);
        var nine = ExhaustTone.Peak(2800, 0.93, 9, 101_325);

        Assert.True(nine < one);
        Assert.True(ExhaustTone.Peak(2800, 0.93, 9, 1000) < nine);

        Assert.True(ExhaustTone.Shift(0, nine, one) > 0);
        Assert.True(ExhaustTone.Shift(2, nine, one) < 0);
        Assert.Equal(0, ExhaustTone.Shift(1, nine, nine));

    }

    [Fact]
    public void MusicNeverLeavesItsElement() {

        var book = Music();
        var moments = book.Moments.Where(m => m.Value.Tracks.Contains("main-menu-01")).Select(m => m.Key);

        Assert.Equal(["menu"], moments);
        Assert.DoesNotContain(book.Moments["countdown"].Tracks.Concat(book.Moments["ascent"].Tracks), t => t.StartsWith("misc") || t.StartsWith("coast"));

    }

    [Fact]
    public void MusicLeavesSilencesAndTakesTurns() {

        var score = new Score(Music(), new Random(1));
        var played = new List<string>();
        var silent = 0.0;

        for (var t = 0.0; t < 3000; t += 0.05) {

            if (score.Update("space", double.NaN, double.NaN, 0.05) is { Track: { } track }) {

                played.Add(track);

            }

            silent += score.Track is null ? 0.05 : 0;

        }

        Assert.True(played.Count > 4);
        Assert.InRange(silent, 150, 1200);
        Assert.All(played.Zip(played.Skip(1)), p => Assert.NotEqual(p.First, p.Second));

    }

    [Theory]
    [InlineData("countdown", 20, 5)]
    [InlineData("countdown", 11, 5)]
    [InlineData("staging", 50, 6)]
    [InlineData("landing", 60, 6)]
    public void EveryFlightBreaksToSomethingElse(string moment, double until, int least) {

        for (var seed = 0; seed < 10; seed++) {

            var memory = new MusicMemory();
            var breaks = new List<(string?, double)>();

            for (var flight = 0; flight < 8; flight++) {

                // Each in a game started anew.
                var score = new Score(Music(), new Random(seed * 100 + flight), memory);

                for (var left = until; left > 0; left -= 0.02) {

                    score.Update(moment, left, double.NaN, 0.02);

                }

                breaks.Add((score.Track, Math.Round(score.At)));

            }

            Assert.All(breaks.Zip(breaks.Skip(1)), b => Assert.NotEqual(b.First.Item1, b.Second.Item1));
            Assert.True(breaks.Distinct().Count() >= least);

        }

    }

    [Fact]
    public void WhatWasHeardIsRememberedBetweenGames() {

        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var memory = new MusicMemory();

        memory.Note("mission-01", 40, 5);
        memory.SaveFile(path);

        var loaded = MusicMemory.LoadFile(path);

        File.Delete(path);

        Assert.Equal(0, loaded.Freshness("mission-01", 30, 50));
        Assert.True(loaded.Freshness("mission-01", 200, 230) > 0);
        Assert.Equal(1, loaded.Freshness("mission-02", 30, 50));
        Assert.Equal(1, MusicMemory.LoadFile(path).Freshness("mission-01", 30, 50));

    }

    [Fact]
    public void MusicOfTheCountdownCarriesOnIntoTheAscent() {

        var score = new Score(Music(), new Random(5));

        for (var left = 20.0; left > 0; left -= 0.02) {

            score.Update("countdown", left, double.NaN, 0.02);

        }

        Assert.NotNull(score.Track);
        Assert.Null(score.Update("ascent", double.NaN, double.NaN, 0.02));
        Assert.NotNull(score.Track);

        // A loss cuts it at once.
        Assert.True(score.Update("lost", double.NaN, double.NaN, 0.02) is { Track: null, FadeOut: < 4 });

    }

    [Fact]
    public void MusicDiesAwayAheadOfTheEndOfAMoment() {

        var score = new Score(Music(), new Random(3));

        for (var t = 0.0; t < 60; t += 0.02) {

            score.Update("ascent", double.NaN, double.NaN, 0.02);

        }

        Assert.NotNull(score.Track);

        var faded = double.NaN;

        for (var left = 30.0; left > 0; left -= 0.02) {

            if (score.Update("ascent", double.NaN, left, 0.02) is { Track: null } cue) {

                Assert.True(cue.FadeOut <= left + 0.1);
                faded = left;

            }

        }

        Assert.InRange(faded, 10, 20);
        Assert.Null(score.Track);

    }

    [Theory]
    [InlineData("ascent", "staging", 50)]
    [InlineData("return", "landing", 60)]
    public void WhatPlaysMakesWayBeforeABuildUp(string before, string moment, double lead) {

        for (var seed = 0; seed < 40; seed++) {

            var score = new Score(Music(), new Random(seed));

            for (var t = 0.0; t < 40; t += 0.02) {

                score.Update(before, double.NaN, double.NaN, 0.02);

            }

            for (var left = lead; left > 0; left -= 0.02) {

                // Nothing has to be crossed over in a hurry.
                Assert.False(score.Update(moment, left, double.NaN, 0.02) is { Track: not null, FadeOut: > 0 });

            }

        }

    }

    [Fact]
    public void MusicDoesWithoutWhatIsMissing() {

        var book = Music();

        book.Keep(_ => false);

        var score = new Score(book, new Random(1));

        foreach (var moment in book.Moments.Keys) {

            for (var i = 0; i < 600; i++) {

                Assert.Null(score.Update(moment, 10, double.NaN, 0.1));

            }

        }

    }

}
