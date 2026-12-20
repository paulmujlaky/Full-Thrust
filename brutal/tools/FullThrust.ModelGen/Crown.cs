using Brutal.Numerics;

namespace FullThrust.ModelGen;

public enum CrownVolume {

    // Egg-shaped, like an oak or maple grown in the open.
    Ovoid,

    // Wide and low on sprawling limbs, like a live oak.
    Dome,

    // Flat-topped and thin, like an acacia.
    Umbrella,

    // Irregular and flat-topped at the head of a bare trunk, like a mature pine.
    Columnar,

    // From the ground up on several stems, like a shrub.
    Bush,

}

// How a crown fills: its volume, how many growth points, the lumps they bunch into, how branches bend and how many leaf cards each tip carries.
public sealed record CrownForm(CrownVolume Volume, int Attractors, int Puffs, float PuffShare, float Tropism, int ClumpCards);

public struct CrownNode {

    public float3 Position;
    public float3 Direction;
    public int Parent;
    public int Children;

    // The child that carries the most, so a limb continues through it.
    public int Primary;

    // Relative to a tip's; the caller scales it to the trunk.
    public float Radius;

    public bool Trunk;

}

// Space colonisation (Runions et al. 2007): limbs grow toward points scattered through the crown until each point is reached.
public static class CrownSkeleton {

    private const int MaxNodes = 12000;

    // Pipe model: a parent's cross-section carries its children's, with da Vinci's exponent.
    private const float PipeExponent = 2.5f;

    public static List<CrownNode> Grow(Random random, List<CrownNode> seeds, List<float3> attractors, float segment, float tropism) {

        var nodes = new List<CrownNode>(seeds);
        var influence = segment * 9;
        var kill = segment * 1.8f;
        var grid = new Dictionary<(int, int, int), List<int>>();
        var alive = new List<float3>(attractors);
        var pull = new Dictionary<int, (float3 Sum, int Count)>();

        for (var i = 0; i < nodes.Count; i++) {

            Insert(grid, nodes[i].Position, influence, i);

        }

        for (var step = 0; step < 600 && alive.Count > 0 && nodes.Count < MaxNodes; step++) {

            pull.Clear();

            foreach (var point in alive) {

                var nearest = Nearest(grid, nodes, point, influence, influence);

                if (nearest < 0) {

                    continue;

                }

                var toward = float3.NormalizeOrZero(point - nodes[nearest].Position);
                var (sum, count) = pull.GetValueOrDefault(nearest);

                pull[nearest] = (sum + toward, count + 1);

            }

            var grown = 0;

            foreach (var (index, (sum, count)) in pull) {

                var jitter = new float3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * 0.15f;
                var direction = float3.NormalizeOrZero(float3.NormalizeOrZero(sum / count) - float3.UnitY * tropism + jitter);

                if (direction == float3.Zero) {

                    continue;

                }

                var position = nodes[index].Position + direction * segment;

                // Two equal pulls can aim a node back at its own branch; never grow onto an existing node.
                if (Nearest(grid, nodes, position, segment * 0.4f, influence) >= 0) {

                    continue;

                }

                nodes.Add(new CrownNode { Position = position, Direction = direction, Parent = index, Primary = -1 });
                Insert(grid, position, influence, nodes.Count - 1);
                grown++;

            }

            if (grown == 0) {

                break;

            }

            alive.RemoveAll(point => Nearest(grid, nodes, point, kill, influence) >= 0);

        }

        var power = new float[nodes.Count];
        var best = new float[nodes.Count];

        for (var i = nodes.Count - 1; i >= 0; i--) {

            var node = nodes[i];

            if (node.Children == 0) {

                power[i] = 1;

            }

            node.Radius = MathF.Pow(power[i], 1 / PipeExponent);

            if (node.Parent >= 0) {

                var parent = nodes[node.Parent];

                power[node.Parent] += power[i];
                parent.Children++;

                if (power[i] > best[node.Parent]) {

                    best[node.Parent] = power[i];
                    parent.Primary = i;

                }

                nodes[node.Parent] = parent;

            }

            nodes[i] = node;

        }

        return nodes;

    }

    private static (int, int, int) Cell(float3 p, float size) => ((int)MathF.Floor(p.X / size), (int)MathF.Floor(p.Y / size), (int)MathF.Floor(p.Z / size));

    private static void Insert(Dictionary<(int, int, int), List<int>> grid, float3 position, float size, int index) {

        var cell = Cell(position, size);

        if (!grid.TryGetValue(cell, out var list)) {

            grid[cell] = list = [];

        }

        list.Add(index);

    }

    private static int Nearest(Dictionary<(int, int, int), List<int>> grid, List<CrownNode> nodes, float3 point, float within, float size) {

        var (cx, cy, cz) = Cell(point, size);
        var nearest = -1;
        var limit = within * within;

        for (var x = cx - 1; x <= cx + 1; x++) {

            for (var y = cy - 1; y <= cy + 1; y++) {

                for (var z = cz - 1; z <= cz + 1; z++) {

                    if (!grid.TryGetValue((x, y, z), out var list)) {

                        continue;

                    }

                    foreach (var index in list) {

                        var distance = float3.DistanceSquared(point, nodes[index].Position);

                        if (distance < limit) {

                            limit = distance;
                            nearest = index;

                        }

                    }

                }

            }

        }

        return nearest;

    }

}
