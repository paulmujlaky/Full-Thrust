using FullThrust.Core.Scatter;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Tests;

public class ScatterTests {

    private const double EarthRadius = 6371000;

    private static ScatterFile File(double spacing = 5, double range = 1000, double density = 200) => new() {

        Species = [

            new ScatterSpeciesData { Name = "pine", Kind = "tree", Variants = [["a.glb", "a-low.glb"], ["b.glb", "b-low.glb"]], LodDistances = [60, 300], Impostor = true },

        ],
        Layers = [

            new ScatterLayerData { Name = "trees", Spacing = spacing, Range = range, Rules = [new ScatterRuleData { Species = "pine", Density = new() { ["NeedleForest"] = density } }] },

        ],

    };

    private static ScatterCatalog Catalog(ScatterFile file) => ScatterCatalog.Build([(0, EarthRadius, file)]);

    [Fact]
    public void BuddyAllocatorSplitsAndMergesBackToOneBlock() {

        var pool = new BuddyAllocator(12, 6);
        var offsets = new List<(int Offset, int Order)>();

        foreach (var count in new[] { 1, 64, 65, 300, 1000, 64, 2000 }) {

            var order = pool.OrderFor(count);
            var offset = pool.Allocate(order);

            Assert.True(offset >= 0, $"no room for {count}");
            Assert.Equal(0, offset % (1 << order));

            foreach (var (other, otherOrder) in offsets) {

                Assert.True(offset + (1 << order) <= other || other + (1 << otherOrder) <= offset, "ranges overlap");

            }

            offsets.Add((offset, order));

        }

        Assert.Equal(-1, pool.Allocate(12));

        foreach (var (offset, order) in offsets) {

            pool.Release(offset, order);

        }

        Assert.Equal(pool.Capacity, pool.Free);
        Assert.Equal(0, pool.Allocate(12));

    }

    [Fact]
    public void CellLevelsRoundToThePowerOfTwoNearestTheSpacing() {

        var level = ScatterCatalog.CellLevelFor(EarthRadius, 5);
        var cell = EarthRadius * Math.PI / 2 / (1L << level);

        Assert.Equal(21, level);
        Assert.InRange(cell, 5 / Math.Sqrt(2), 5 * Math.Sqrt(2));

        var layer = Catalog(File()).Layers[0];

        Assert.Equal(8, ScatterCatalog.CellsPerSide(layer, 18));
        Assert.Equal(512, ScatterCatalog.CellsPerSide(layer, 12));
        Assert.Equal(0, ScatterCatalog.CellsPerSide(layer, 11));
        Assert.Equal(0, ScatterCatalog.CellsPerSide(layer, 22));

    }

    [Fact]
    public void CatalogConvertsDensitiesAndRejectsOverfullCells() {

        var catalog = Catalog(File(density: 300));
        var rule = catalog.Rules[0];

        Assert.Equal(0.03f, rule.CoverDensity[(int)TerrainCover.NeedleForest], 5);
        Assert.Equal(0f, rule.CoverDensity[(int)TerrainCover.Grass]);
        Assert.Equal(2, catalog.Prototypes.Count);
        Assert.Equal(2, catalog.Species[0].PrototypeCount);

        // 5 m cells hold at most one tree each: 400 per hectare.
        Assert.Throws<InvalidDataException>(() => Catalog(File(density: 600)));

    }

    [Fact]
    public void CatalogRejectsUnknownNamesAndMismatchedLods() {

        var file = File();

        file.Layers[0].Rules[0].Species = "oak";
        Assert.Throws<InvalidDataException>(() => Catalog(file));

        file = File();
        file.Layers[0].Rules[0].Density["Forest"] = 10;
        Assert.Throws<InvalidDataException>(() => Catalog(file));

        file = File();
        file.Species[0].Variants[1] = ["b.glb"];
        Assert.Throws<InvalidDataException>(() => Catalog(file));

        file = File();
        file.Species[0].LodDistances = [300, 60];
        Assert.Throws<InvalidDataException>(() => Catalog(file));

    }

    private static ScatterChunk Chunk(int slot, int level, double distance, long version = 1) => new() {

        Slot = slot,
        Version = version,
        Body = 0,
        Node = new TerrainNode(4, level, 1, 1),
        Distance = distance,
        Visible = true,
        Ready = true,

    };

    [Fact]
    public void PlannerPlacesNearChunksFirstWithinItsBudget() {

        var planner = new ScatterPlanner(Catalog(File()), 64, 22, 2) { CellBudget = 2 * 64 * 64 };
        var chunks = new[] { Chunk(0, 15, 500), Chunk(1, 15, 100), Chunk(2, 15, 300), Chunk(3, 15, 5000) };

        planner.Plan(chunks, 1);

        Assert.Equal(2, planner.Generations.Length);
        Assert.Equal(1, planner.Generations[0].Chunk);
        Assert.Equal(2, planner.Generations[1].Chunk);
        Assert.Equal(64, planner.Generations[0].CellsPerSide);
        Assert.Equal(2, planner.Active.Length);

        planner.Plan(chunks, 2);

        Assert.Single(planner.Generations.ToArray());
        Assert.Equal(0, planner.Generations[0].Chunk);
        Assert.Equal(3, planner.Active.Length);

        planner.Plan(chunks, 3);

        Assert.Empty(planner.Generations.ToArray());
        Assert.Equal(3, planner.Active.Length);

    }

    [Fact]
    public void PlannerRegeneratesWhenASlotTakesANewChunkAndRecyclesOnlyAfterFramesInFlight() {

        var planner = new ScatterPlanner(Catalog(File()), 8, 12, 2);
        var chunks = new[] { Chunk(0, 18, 10, 1) };

        planner.Plan(chunks, 1);

        var first = planner.Generations[0].Offset;

        chunks[0] = Chunk(0, 18, 10, 2);
        planner.Plan(chunks, 2);

        Assert.Single(planner.Generations.ToArray());
        Assert.NotEqual(first, planner.Generations[0].Offset);

        var free = planner.PoolFree;

        planner.Plan(chunks, 3);
        planner.Plan(chunks, 4);
        planner.Plan(chunks, 5);

        Assert.Equal(free + 64, planner.PoolFree);

    }

    [Fact]
    public void PlannerEvictsBlocksLeftOutOfRange() {

        var planner = new ScatterPlanner(Catalog(File()), 8, 14, 2) { EvictAfterFrames = 10 };

        planner.Plan([Chunk(0, 15, 100)], 1);

        var used = planner.PoolCapacity - planner.PoolFree;

        Assert.True(used > 0);

        for (var frame = 2; frame < 20; frame++) {

            planner.Plan([Chunk(0, 15, 5000)], frame);

        }

        Assert.Equal(planner.PoolCapacity, planner.PoolFree);

    }

    [Fact]
    public void PlannerGivesGroundOutOfViewOnlyItsReserveAndEvictsItForTheView() {

        var planner = new ScatterPlanner(Catalog(File()), 8, 14, 2);
        var behind = Chunk(1, 15, 200) with { Visible = false };
        var further = Chunk(2, 15, 300) with { Visible = false };

        planner.Plan([Chunk(0, 15, 100), behind, further], 1);

        Assert.Equal(3, planner.Generations.Length);
        Assert.Equal(planner.PoolCapacity / 4, planner.PoolFree);

        var chunks = new[] { Chunk(0, 15, 100), behind, further, Chunk(3, 15, 150), Chunk(4, 15, 160) };
        var placed = new List<int>();

        for (var frame = 2; frame < 12; frame++) {

            planner.Plan(chunks, frame);

            foreach (var generation in planner.Generations) {

                placed.Add(generation.Chunk);

            }

        }

        Assert.Equal([3, 4], placed);
        Assert.Equal(3, planner.Active.Length);
        Assert.Equal(0, planner.Starved);

    }

    [Fact]
    public void PlannerWaitsForChunksFarWiderThanTheLayerRange() {

        var catalog = Catalog(File());
        var layer = catalog.Layers[0];
        var planner = new ScatterPlanner(catalog, 64, 22, 2);
        var fine = layer.CellLevel;

        while (fine > 0 && ScatterCatalog.CellsPerSide(layer, fine - 1) * layer.CellSize <= planner.CoarseChunkRanges * layer.Range) {

            fine--;

        }

        planner.Plan([Chunk(0, fine - 1, 10), Chunk(1, fine, 10)], 1);

        Assert.Single(planner.Generations.ToArray());
        Assert.Equal(1, planner.Generations[0].Chunk);

    }

    [Fact]
    public void PlannerDoesNotAllocatePerFrame() {

        var planner = new ScatterPlanner(Catalog(File()), 256, 22, 2);
        var chunks = new ScatterChunk[200];

        for (var i = 0; i < chunks.Length; i++) {

            chunks[i] = Chunk(i, 15 + i % 4, i * 13);

        }

        for (var frame = 1; frame < 20; frame++) {

            planner.Plan(chunks, frame);

        }

        var before = GC.GetAllocatedBytesForCurrentThread();

        for (var frame = 20; frame < 120; frame++) {

            chunks[frame % chunks.Length].Version++;
            planner.Plan(chunks, frame);

        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

    }

    [Fact]
    public void ShippedScatterFilesValidateAndReferenceExistingModels() {

        var root = Path.Combine(AppContext.BaseDirectory, "data");
        var system = TestData.EarthMoon();
        var sources = new List<(int, double, ScatterFile)>();

        foreach (var body in system.Bodies) {

            if (body.TerrainData is { Scatter.Length: > 0 } data) {

                sources.Add((body.Index, body.Radius, ScatterCatalog.LoadFile(Path.Combine(root, "scatter", data.Scatter))));

            }

        }

        Assert.NotEmpty(sources);

        var catalog = ScatterCatalog.Build(sources);

        foreach (var prototype in catalog.Prototypes) {

            foreach (var model in prototype.Models) {

                Assert.True(System.IO.File.Exists(Path.Combine(root, "models", model)), $"missing scatter model {model}");

            }

        }

    }

}
