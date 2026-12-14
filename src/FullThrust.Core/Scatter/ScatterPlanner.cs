using FullThrust.Core.Terrain;

namespace FullThrust.Core.Scatter;

// A terrain chunk drawn this frame, as the scatter planner sees it.
public struct ScatterChunk {

    // The renderer's slot for the chunk and a counter that changes whenever the slot takes a new chunk.
    public int Slot;
    public long Version;

    public int Body;
    public TerrainNode Node;

    // Camera distance to the chunk's bounding sphere, zero inside it.
    public double Distance;

    // Whether the camera or a shadow cascade can see the chunk with its tallest instances.
    public bool Visible;

    // False while the chunk's own land cover is still streaming in: existing instances stay, new ones wait for it.
    public bool Ready;

}

// Instances to place on the GPU for one chunk and layer.
public struct ScatterGeneration {

    public int Block;
    public int Chunk;
    public int Layer;

    public int Offset;
    public int CellsPerSide;

}

// Placed instances to cull and draw this frame.
public struct ScatterBlock {

    public int Block;
    public int Chunk;
    public int Layer;

    public int Offset;
    public int Capacity;

}

// Decides which chunk and layer pairs need instances, places their ranges in one instance pool and recycles them; allocation free per frame.
public sealed class ScatterPlanner {

    // Generation dispatches per frame at most; the renderer sizes its per-frame tables on this.
    public const int MaxGenerations = 128;

    private readonly ScatterCatalog _catalog;
    private readonly BuddyAllocator _pool;
    private readonly int _framesInFlight;

    private readonly ScatterBody?[] _bodies;
    private readonly BlockState[] _blocks;

    private readonly ScatterGeneration[] _generations;
    private readonly ScatterBlock[] _active;
    private readonly Candidate[] _candidates;
    private readonly Retired[] _retired;

    private int _generationCount;
    private int _activeCount;
    private int _retiredHead;
    private int _retiredCount;

    private struct BlockState {

        public int Offset;
        public int Order;
        public long Version;
        public long LastUsed;

        // The last frame its chunk was in view of the camera or a shadow cascade.
        public long LastSeen;

    }

    private struct Candidate {

        public int Block;
        public int Chunk;
        public int Layer;
        public int Cells;
        public double Distance;
        public bool Visible;

    }

    private struct Retired {

        public int Offset;
        public int Order;
        public long Frame;

    }

    public ScatterPlanner(ScatterCatalog catalog, int slotCount, int capacityOrder, int framesInFlight) {

        _catalog = catalog;
        _framesInFlight = framesInFlight;
        _pool = new BuddyAllocator(capacityOrder, 6);

        var maxBody = catalog.Bodies.Count == 0 ? 0 : catalog.Bodies.Max(b => b.Body) + 1;

        _bodies = new ScatterBody?[maxBody];

        foreach (var body in catalog.Bodies) {

            _bodies[body.Body] = body;

        }

        var blockCount = slotCount * ScatterCatalog.MaxLayersPerBody;

        _blocks = new BlockState[blockCount];
        _generations = new ScatterGeneration[blockCount];
        _active = new ScatterBlock[blockCount];
        _candidates = new Candidate[blockCount];
        _retired = new Retired[blockCount * 4];

        for (var i = 0; i < blockCount; i++) {

            _blocks[i].Offset = -1;

        }

    }

    public int PoolCapacity => _pool.Capacity;

    public int PoolFree => _pool.Free;

    // Cells laid out per frame at most, so a burst of new chunks spreads over a few frames: dropping from orbit to the ground, a budget twice this stalled frames.
    public long CellBudget { get; set; } = 1 << 19;

    // Blocks out of range this many frames give their range back.
    public int EvictAfterFrames { get; set; } = 300;

    // Chunks wider than this many times a layer's range wait for the terrain to split them before they get that layer.
    public double CoarseChunkRanges { get; set; } = 2;

    // Pairs that wanted instances but found no room in the pool this frame.
    public int Starved { get; private set; }

    public int Waiting { get; private set; }

    public ReadOnlySpan<ScatterGeneration> Generations => _generations.AsSpan(0, _generationCount);

    public ReadOnlySpan<ScatterBlock> Active => _active.AsSpan(0, _activeCount);

    public void Plan(ReadOnlySpan<ScatterChunk> chunks, long frame) {

        _generationCount = 0;
        _activeCount = 0;
        Starved = 0;

        ReleaseRetired(frame);

        var candidates = 0;

        for (var i = 0; i < chunks.Length; i++) {

            ref readonly var chunk = ref chunks[i];

            if ((uint)chunk.Body >= (uint)_bodies.Length || _bodies[chunk.Body] is not { } body) {

                continue;

            }

            for (var l = 0; l < body.LayerCount; l++) {

                var layer = _catalog.Layers[body.FirstLayer + l];
                var cells = ScatterCatalog.CellsPerSide(layer, chunk.Node.Level);

                if (cells == 0) {

                    continue;

                }

                var id = chunk.Slot * ScatterCatalog.MaxLayersPerBody + l;
                ref var block = ref _blocks[id];

                if (block.Offset >= 0 && block.Version != chunk.Version) {

                    Retire(ref block, frame);

                }

                if (chunk.Distance > layer.Range) {

                    continue;

                }

                // A chunk far wider than the layer's range is terrain still refining after a fast descent or a jump: filled whole, a few of them took the pool and the cull's threads for ground mostly out of range.
                if (cells * layer.CellSize > CoarseChunkRanges * layer.Range) {

                    continue;

                }

                block.LastUsed = frame;
                block.LastSeen = chunk.Visible ? frame : block.LastSeen;

                if (block.Offset < 0) {

                    if (!chunk.Ready) {

                        continue;

                    }

                    _candidates[candidates++] = new Candidate { Block = id, Chunk = i, Layer = body.FirstLayer + l, Cells = cells, Distance = chunk.Distance, Visible = chunk.Visible };

                } else if (chunk.Visible) {

                    _active[_activeCount++] = new ScatterBlock { Block = id, Chunk = i, Layer = body.FirstLayer + l, Offset = block.Offset, Capacity = 1 << block.Order };

                }

            }

        }

        Waiting = candidates;

        // What is in view first, then nearest first, so the ground before the camera fills before the distance and before what lies behind it.
        _candidates.AsSpan(0, candidates).Sort(static (a, b) => a.Visible != b.Visible ? (a.Visible ? -1 : 1) : a.Distance.CompareTo(b.Distance));

        long spent = 0;
        for (var c = 0; c < candidates; c++) {

            ref readonly var candidate = ref _candidates[c];
            var count = (long)candidate.Cells * candidate.Cells;

            if (spent > 0 && spent + count > CellBudget || _generationCount >= MaxGenerations) {

                break;

            }

            var order = _pool.OrderFor((int)count);

            // Ground out of view is placed only while it leaves the pool its reserve, so it never fills the pool and is evicted again as soon as the view needs room.
            if (!candidate.Visible && _pool.Free - (1 << order) < Reserve) {

                continue;

            }

            var offset = _pool.Allocate(order);

            if (offset < 0) {

                Starved++;

                continue;

            }

            spent += count;
            Waiting--;

            ref var block = ref _blocks[candidate.Block];

            block.Offset = offset;
            block.Order = order;
            block.Version = chunks[candidate.Chunk].Version;

            _generations[_generationCount++] = new ScatterGeneration { Block = candidate.Block, Chunk = candidate.Chunk, Layer = candidate.Layer, Offset = offset, CellsPerSide = candidate.Cells };

            if (chunks[candidate.Chunk].Visible) {

                _active[_activeCount++] = new ScatterBlock { Block = candidate.Block, Chunk = candidate.Chunk, Layer = candidate.Layer, Offset = offset, Capacity = 1 << order };

            }

        }

        Evict(frame);

    }

    // Instances the pool keeps free of ground out of view; below it the pool is short.
    private int Reserve => _pool.Capacity / 4;

    private bool PoolShort => _pool.Free < Reserve;

    // Unused blocks give their ranges back after a while, sooner when the pool runs short; then ground out of view gives its ranges back too, so what lies behind the camera never starves what is before it.
    private void Evict(long frame) {

        var tight = PoolShort || Starved > 0;
        var patience = tight ? _framesInFlight + 1 : EvictAfterFrames;

        for (var i = 0; i < _blocks.Length; i++) {

            ref var block = ref _blocks[i];

            if (block.Offset >= 0 && (block.LastUsed < frame - patience || tight && block.LastSeen < frame - patience)) {

                Retire(ref block, frame);

            }

        }

    }

    // Frames still in flight may read a retired range, so it returns to the pool only once they finish.
    private void Retire(ref BlockState block, long frame) {

        var index = (_retiredHead + _retiredCount) % _retired.Length;

        _retired[index] = new Retired { Offset = block.Offset, Order = block.Order, Frame = frame };
        _retiredCount++;

        block.Offset = -1;
        block.Version = 0;

    }

    private void ReleaseRetired(long frame) {

        while (_retiredCount > 0 && _retired[_retiredHead].Frame < frame - _framesInFlight) {

            ref readonly var retired = ref _retired[_retiredHead];

            _pool.Release(retired.Offset, retired.Order);
            _retiredHead = (_retiredHead + 1) % _retired.Length;
            _retiredCount--;

        }

    }

}
