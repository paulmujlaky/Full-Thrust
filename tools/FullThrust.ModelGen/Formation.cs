using Brutal.Numerics;
using FullThrust.Assets;
using FullThrust.Core.Terrain;

namespace FullThrust.ModelGen;

// Weathered sedimentary rock: hard and soft beds, joints that part them into blocks, runnels and pits, carved as a density field and meshed. A vertex's uv holds its bed's tone and its open sky; the shader lays the texture by position.
public static class Formation {

    private const int Rays = 40;

    // Cells across the widest side of the field, by level of detail.
    private static readonly int[] Cells = [190, 100, 56, 26];

    private readonly record struct Bed(float Top, float Hardness, float Tone);

    // Top is a share of the formation's height; Long, how much longer than wide.
    private readonly record struct Tower(float2 Center, float Radius, float Long, float Top, float Turn);

    private sealed class Field {

        public required float[] Values;
        public required int3 Size;
        public required float3 Origin;
        public required float Step;

        public float At(int x, int y, int z) => Values[(z * Size.Y + y) * Size.X + x];

        public float Sample(float3 p) {

            var q = (p - Origin) / Step;

            q = float3.Min(float3.Max(q, float3.Zero), new float3(Size.X - 1.001f, Size.Y - 1.001f, Size.Z - 1.001f));

            var (x, y, z) = ((int)q.X, (int)q.Y, (int)q.Z);
            var f = q - new float3(x, y, z);

            float Row(int dy, int dz) => float.Lerp(At(x, y + dy, z + dz), At(x + 1, y + dy, z + dz), f.X);

            return float.Lerp(float.Lerp(Row(0, 0), Row(1, 0), f.Y), float.Lerp(Row(0, 1), Row(1, 1), f.Y), f.Z);

        }

        public float3 Outward(float3 p, float reach = 0.75f) {

            var e = reach * Step;

            return -float3.NormalizeOrZero(new float3(

                Sample(p + new float3(e, 0, 0)) - Sample(p - new float3(e, 0, 0)),
                Sample(p + new float3(0, e, 0)) - Sample(p - new float3(0, e, 0)),
                Sample(p + new float3(0, 0, e)) - Sample(p - new float3(0, 0, e))

            ));

        }

    }

    public static ModelData Build(Recipe recipe, string modelsRoot) {

        var height = (float)recipe.Length;
        var width = (float)recipe.Diameter;
        var beds = Beds(recipe.Pattern, height, recipe.Seed);
        var field = Carve(recipe.Pattern, height, width, beds, (uint)recipe.Seed, Cells[recipe.Lod]);
        var mesh = new MeshBuilder();
        var material = TextureSets.Load(mesh, "strata", Path.Combine(modelsRoot, recipe.Materials["rock"]), recipe.MaxTextureSize);

        // Metres a tile covers travel to the game as the one factor nothing else reads there.
        material.OcclusionStrength = 1;
        material.NormalScale = (float)recipe.TileMetres;
        material.Metallic = 0;

        Extract(field, mesh, mesh.AddMaterial(material));

        var model = mesh.Build(recipe.Output);

        model.ComputeBounds();

        if (recipe.Decimate > 0 && model.TriangleCount > recipe.Decimate) {

            Decimator.Reduce(model, recipe.Decimate);
            MeshCooker.Compact(model);

        }

        Parallel.For(0, model.Vertices.Length, i => {

            ref var vertex = ref model.Vertices[i];

            // Wide triangles cannot show what the finest normals describe.
            vertex.Normal = field.Outward(vertex.Position, recipe.Lod switch { 0 => 0.75f, _ => 1 });
            vertex.Uv = new float2(Tone(recipe.Pattern, vertex.Position, beds, (uint)recipe.Seed), Sky(field, vertex.Position, vertex.Normal, 0.4f * MathF.Max(height, width)));

        });

        model.ComputeBounds();

        return model;

    }

    // Thick resistant beds over runs of thin weak ones; the topmost is always hard, or there would be no rock left standing.
    private static List<Bed> Beds(string pattern, float height, int seed) {

        var random = new Random(seed * 7919 + 17);
        var beds = new List<Bed>();
        var top = -0.4f * height;
        var hard = false;

        while (top < 1.3f * height) {

            var thickness = height * (hard ? 0.05f + 0.07f * random.NextSingle() : 0.09f + 0.13f * random.NextSingle());

            // A bed is itself laminated.
            var layers = 1 + random.Next(3);

            for (var i = 0; i < layers; i++) {

                top += thickness / layers;
                beds.Add(new Bed(top, Math.Clamp((hard ? 0.85f : 0.2f) + 0.3f * (random.NextSingle() - 0.5f), 0, 1), Math.Clamp((hard ? 0.12f : 0.7f) + 0.5f * (random.NextSingle() - 0.5f), 0, 1)));

            }

            hard = !hard;

        }

        var cap = pattern switch { "wall" => 0.78f, "hoodoo" => 0.4f, "ledge" or "slab" or "block" => -1, _ => 0.85f };

        for (var i = 0; i < beds.Count; i++) {

            if (beds[i].Top > cap * height) {

                beds[i] = new Bed(beds[i].Top, 0.55f + 0.45f * beds[i].Hardness, 0.35f * beds[i].Tone);

            }

        }

        return beds;

    }

    private static float N(float3 p, float wavelength, uint seed) => (float)LatticeNoise.Gradient(new double3(p.X, p.Y, p.Z) / wavelength, seed);

    private static float Smooth(float a, float b, float x) => (float)Core.Terrain.Noise.SmoothStep(a, b, x);

    // Hardness and tone at a height, eased over the parting between two beds.
    private static (float Hardness, float Tone, float Parting) At(List<Bed> beds, float y) {

        var i = beds.FindIndex(b => b.Top > y);

        if (i <= 0) {

            return i == 0 ? (beds[0].Hardness, beds[0].Tone, 1) : (beds[^1].Hardness, beds[^1].Tone, 1);

        }

        var bed = beds[i];
        var below = beds[i - 1];
        var thickness = bed.Top - below.Top;
        var t = Smooth(0, 0.3f, (y - below.Top) / thickness);
        var edge = MathF.Min(y - below.Top, bed.Top - y);

        return (float.Lerp(below.Hardness, bed.Hardness, t), float.Lerp(below.Tone, bed.Tone, t), edge);

    }

    // The frame the beds lie in: fallen blocks took theirs with them.
    private static float3 Bedding(string pattern, float3 p) {

        if (pattern is not ("slab" or "block")) {

            return p;

        }

        var lean = pattern == "slab" ? 0.38f : 0.16f;
        var (s, c) = MathF.SinCos(lean);

        return new float3(c * p.X + s * p.Y, -s * p.X + c * p.Y, p.Z);

    }

    private static float Tone(string pattern, float3 p, List<Bed> beds, uint seed) {

        var q = Bedding(pattern, p);

        return Math.Clamp(At(beds, q.Y + Fold(q, seed)).Tone + 0.16f * N(q, 1.7f, seed + 51), 0, 1);

    }

    private static float Fold(float3 p, uint seed) => 0.35f * N(new float3(p.X, 0, p.Z), 9, seed + 3) + 0.08f * N(p, 1.6f, seed + 4);

    // Distance inside a box with its edges rounded, positive within.
    private static float Inside(float3 p, float3 half, float round) {

        var d = float3.Abs(p) - half + new float3(round);
        var outside = float3.Max(d, float3.Zero).Length();

        return round - outside - MathF.Min(MathF.Max(d.X, MathF.Max(d.Y, d.Z)), 0);

    }

    // Distance to the nearest joint of an uneven lattice across the ground, and a number of the block's own.
    private static (float Joint, float Block, float Other) Joints(float x, float z, float size, float square, uint seed) {

        var u = x / size;
        var v = z / size;
        var (cx, cz) = ((int)MathF.Floor(u), (int)MathF.Floor(v));
        var nearest = float.MaxValue;
        var second = float.MaxValue;
        var block = 0f;
        var other = 0f;

        for (var j = -1; j <= 1; j++) {

            for (var i = -1; i <= 1; i++) {

                var a = (float)Core.Terrain.Noise.Hash(cx + i, 11, cz + j, seed);
                var b = (float)Core.Terrain.Noise.Hash(cx + i, 12, cz + j, seed);
                var du = cx + i + 0.15f + 0.7f * a - u;
                var dv = cz + j + 0.15f + 0.7f * b - v;

                // The higher the power, the squarer to each other the joints run.
                var d = MathF.Pow(MathF.Pow(MathF.Abs(du), square) + MathF.Pow(MathF.Abs(dv), square), 1 / square);

                if (d < nearest) {

                    second = nearest;
                    nearest = d;
                    block = (float)Core.Terrain.Noise.Hash(cx + i, 13, cz + j, seed);
                    other = (float)Core.Terrain.Noise.Hash(cx + i, 14, cz + j, seed);

                } else if (d < second) {

                    second = d;

                }

            }

        }

        return ((second - nearest) * size * 0.5f, block, other);

    }

    // The greater of two, rounded where they meet.
    private static float Blend(float a, float b, float round) {

        var near = MathF.Max(round - MathF.Abs(a - b), 0);

        return MathF.Max(a, b) + near * near / (4 * round);

    }

    // The stumps of a plateau that a formation is made of, run together or apart, each worn down to its own height.
    private static Tower[] Towers(float width, uint seed) {

        float Draw(int k, int what) => (float)Core.Terrain.Noise.Hash(k, 61, what, seed);

        var count = 2 + (int)(seed % 3);
        var towers = new Tower[count];

        for (var k = 0; k < count; k++) {

            var along = (k + 0.5f) / count - 0.5f + 0.12f * (Draw(k, 1) - 0.5f);
            var radius = width * (0.1f + 0.05f * Draw(k, 2)) * (count == 2 ? 1.15f : 1);

            towers[k] = new Tower(new float2(0.6f * width * along, 0.13f * width * (Draw(k, 3) - 0.5f)), radius, 1 + 0.5f * Draw(k, 4), k == (int)(seed % (uint)count) ? 1 : 0.6f + 0.36f * Draw(k, 5), 1.2f * (Draw(k, 6) - 0.5f));

        }

        return towers;

    }

    // Metres inside the rock, negative outside it.
    private static float Density(string pattern, float3 p, float height, float width, List<Bed> beds, uint seed) {

        var q = Bedding(pattern, p);
        var y = q.Y + Fold(q, seed);
        var (hardness, _, parting) = At(beds, y);

        // Recession of weak beds and the undercut at each parting, in metres.
        var reach = Math.Clamp(0.045f * height, 0.12f, 0.75f);
        var recess = reach * (1.35f * (hardness - 0.6f)) - 0.45f * reach * MathF.Exp(-parting / (0.012f * height + 0.03f));
        var (joint, block, other) = Joints(q.X + 0.5f * N(q, 4, seed + 7), q.Z + 0.5f * N(q, 4, seed + 8), pattern == "wall" ? 0.12f * width : 0.34f * width, pattern == "wall" ? 2 : 3, seed + 9);
        var open = 0.05f + 0.35f * reach * other;
        var crack = -(0.9f * reach + 0.15f) * (1 - Smooth(0.3f * open, open + 0.25f, joint)) * (0.35f + 0.65f * hardness);
        float d;

        switch (pattern) {

            case "wall": {

                var rise = p.Y / height;

                // Water cuts bays into the outline and leaves buttresses between; no two heights are cut quite alike.
                var plan = new float3(p.X, 0.3f * p.Y, p.Z);
                var bay = 0.075f * width * N(plan, 0.27f * width, seed + 22) + 0.045f * width * N(plan, 0.11f * width, seed + 23) + 0.02f * width * N(plan, 0.045f * width, seed + 24);

                // The cliff stands on a skirt of its own weaker beds and rubble, which steepens upwards.
                var skirt = MathF.Pow(1 - MathF.Min(rise / 0.46f, 1), 1.55f);
                var cliff = Smooth(0.26f, 0.46f, rise);

                d = float.MinValue;

                foreach (var tower in Towers(width, seed)) {

                    var (s, c) = MathF.SinCos(tower.Turn);
                    var (dx, dz) = (p.X - tower.Center.X, p.Z - tower.Center.Y);
                    var around = new float2((c * dx + s * dz) / tower.Long, -s * dx + c * dz).Length();

                    // Set back at a bed or two on the way up, and worn round at the brow.
                    var back = 0.022f * width * Smooth(0.6f, 0.64f, rise / tower.Top + 0.1f * N(plan, 0.3f * width, seed + 25)) + 0.05f * p.Y;
                    var side = tower.Radius + 0.17f * width * skirt - back - around + bay;
                    var brow = height * (tower.Top + 0.05f * N(new float3(p.X, 0, p.Z), 0.2f * width, seed + 26) - 0.05f * Smooth(0.5f, 1, around / tower.Radius)) - p.Y;
                    var corner = 0.05f * width;

                    d = Blend(d, -Blend(-side, -brow, corner), 0.035f * width);

                }

                // Rain cuts gullies down the skirt and runnels down the weak beds.
                var runnel = MathF.Abs(N(new float3(p.X, 0.09f * p.Y, p.Z), 0.05f * width, seed + 21));
                var gully = MathF.Abs(N(new float3(p.X, 0.05f * p.Y, p.Z), 0.13f * width, seed + 27));

                d -= 1.1f * reach * (1 - hardness) * (1 - Smooth(0, 0.22f, runnel));
                d -= 1.9f * reach * (1 - Smooth(0, 0.2f, gully)) * (1 - 0.6f * cliff) * (0.25f + 0.75f * Smooth(0, 0.16f, rise));
                recess *= 0.35f + 0.65f * cliff;
                crack *= cliff;

                break;

            }

            case "hoodoo": {

                var neck = 0.4f * height;
                var bend = Smooth(neck - 0.06f * height, neck + 0.02f * height, y);
                var flare = MathF.Pow(1 - Math.Clamp(p.Y / neck, 0, 1), 1.7f);
                var angle = MathF.Atan2(p.Z, p.X);
                var outline = 1 + 0.2f * N(new float3(MathF.Cos(angle), 5, MathF.Sin(angle)), 0.8f, seed + 31) + 0.08f * N(new float3(MathF.Cos(angle), 9 + (y > neck ? 3 * MathF.Floor(y / (0.13f * height)) : 0), MathF.Sin(angle)), 0.35f, seed + 32);
                var stem = width * (0.27f + 0.13f * flare) * outline;
                var cap = 0.47f * width * outline * (1 - 0.16f * Smooth(0.72f, 0.95f, p.Y / height));
                var around = MathF.Pow(MathF.Pow(MathF.Abs(p.X), 3) + MathF.Pow(MathF.Abs(p.Z) * 1.25f, 3), 1 / 3f);

                d = MathF.Min(float.Lerp(stem, cap, bend) - around, height * (0.97f + 0.03f * block) - p.Y);
                recess *= bend;
                crack *= bend;

                break;

            }

            case "ledge": {

                // Beds end one behind the other, each a step with a ragged front.
                var step = MathF.Max(MathF.Floor(y / (0.3f * height)), 0);
                var plan = new float3(p.X, 40 * step, p.Z);
                var back = 0.075f * width * step + 0.2f * width * N(plan, 0.42f * width, seed + 33) + 0.09f * width * N(plan, 0.15f * width, seed + 34) + 0.1f * width * step * (block - 0.4f);

                // The beds dip into the hill, so they break off along one side and run out on the other.
                var around = MathF.Pow(MathF.Pow(MathF.Abs(p.X + 0.05f * width * step), 2.4f) + MathF.Pow(MathF.Abs(p.Z + 0.09f * width * step) * 1.6f, 2.4f), 1 / 2.4f);

                d = MathF.Min(0.47f * width - back - around, height * (0.72f + 0.28f * other) - p.Y - 0.12f * p.Z);

                break;

            }

            default: {

                // A fallen block, thicker at one end, whose lowest corner has sunk in.
                var half = new float3(0.46f * width, (pattern == "slab" ? 0.3f : 0.42f) * height, (pattern == "slab" ? 0.33f : 0.38f) * width);
                var center = new float3(0, 0.37f * height, 0);
                var local = Bedding(pattern, p - center);
                var taper = 1 - 0.22f * (local.X / width) + 0.1f * N(new float3(local.X, 0, local.Z), 0.5f * width, seed + 35);

                d = Inside(local, half * new float3(1, taper, 1 - 0.18f * (local.X / width)), 0.14f * height);
                recess *= 0.6f;
                crack *= 0.55f;

                break;

            }

        }

        // Weathering eats corners and pits the faces; bedding stretches it along the beds.
        var flat = new float3(q.X, 1.9f * q.Y, q.Z);
        var worn = 0.3f * N(flat, 0.21f * height, seed + 41) + 0.17f * N(flat, 0.1f * height, seed + 42) + 0.12f * N(flat, 0.05f * height, seed + 43) + 0.08f * N(flat, 0.026f * height, seed + 45);
        var pits = Smooth(0.25f, 0.6f, N(q, 0.075f * height, seed + 44)) * 0.35f;

        // Faces weather as beds, tops as slabs.
        return d + recess + crack + 1.5f * reach * worn - reach * pits;

    }

    private static Field Carve(string pattern, float height, float width, List<Bed> beds, uint seed, int cells) {

        var reach = new float3(0.62f * width, 0, pattern == "wall" ? 0.45f * width : 0.62f * width);
        var step = MathF.Max(2 * reach.X, 1.15f * height) / cells;

        // Sunk a little, so rock still meets sloping ground.
        var origin = new float3(-reach.X, -0.16f * height, -reach.Z);
        var size = new int3((int)(2 * reach.X / step) + 2, (int)(1.32f * height / step) + 2, (int)(2 * reach.Z / step) + 2);
        var values = new float[size.X * size.Y * size.Z];

        Parallel.For(0, size.Z, z => {

            for (var y = 0; y < size.Y; y++) {

                for (var x = 0; x < size.X; x++) {

                    var edge = x == 0 || y == 0 || z == 0 || x == size.X - 1 || y == size.Y - 1 || z == size.Z - 1;

                    values[(z * size.Y + y) * size.X + x] = edge ? -step : Density(pattern, origin + new float3(x, y, z) * step, height, width, beds, seed);

                }

            }

        });

        KeepStanding(values, size);

        return new Field { Values = values, Size = size, Origin = origin, Step = step };

    }

    // Whatever weathering cut loose from the ground would float.
    private static void KeepStanding(float[] values, int3 size) {

        var kept = new bool[values.Length];
        var open = new Stack<int>();
        var layer = size.X;
        var slice = size.X * size.Y;

        for (var z = 1; z < size.Z - 1; z++) {

            for (var x = 1; x < size.X - 1; x++) {

                var i = z * slice + layer + x;

                if (values[i] > 0) {

                    kept[i] = true;
                    open.Push(i);

                }

            }

        }

        while (open.TryPop(out var i)) {

            foreach (var next in (ReadOnlySpan<int>)[i - 1, i + 1, i - layer, i + layer, i - slice, i + slice]) {

                if (values[next] > 0 && !kept[next]) {

                    kept[next] = true;
                    open.Push(next);

                }

            }

        }

        for (var i = 0; i < values.Length; i++) {

            if (values[i] > 0 && !kept[i]) {

                values[i] = -0.01f;

            }

        }

    }

    // Surface nets: one vertex in every cell the surface crosses, at the mean of its crossings.
    private static void Extract(Field field, MeshBuilder mesh, int material) {

        var size = field.Size;
        var ids = new int[(size.X - 1) * (size.Y - 1) * (size.Z - 1)];
        ReadOnlySpan<int3> corners = [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(1, 1, 0), new(0, 0, 1), new(1, 0, 1), new(0, 1, 1), new(1, 1, 1)];
        ReadOnlySpan<(int A, int B)> edges = [(0, 1), (2, 3), (4, 5), (6, 7), (0, 2), (1, 3), (4, 6), (5, 7), (0, 4), (1, 5), (2, 6), (3, 7)];
        Span<float> values = stackalloc float[8];

        int Id(int x, int y, int z) => (z * (size.Y - 1) + y) * (size.X - 1) + x;

        for (var z = 0; z < size.Z - 1; z++) {

            for (var y = 0; y < size.Y - 1; y++) {

                for (var x = 0; x < size.X - 1; x++) {

                    for (var c = 0; c < 8; c++) {

                        values[c] = field.At(x + corners[c].X, y + corners[c].Y, z + corners[c].Z);

                    }

                    var sum = float3.Zero;
                    var count = 0;

                    foreach (var (a, b) in edges) {

                        if (values[a] > 0 == values[b] > 0) {

                            continue;

                        }

                        var from = new float3(corners[a].X, corners[a].Y, corners[a].Z);
                        var to = new float3(corners[b].X, corners[b].Y, corners[b].Z);

                        sum += float3.Lerp(from, to, values[a] / (values[a] - values[b]));
                        count++;

                    }

                    if (count == 0) {

                        continue;

                    }

                    var position = field.Origin + (new float3(x, y, z) + sum / count) * field.Step;

                    ids[Id(x, y, z)] = (int)mesh.Vertex(new MeshVertex(position, field.Outward(position), float2.Zero));

                }

            }

        }

        void Face(int a, int b, int c, int d, bool turned) {

            var (p, q, r, s) = ((uint)ids[a], (uint)ids[b], (uint)ids[c], (uint)ids[d]);

            if (turned) {

                (q, s) = (s, q);

            }

            mesh.Triangle(p, q, r, material);
            mesh.Triangle(p, r, s, material);

        }

        // The underside is never seen.
        var floor = 2;

        for (var z = 1; z < size.Z - 1; z++) {

            for (var y = floor; y < size.Y - 1; y++) {

                for (var x = 1; x < size.X - 1; x++) {

                    var here = field.At(x, y, z) > 0;

                    if (here != field.At(x + 1, y, z) > 0) {

                        Face(Id(x, y - 1, z - 1), Id(x, y, z - 1), Id(x, y, z), Id(x, y - 1, z), !here);

                    }

                    if (here != field.At(x, y + 1, z) > 0) {

                        Face(Id(x - 1, y, z - 1), Id(x - 1, y, z), Id(x, y, z), Id(x, y, z - 1), !here);

                    }

                    if (here != field.At(x, y, z + 1) > 0) {

                        Face(Id(x - 1, y - 1, z), Id(x, y - 1, z), Id(x, y, z), Id(x - 1, y, z), !here);

                    }

                }

            }

        }

    }

    // Share of the sky, and of light off the ground, that reaches a point past the rock round it.
    private static float Sky(Field field, float3 position, float3 normal, float reach) {

        var open = 0f;
        var start = position + normal * (1.2f * field.Step);

        for (var i = 0; i < Rays; i++) {

            // Cosine-weighted, by adding the normal to points spread evenly on a sphere.
            var z = 1 - 2 * (i + 0.5f) / Rays;
            var (s, c) = MathF.SinCos(i * 2.399963f);
            var ring = MathF.Sqrt(1 - z * z);
            var way = float3.NormalizeOrZero(normal * 1.01f + new float3(ring * c, ring * s, z));
            var clear = 1f;

            for (var t = field.Step; t < reach; t *= 1.35f) {

                if (field.Sample(start + way * t) > 0) {

                    clear = Smooth(0, 1, t / reach);

                    break;

                }

            }

            open += clear;

        }

        return open / Rays;

    }

}
