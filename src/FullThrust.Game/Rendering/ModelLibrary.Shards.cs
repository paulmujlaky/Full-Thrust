using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Assets;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;

namespace FullThrust.Game.Rendering;

// Stage models cut up into the cells their hulls tear into, each drawn as a model of its own.
public sealed partial class ModelLibrary {

    // Models from here on are pieces of others.
    private const int FirstShard = 1 << 20;

    // Metres no edge is longer than, so that tears run ragged between the triangles; as a share of the stage's radius, and at least.
    private const float EdgeShare = 0.22f;
    private const float LeastEdge = 0.35f;

    // Metres a coarser level of the model may lie off its finest to be cut up in its place.
    private const float ShardError = 0.05f;

    private readonly record struct ShardRun(int Material, int First, int Count);

    private sealed class ShardSet {

        public required GpuModel Source;
        public required MeshVertex[] Points;
        public required Shard[] Cells;

        public BufferEx? Vertices;
        public BufferEx? Indices;
        public int First;

    }

    private sealed class Shard {

        public required ShardSet Set;
        public required ShardRun[] Runs;
        public required float4x4 Local;
        public required float3 Min;
        public required float3 Max;

        public float3 Center => (Min + Max) * 0.5f;
        public float Radius => (Max - Min).Length() * 0.5f;

    }

    private readonly Dictionary<int, Task<ShardSet>> _cutting = [];
    private readonly Dictionary<int, ShardSet> _cut = [];
    private readonly List<Shard?> _shards = [];

    // Starts to cut up the stages of a vehicle, off the main thread.
    public void Shatter(VehicleDefinition vehicle, int[] models) {

        for (var s = 0; s < models.Length; s++) {

            var definition = models[s];

            if ((uint)definition >= (uint)_placements.Length || _placements[definition].Model is null || _cut.ContainsKey(definition) || _cutting.ContainsKey(definition)) {

                continue;

            }

            var placement = _placements[definition];
            var cells = HullShell.Cells(vehicle.Stages[s]);

            _cutting[definition] = Task.Run(() => Cut(placement, cells));

        }

    }

    // The model of one cell of a stage's, or -1 without any. The first to ask waits until it is cut.
    public int ShardOf(int definition, int cell) {

        if (_cutting.Remove(definition, out var task)) {

            var fresh = task.GetAwaiter().GetResult();

            if (fresh.Points.Length > 0 && _placements[definition].Model == fresh.Source) {

                var order = new uint[fresh.Points.Length];

                for (var i = 0; i < order.Length; i++) {

                    order[i] = (uint)i;

                }

                fresh.Vertices = _uploader.CreateDeviceBuffer("Shards.Vertices", fresh.Points.AsSpan(), VkBufferUsageFlags.VertexBufferBit);
                fresh.Indices = _uploader.CreateDeviceBuffer("Shards.Indices", order.AsSpan(), VkBufferUsageFlags.IndexBufferBit);
                _uploader.Flush();

                fresh.First = _shards.Count;
                fresh.Points = [];
                _shards.AddRange(fresh.Cells);
                _cut[definition] = fresh;

            }

        }

        return _cut.TryGetValue(definition, out var set) && cell < set.Cells.Length && set.Cells[cell].Runs.Length > 0 ? FirstShard + set.First + cell : -1;

    }

    private Shard? FindShard(int definition) => definition - FirstShard is >= 0 and var i && i < _shards.Count ? _shards[i] : null;

    // Frees the pieces of models that have gone.
    private void SweepShards() {

        foreach (var (definition, set) in _cut.ToList()) {

            if (_placements[definition].Model == set.Source) {

                continue;

            }

            set.Vertices?.Dispose();
            set.Indices?.Dispose();
            _cut.Remove(definition);

            for (var i = 0; i < set.Cells.Length; i++) {

                _shards[set.First + i] = null;

            }

        }

    }

    private static ShardSet Cut(Placement placement, ShellCell[] cells) {

        var source = placement.Model!;
        var data = source.Data;
        var longest = MathF.Max((float)cells[0].Radius * EdgeShare, LeastEdge);
        var sorted = new Dictionary<int, List<MeshVertex>>[cells.Length];

        for (var c = 0; c < sorted.Length; c++) {

            sorted[c] = [];

        }

        for (var i = 0; i < placement.Locals.Length; i++) {

            var local = placement.Locals[i];
            var range = source.MeshParts[data.Instances[i].Mesh];

            for (var p = range.First; p < range.First + range.Count; p++) {

                var part = source.Parts[p];
                var level = source.Levels[part.FirstLevel];

                for (var l = part.LevelCount - 1; l > 0; l--) {

                    var coarse = source.Levels[part.FirstLevel + l];

                    if (coarse.IndexCount > 0 && coarse.Error * placement.Scales[i] <= ShardError) {

                        level = coarse;
                        break;

                    }

                }

                for (var t = level.FirstIndex; t < level.FirstIndex + level.IndexCount; t += 3) {

                    Split(Moved(data.Vertices[data.Indices[t]], local), Moved(data.Vertices[data.Indices[t + 1]], local), Moved(data.Vertices[data.Indices[t + 2]], local), 0, part.Material);

                }

            }

        }

        void Split(in MeshVertex a, in MeshVertex b, in MeshVertex c, int depth, int material) {

            var (ab, bc, ca) = ((a.Position - b.Position).Length(), (b.Position - c.Position).Length(), (c.Position - a.Position).Length());
            var most = MathF.Max(ab, MathF.Max(bc, ca));

            if (most > longest && depth < 14) {

                if (ab == most) {

                    var middle = Between(a, b);

                    Split(a, middle, c, depth + 1, material);
                    Split(middle, b, c, depth + 1, material);

                } else if (bc == most) {

                    var middle = Between(b, c);

                    Split(a, b, middle, depth + 1, material);
                    Split(a, middle, c, depth + 1, material);

                } else {

                    var middle = Between(c, a);

                    Split(a, b, middle, depth + 1, material);
                    Split(middle, b, c, depth + 1, material);

                }

                return;

            }

            var cell = CellAt(cells, (a.Position + b.Position + c.Position) / 3);

            if (!sorted[cell].TryGetValue(material, out var list)) {

                sorted[cell][material] = list = [];

            }

            list.Add(a);
            list.Add(b);
            list.Add(c);

        }

        var points = new List<MeshVertex>();
        var set = new ShardSet { Source = source, Points = [], Cells = new Shard[cells.Length] };

        for (var c = 0; c < cells.Length; c++) {

            var turn = doubleQuat.Conjugate(VehicleDefinition.AboutAxis(cells[c].Azimuth));
            var local = float4x4.CreateTranslation(SpaceMath.ToFloat(-cells[c].Center)) * float4x4.CreateFromQuaternion(SpaceMath.ToFloat(turn));
            var min = new float3(float.MaxValue);
            var max = new float3(float.MinValue);
            var runs = new List<ShardRun>();

            foreach (var (material, list) in sorted[c]) {

                runs.Add(new ShardRun(material, points.Count, list.Count));

                foreach (var vertex in list) {

                    var place = float3.Transform(vertex.Position, local);

                    min = float3.Min(min, place);
                    max = float3.Max(max, place);

                }

                points.AddRange(list);

            }

            set.Cells[c] = new Shard { Set = set, Runs = [.. runs], Local = local, Min = runs.Count > 0 ? min : float3.Zero, Max = runs.Count > 0 ? max : float3.Zero };

        }

        set.Points = [.. points];

        return set;

    }

    // The cell a point of the stage goes with; its bounds wander, as metal does not tear along a ruler.
    private static int CellAt(ShellCell[] cells, float3 p) {

        var stray = MathF.Sin(p.X * 1.9f + p.Y * 0.8f) + MathF.Sin(p.Z * 2.3f - p.Y * 1.1f) + 0.6f * MathF.Sin((p.X - p.Z) * 4.7f);
        var radius = (float)cells[0].Radius;
        var y = p.Y + stray * 0.09f * radius;
        var angle = Math.Atan2(-p.Z, p.X) + (MathF.Sin(p.Y * 1.7f) + 0.7f * MathF.Sin(p.Y * 4.1f + 1)) * 0.07;
        var row = -1;

        for (var c = 0; c < cells.Length; c++) {

            if (y >= cells[c].Bottom && y < cells[c].Top || c == cells.Length - 1 && y >= cells[c].Top || c == 0 && y < cells[c].Bottom) {

                row = row < 0 || cells[c].Bottom != cells[row].Bottom ? c : row;

                var into = (angle - cells[c].From) % Math.Tau;

                if ((into < 0 ? into + Math.Tau : into) < cells[c].To - cells[c].From) {

                    return c;

                }

            }

        }

        return Math.Max(row, 0);

    }

    private static MeshVertex Moved(MeshVertex vertex, in float4x4 local) {

        var origin = float3.Transform(float3.Zero, local);

        vertex.Normal = float3.Normalize(float3.Transform(vertex.Normal, local) - origin);
        vertex.Tangent = new float4(float3.Transform(vertex.Tangent.XYZ, local) - origin, vertex.Tangent.W);
        vertex.Position = float3.Transform(vertex.Position, local);

        return vertex;

    }

    private static MeshVertex Between(in MeshVertex a, in MeshVertex b) => new() {

        Position = (a.Position + b.Position) * 0.5f,
        Normal = float3.Normalize(a.Normal + b.Normal + new float3(1e-6f)),
        Uv = (a.Uv + b.Uv) * 0.5f,
        Tangent = new float4((a.Tangent.XYZ + b.Tangent.XYZ) * 0.5f, a.Tangent.W),

    };

    private void DrawShard(CommandBuffer cmd, VkPipelineLayout layout, VkPipeline both, VkPipeline cutout, Shard shard, int3 skin, in float4x4 entity, in float4x4 previousEntity, in Frustum frustum, in ViewDetail detail, bool depthOnly, int cascade) {

        var middle = float3.Transform(shard.Center, entity);

        if (shard.Set.Vertices is not { } vertices || shard.Set.Indices is not { } indices || !frustum.Intersects(middle, shard.Radius) || shard.Radius * 2 < detail.Allowance(middle, shard.Radius)) {

            return;

        }

        var source = shard.Set.Source;
        var world = shard.Local * entity;
        var before = shard.Local * previousEntity;

        cmd.BindVertexBuffer(0, vertices.VkBuffer);
        cmd.BindIndexBuffer(indices.VkBuffer, ByteSize.Zero, VkIndexType.UInt32);

        cmd.PushConstants(layout, VkShaderStageFlags.VertexBit, ByteSize.Zero, new MeshPush {

            Model = world,
            Previous0 = new float4(before.X.X, before.Y.X, before.Z.X, before.W.X),
            Previous1 = new float4(before.X.Y, before.Y.Y, before.Z.Y, before.W.Y),
            Previous2 = new float4(before.X.Z, before.Y.Z, before.Z.Z, before.W.Z),

            View = new int4(cascade, skin.X, skin.Y, skin.Z),

        });

        foreach (var run in shard.Runs) {

            var masked = depthOnly && source.Data.Materials[run.Material].AlphaMode == AlphaMode.Mask;

            cmd.BindPipeline(VkPipelineBindPoint.Graphics, masked ? cutout : both);

            if (!depthOnly || masked) {

                cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, layout, 1, source.Sets[run.Material], []);

            }

            cmd.DrawIndexed(run.Count, 1, run.First, 0, 0);

            DrawCalls++;
            Triangles += run.Count / 3;

        }

    }

}
