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
    public void PitchRisesOnTheWayInAndFallsOnTheWayOut() {

        Assert.Equal(1, Acoustics.Doppler(0, 0, SoundSpeed), 6);
        Assert.Equal(2, Acoustics.Doppler(SoundSpeed / 2, 0, SoundSpeed), 6);
        Assert.Equal(1 / 1.5, Acoustics.Doppler(-SoundSpeed / 2, 0, SoundSpeed), 6);

        // Side by side at any speed nothing changes, and an ear that outruns the sound hears none.
        Assert.Equal(1, Acoustics.Doppler(100, 100, SoundSpeed), 6);
        Assert.Equal(0, Acoustics.Doppler(0, 400, SoundSpeed));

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
