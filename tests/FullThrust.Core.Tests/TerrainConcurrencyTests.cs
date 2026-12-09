using System.Diagnostics;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Tests;

// Terrain workers sample shared terrain while tiles stream and evict; these hammer that from many threads under compacting collections.
public class TerrainConcurrencyTests {

    private const int Threads = 8;

    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(3);

    private static readonly CelestialSystem System = TestData.EarthMoon();

    [Fact]
    public void CacheReadersNeverSeeATornTile() {

        var pack = ((BakedTerrain)System.Root.Terrain!).Pack;
        var scratch = new byte[TerrainTilePack.ScratchBytes];
        var heights = new short[pack.Count][];
        var covers = new byte[pack.Count][];

        for (var i = 0; i < pack.Count; i++) {

            heights[i] = new short[TerrainTileFormat.Texels];
            covers[i] = new byte[TerrainTileFormat.Texels];
            pack.ReadHeight(i, heights[i], scratch);
            pack.ReadCover(i, covers[i], scratch);

        }

        // Far fewer slots than tiles, so nearly every lookup evicts a tile another thread may be reading.
        var cache = new TerrainTileCache(pack, Threads + 2);
        var reads = 0L;

        Hammer(thread => {

            var random = new Random(thread);
            var height = new short[TerrainTileFormat.Texels];
            var cover = new byte[TerrainTileFormat.Texels];

            return () => {

                var tile = random.Next(pack.Count);

                while (true) {

                    var entry = cache.Get(tile, out var version);

                    entry.Height.CopyTo(height, 0);
                    entry.Cover.CopyTo(cover, 0);

                    if (entry.IsCurrent(tile, version)) {

                        break;

                    }

                }

                Assert.True(height.AsSpan().SequenceEqual(heights[tile]), $"Torn height read of tile {tile}.");
                Assert.True(cover.AsSpan().SequenceEqual(covers[tile]), $"Torn cover read of tile {tile}.");
                Interlocked.Increment(ref reads);

            };

        });

        Assert.True(cache.Loads > reads / 4, $"Only {cache.Loads} loads for {reads} reads; the test is not evicting.");

    }

    [Theory]
    [InlineData("Earth")]
    [InlineData("Moon")]
    public void ConcurrentSamplesMatchSerialOnes(string body) {

        var terrain = System.Find(body)!.Terrain!;
        var radius = System.Find(body)!.Radius;
        var random = new Random(3);
        var directions = new double3[4096];
        var resolutions = new double[directions.Length];
        var expected = new TerrainSample[directions.Length];

        for (var i = 0; i < directions.Length; i++) {

            directions[i] = double3.Normalize(new double3(random.NextDouble() * 2 - 1, random.NextDouble() * 2 - 1, random.NextDouble() * 2 - 1));
            // From whole-face texels down to metres, so samples move between tile levels and faces.
            resolutions[i] = radius * Math.Pow(2, -random.Next(4, 22));
            expected[i] = terrain.Sample(directions[i], resolutions[i]);

        }

        Hammer(thread => {

            var next = new Random(thread);

            return () => {

                var i = next.Next(directions.Length);
                var sample = terrain.Sample(directions[i], resolutions[i]);

                Assert.Equal(expected[i].Height, sample.Height);
                Assert.Equal(expected[i].Cover, sample.Cover);
                Assert.Equal(expected[i].Ocean, sample.Ocean);

            };

        });

    }

    // Runs each thread's step until the time is up while this thread forces compacting collections, and rethrows the first failure.
    private static void Hammer(Func<int, Action> step) {

        var watch = Stopwatch.StartNew();
        var failure = default(Exception);
        var threads = new Thread[Threads];

        for (var t = 0; t < Threads; t++) {

            var run = step(t);

            threads[t] = new Thread(() => {

                try {

                    while (watch.Elapsed < Duration && Volatile.Read(ref failure) == null) {

                        run();

                    }

                } catch (Exception e) {

                    Interlocked.CompareExchange(ref failure, e, null);

                }

            }) { IsBackground = true };

            threads[t].Start();

        }

        var garbage = new List<byte[]>();

        while (watch.Elapsed < Duration && Volatile.Read(ref failure) == null) {

            garbage.Add(new byte[4096]);

            if (garbage.Count > 2000) {

                garbage.Clear();
                GC.Collect(2, GCCollectionMode.Forced, true, true);

            }

        }

        foreach (var thread in threads) {

            thread.Join();

        }

        if (failure != null) {

            throw new Exception("A terrain thread failed.", failure);

        }

    }

}
