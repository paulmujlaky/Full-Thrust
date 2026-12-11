using System.Text.Json;
using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen;

// Scanned trees made drawable: wood decimated, and the millions of modelled needles or leaves gathered into crossed cards whose texture is rasterised from the scan itself.
public static class TreeScan {

    private const int TileTexels = 128;
    private const int AtlasTiles = 8;
    private const int Supersample = 3;
    private const float LargeCell = 2.2f;

    private static readonly Dictionary<string, CardLibrary> Libraries = [];

    private sealed class CardLibrary {

        public required TextureData Albedo;
        public required TextureData Normal;
        public required TextureData Surface;

        // Atlas tiles by cell size and card orientation: [large ? 1 : 0][cross ? 1 : 0].
        public required List<int>[][] Tiles;

    }

    private sealed class Foliage {

        public readonly List<float3> Positions = [];
        public readonly List<float3> Normals = [];
        public readonly List<float2> Uvs = [];

        // Source texture of each triangle.
        public readonly List<int> Textures = [];

        public int Triangles => Positions.Count / 3;

        public float3 Centroid(int t) => (Positions[t * 3] + Positions[t * 3 + 1] + Positions[t * 3 + 2]) / 3;

        public float Area(int t) => float3.Cross(Positions[t * 3 + 1] - Positions[t * 3], Positions[t * 3 + 2] - Positions[t * 3]).Length() * 0.5f;

    }

    private sealed class Cell {

        public readonly List<int> Triangles = [];

        public float Weight;
        public float3 Center;

        public float3 Major;
        public float3 Middle;
        public float3 Minor;

    }

    public static ModelData Build(Recipe recipe, string modelsRoot) {

        var sourcePath = Path.Combine(modelsRoot, recipe.Source!);
        var source = GltfModelLoader.Load(sourcePath);
        var transforms = TextureTransforms(sourcePath);
        var foliage = new Foliage();
        var wood = new MeshBuilder();
        var woodMaterials = new Dictionary<int, int>();
        var woodTextures = new Dictionary<int, int>();
        var shrunk = SourceModel.Shrink(source.Textures, recipe.MaxTextureSize).Select(texture => Opaque(texture)).ToArray();
        var woodVertices = new List<(uint Index, float3 Position)>();
        var twigEdge = recipe.TwigEdge > 0 ? (float)recipe.TwigEdge / FittedScale(source, recipe) : 0f;

        foreach (var instance in source.Instances) {

            var range = source.Meshes[instance.Mesh];

            if (recipe.KeepMeshes.Count > 0 && !recipe.KeepMeshes.Exists(name => range.Name.Contains(name, StringComparison.OrdinalIgnoreCase))) {

                continue;

            }

            float4x4.Invert(instance.Transform, out var inverse);

            var normalMatrix = float4x4.Transpose(inverse);

            for (var p = range.FirstPrimitive; p < range.FirstPrimitive + range.PrimitiveCount; p++) {

                var primitive = source.Primitives[p];
                var material = source.Materials[primitive.Material];

                if (recipe.DropMaterials.Exists(name => material.Name.Contains(name, StringComparison.OrdinalIgnoreCase))) {

                    continue;

                }

                var transform = transforms.GetValueOrDefault(material.Name, UvTransform.Identity);
                var leafy = recipe.FoliageMaterials.Exists(name => material.Name.Contains(name, StringComparison.OrdinalIgnoreCase));

                if (leafy) {

                    for (var i = primitive.FirstIndex; i + 2 < primitive.FirstIndex + primitive.IndexCount; i += 3) {

                        AddFoliage(foliage, source, i, instance.Transform, normalMatrix, transform, material.BaseColorTexture);

                    }

                    continue;

                }

                if (!woodMaterials.TryGetValue(primitive.Material, out var woodMaterial)) {

                    woodMaterial = wood.AddMaterial(CopyMaterial(material, shrunk, woodTextures, wood));
                    woodMaterials[primitive.Material] = woodMaterial;

                }

                var remap = new Dictionary<uint, uint>();

                for (var i = primitive.FirstIndex; i + 2 < primitive.FirstIndex + primitive.IndexCount; i += 3) {

                    // Twigs thinner than a card resolves are baked into the cards with the leaves they carry.
                    if (twigEdge > 0 && LongestEdge(source, i, instance.Transform) < twigEdge) {

                        AddFoliage(foliage, source, i, instance.Transform, normalMatrix, transform, material.BaseColorTexture);

                        continue;

                    }

                    var corners = new uint[3];

                    for (var k = 0; k < 3; k++) {

                        var index = source.Indices[i + k];

                        if (!remap.TryGetValue(index, out var mapped)) {

                            var vertex = source.Vertices[index];
                            var tangent = float3.TransformNormal(new float3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z), instance.Transform);

                            vertex.Position = float3.Transform(vertex.Position, instance.Transform);
                            vertex.Normal = float3.NormalizeOrZero(float3.TransformNormal(vertex.Normal, normalMatrix));
                            vertex.Tangent = new float4(float3.NormalizeOrZero(tangent), vertex.Tangent.W);
                            vertex.Uv = transform.Apply(vertex.Uv);
                            mapped = wood.Vertex(vertex);
                            remap[index] = mapped;
                            woodVertices.Add((mapped, vertex.Position));

                        }

                        corners[k] = mapped;

                    }

                    wood.Triangle(corners[0], corners[1], corners[2], woodMaterial);

                }

            }

        }

        if (foliage.Triangles == 0 || woodVertices.Count == 0) {

            throw new InvalidDataException($"{recipe.Output}: {recipe.Source} has no wood or no foliage in meshes {string.Join(", ", recipe.KeepMeshes)}.");

        }

        // Stood on the trunk's base and scaled to the recipe's height.
        var low = float.MaxValue;
        var high = float.MinValue;

        foreach (var (_, position) in woodVertices) {

            low = MathF.Min(low, position.Y);
            high = MathF.Max(high, position.Y);

        }

        // Baked twigs count too, so every LOD fits the same tree whatever share of it stays mesh.
        foreach (var position in foliage.Positions) {

            low = MathF.Min(low, position.Y);
            high = MathF.Max(high, position.Y);

        }

        var baseSum = float3.Zero;
        var baseCount = 0;

        foreach (var position in woodVertices.Select(v => v.Position).Concat(foliage.Positions)) {

            if (position.Y < low + 0.03f * (high - low)) {

                baseSum += position;
                baseCount++;

            }

        }

        var origin = new float3(baseSum.X / baseCount, low, baseSum.Z / baseCount);
        var uniform = recipe.Length > 0 ? (float)recipe.Length / (high - low) : 1f;
        var spread = (float)(recipe.Spread > 0 ? recipe.Spread : 1);
        var scale = new float3(uniform * spread, uniform, uniform * spread);
        var woodModel = wood.Build(recipe.Output);

        for (var i = 0; i < woodModel.Vertices.Length; i++) {

            ref var vertex = ref woodModel.Vertices[i];

            vertex.Position = (vertex.Position - origin) * scale;
            vertex.Normal = float3.NormalizeOrZero(vertex.Normal / scale);

        }

        for (var i = 0; i < foliage.Positions.Count; i++) {

            foliage.Positions[i] = (foliage.Positions[i] - origin) * scale;
            foliage.Normals[i] = float3.NormalizeOrZero(foliage.Normals[i] / scale);

        }

        if (recipe.Decimate > 0 && woodModel.TriangleCount > recipe.Decimate) {

            Decimator.Reduce(woodModel, recipe.Decimate);

            // UV seams split vertices and can stall the collapse far above budget; welding them costs a little bark texture along the seams.
            if (woodModel.TriangleCount > recipe.Decimate * 3 / 2) {

                Weld(woodModel);
                Decimator.Reduce(woodModel, recipe.Decimate);

            }

        }

        var cardSize = (float)(recipe.CardSize > 0 ? recipe.CardSize : 0.6);
        var key = recipe.Source + "|" + cardSize + "|" + recipe.TwigEdge;

        if (!Libraries.TryGetValue(key, out var library)) {

            library = BuildLibrary(foliage, cardSize, source.Textures, recipe);
            Libraries[key] = library;

        }

        var mesh = new MeshBuilder();

        mesh.Append(woodModel, float4x4.Identity);

        var tint = recipe.Tint is { Length: >= 3 } t ? new float3((float)t[0], (float)t[1], (float)t[2]) : float3.One;
        var leaves = mesh.AddMaterial(new MaterialData {

            Name = "foliage_scan",
            BaseColor = new float4(tint, 1),
            BaseColorTexture = mesh.AddTexture(Compact(library.Albedo, recipe, false)),
            NormalTexture = mesh.AddTexture(Compact(library.Normal, recipe, true)),
            MetallicRoughnessTexture = mesh.AddTexture(Compact(library.Surface, recipe, true)),
            Metallic = 1,
            Roughness = 1,
            AlphaMode = AlphaMode.Mask,
            AlphaCutoff = 0.4f,
            DoubleSided = true,

        });

        var large = recipe.Lod > 0;
        var cells = Cluster(foliage, cardSize * (large ? LargeCell : 1));
        var crown = CrownCenter(cells);
        var random = new Random(recipe.Seed * 7919 + (large ? 1 : 0));
        var median = Median(cells.Select(c => c.Weight));
        var cards = 0;

        foreach (var cell in cells) {

            // Stray needles too few to fill a card would only show as a floating square.
            if (cell.Weight < 0.08f * median) {

                continue;

            }

            var (majorLow, majorHigh, middleLow, middleHigh, minorLow, minorHigh) = Extents(foliage, cell);
            var outward = float3.NormalizeOrZero((cell.Center - crown) * new float3(1, 0.6f, 1)) + new float3(0, 0.35f, 0);

            outward = float3.NormalizeOrZero(outward);

            // A cell's flat card, and one across it so a tuft seen edge-on still has a face towards the viewer.
            for (var cross = 0; cross < 2; cross++) {

                var side = cross == 0 ? cell.Middle : cell.Minor;
                var sideLow = cross == 0 ? middleLow : minorLow;
                var sideHigh = cross == 0 ? middleHigh : minorHigh;
                var across = MathF.Max(sideHigh - sideLow, 0.45f * (middleHigh - middleLow));
                var middle = (sideLow + sideHigh) * 0.5f;

                sideLow = middle - across * 0.5f;
                sideHigh = middle + across * 0.5f;

                var tiles = library.Tiles[large ? 1 : 0][cross];
                var tile = tiles[random.Next(tiles.Count)];
                var flip = random.Next(2) == 1;

                AddCard(mesh, leaves, cell.Center, cell.Major, side, majorLow, majorHigh, sideLow, sideHigh, tile, flip, outward);
                cards++;

            }

        }

        var model = mesh.Build(recipe.Output);

        model.ComputeBounds();
        Console.WriteLine($"  {cells.Count} cells, {cards} cards, wood {woodModel.TriangleCount} triangles, foliage scan {foliage.Triangles} triangles, scale {uniform:0.###}");

        return model;

    }

    // The distant level reads the atlas at half size; everything but colour with alpha is stored as JPEG to keep the models small.
    private static TextureData Compact(TextureData texture, Recipe recipe, bool lossy) {

        var result = recipe.Lod > 0 ? SourceModel.Shrink([texture], texture.Width / 2)[0] : texture;

        return lossy ? Opaque(result) : result;

    }

    private static TextureData Opaque(TextureData texture) {

        if (texture.Jpeg is not null || texture.Png is not null) {

            return texture;

        }

        var copy = new TextureData { Name = texture.Name, Width = texture.Width, Height = texture.Height, Pixels = texture.Pixels, Srgb = texture.Srgb };

        copy.Jpeg = SourceModel.EncodeJpeg(copy);

        return copy;

    }

    private static void AddFoliage(Foliage foliage, ModelData source, int first, in float4x4 transform, in float4x4 normalMatrix, UvTransform uvTransform, int texture) {

        for (var k = 0; k < 3; k++) {

            var vertex = source.Vertices[source.Indices[first + k]];

            foliage.Positions.Add(float3.Transform(vertex.Position, transform));
            foliage.Normals.Add(float3.NormalizeOrZero(float3.TransformNormal(vertex.Normal, normalMatrix)));
            foliage.Uvs.Add(uvTransform.Apply(vertex.Uv));

        }

        foliage.Textures.Add(texture);

    }

    private static float LongestEdge(ModelData source, int first, in float4x4 transform) {

        var a = float3.Transform(source.Vertices[source.Indices[first]].Position, transform);
        var b = float3.Transform(source.Vertices[source.Indices[first + 1]].Position, transform);
        var c = float3.Transform(source.Vertices[source.Indices[first + 2]].Position, transform);

        return MathF.Max((a - b).Length(), MathF.Max((b - c).Length(), (c - a).Length()));

    }

    // Metres per source unit once the tree is scaled to the recipe's height, from the kept meshes' vertical extent.
    private static float FittedScale(ModelData source, Recipe recipe) {

        var low = float.MaxValue;
        var high = float.MinValue;

        foreach (var instance in source.Instances) {

            var range = source.Meshes[instance.Mesh];

            if (recipe.KeepMeshes.Count > 0 && !recipe.KeepMeshes.Exists(name => range.Name.Contains(name, StringComparison.OrdinalIgnoreCase))) {

                continue;

            }

            for (var p = range.FirstPrimitive; p < range.FirstPrimitive + range.PrimitiveCount; p++) {

                var primitive = source.Primitives[p];

                for (var i = primitive.FirstIndex; i < primitive.FirstIndex + primitive.IndexCount; i += 7) {

                    var y = float3.Transform(source.Vertices[source.Indices[i]].Position, instance.Transform).Y;

                    low = MathF.Min(low, y);
                    high = MathF.Max(high, y);

                }

            }

        }

        return recipe.Length > 0 && high > low ? (float)recipe.Length / (high - low) : 1f;

    }

    private static void Weld(ModelData model) {

        var first = new Dictionary<(int, int, int), uint>();

        for (var i = 0; i < model.Indices.Length; i++) {

            var p = model.Vertices[model.Indices[i]].Position * 2000;
            var key = ((int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z));

            if (!first.TryGetValue(key, out var kept)) {

                kept = model.Indices[i];
                first[key] = kept;

            }

            model.Indices[i] = kept;

        }

        var indices = new List<uint>();

        for (var p = 0; p < model.Primitives.Length; p++) {

            var primitive = model.Primitives[p];
            var start = indices.Count;

            for (var i = primitive.FirstIndex; i + 2 < primitive.FirstIndex + primitive.IndexCount; i += 3) {

                var (a, b, c) = (model.Indices[i], model.Indices[i + 1], model.Indices[i + 2]);

                if (a != b && b != c && a != c) {

                    indices.Add(a);
                    indices.Add(b);
                    indices.Add(c);

                }

            }

            model.Primitives[p] = new PrimitiveData(start, indices.Count - start, primitive.Material);

        }

        model.Indices = indices.ToArray();

    }

    private static MaterialData CopyMaterial(MaterialData m, TextureData[] textures, Dictionary<int, int> remap, MeshBuilder mesh) {

        int Map(int index) {

            if (index < 0) {

                return -1;

            }

            if (!remap.TryGetValue(index, out var mapped)) {

                mapped = mesh.AddTexture(textures[index]);
                remap[index] = mapped;

            }

            return mapped;

        }

        return new MaterialData {

            Name = m.Name,
            BaseColor = m.BaseColor,
            Metallic = m.Metallic,
            Roughness = m.Roughness,
            NormalScale = m.NormalScale,
            BaseColorTexture = Map(m.BaseColorTexture),
            MetallicRoughnessTexture = Map(m.MetallicRoughnessTexture),
            NormalTexture = Map(m.NormalTexture),
            AlphaMode = AlphaMode.Opaque,

        };

    }

    // Cells of a regular grid, weighted by foliage area, each with its principal axes.
    private static List<Cell> Cluster(Foliage foliage, float size) {

        var cells = new Dictionary<(int, int, int), Cell>();

        for (var t = 0; t < foliage.Triangles; t++) {

            var c = foliage.Centroid(t) / size;
            var key = ((int)MathF.Floor(c.X), (int)MathF.Floor(c.Y), (int)MathF.Floor(c.Z));

            if (!cells.TryGetValue(key, out var cell)) {

                cell = new Cell();
                cells[key] = cell;

            }

            cell.Triangles.Add(t);

        }

        foreach (var cell in cells.Values) {

            var weight = 0.0;
            var sum = new double[3];

            foreach (var t in cell.Triangles) {

                var area = foliage.Area(t);
                var c = foliage.Centroid(t);

                weight += area;
                sum[0] += c.X * area;
                sum[1] += c.Y * area;
                sum[2] += c.Z * area;

            }

            weight = Math.Max(weight, 1e-12);

            var mean = new float3((float)(sum[0] / weight), (float)(sum[1] / weight), (float)(sum[2] / weight));
            var covariance = new double[3, 3];

            foreach (var t in cell.Triangles) {

                var d = foliage.Centroid(t) - mean;
                var area = foliage.Area(t);
                var v = new double[] { d.X, d.Y, d.Z };

                for (var i = 0; i < 3; i++) {

                    for (var j = 0; j < 3; j++) {

                        covariance[i, j] += v[i] * v[j] * area;

                    }

                }

            }

            var (major, middle) = PrincipalAxes(covariance);

            cell.Weight = (float)weight;
            cell.Center = mean;
            cell.Major = major;
            cell.Middle = middle;
            cell.Minor = float3.NormalizeOrZero(float3.Cross(major, middle));

        }

        return cells.Values.ToList();

    }

    // Largest and second eigenvectors of a symmetric 3x3 matrix, by Jacobi rotations.
    private static (float3 Major, float3 Middle) PrincipalAxes(double[,] a) {

        var m = (double[,])a.Clone();
        var v = new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };

        for (var sweep = 0; sweep < 24; sweep++) {

            for (var p = 0; p < 2; p++) {

                for (var q = p + 1; q < 3; q++) {

                    if (Math.Abs(m[p, q]) < 1e-15) {

                        continue;

                    }

                    var theta = (m[q, q] - m[p, p]) / (2 * m[p, q]);
                    var t = Math.Sign(theta == 0 ? 1 : theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    var c = 1 / Math.Sqrt(t * t + 1);
                    var s = t * c;

                    for (var k = 0; k < 3; k++) {

                        var mkp = m[k, p];
                        var mkq = m[k, q];

                        m[k, p] = c * mkp - s * mkq;
                        m[k, q] = s * mkp + c * mkq;

                    }

                    for (var k = 0; k < 3; k++) {

                        var mpk = m[p, k];
                        var mqk = m[q, k];

                        m[p, k] = c * mpk - s * mqk;
                        m[q, k] = s * mpk + c * mqk;

                    }

                    for (var k = 0; k < 3; k++) {

                        var vkp = v[k, p];
                        var vkq = v[k, q];

                        v[k, p] = c * vkp - s * vkq;
                        v[k, q] = s * vkp + c * vkq;

                    }

                }

            }

        }

        var order = new[] { 0, 1, 2 }.OrderByDescending(i => m[i, i]).ToArray();
        var major = float3.NormalizeOrZero(new float3((float)v[0, order[0]], (float)v[1, order[0]], (float)v[2, order[0]]));
        var middle = float3.NormalizeOrZero(new float3((float)v[0, order[1]], (float)v[1, order[1]], (float)v[2, order[1]]));

        if (major == float3.Zero || middle == float3.Zero) {

            return (float3.UnitX, float3.UnitZ);

        }

        return (major, middle);

    }

    private static (float, float, float, float, float, float) Extents(Foliage foliage, Cell cell) {

        var low = new float3(float.MaxValue);
        var high = new float3(float.MinValue);

        foreach (var t in cell.Triangles) {

            for (var k = 0; k < 3; k++) {

                var d = foliage.Positions[t * 3 + k] - cell.Center;
                var p = new float3(float3.Dot(d, cell.Major), float3.Dot(d, cell.Middle), float3.Dot(d, cell.Minor));

                low = float3.Min(low, p);
                high = float3.Max(high, p);

            }

        }

        return (low.X, high.X, low.Y, high.Y, low.Z, high.Z);

    }

    private static float3 CrownCenter(List<Cell> cells) {

        var sum = float3.Zero;
        var weight = 0f;

        foreach (var cell in cells) {

            sum += cell.Center * cell.Weight;
            weight += cell.Weight;

        }

        var center = sum / MathF.Max(weight, 1e-6f);

        return new float3(0, center.Y, 0);

    }

    private static float Median(IEnumerable<float> values) {

        var sorted = values.OrderBy(v => v).ToArray();

        return sorted.Length == 0 ? 0 : sorted[sorted.Length / 2];

    }

    private static void AddCard(MeshBuilder mesh, int material, float3 center, float3 u, float3 v, float uLow, float uHigh, float vLow, float vHigh, int tile, bool flip, float3 normal) {

        var tileU = tile % AtlasTiles;
        var tileV = tile / AtlasTiles;
        var inset = 0.5f / TileTexels;
        var u0 = (tileU + inset) / AtlasTiles;
        var u1 = (tileU + 1 - inset) / AtlasTiles;
        var v0 = (tileV + inset) / AtlasTiles;
        var v1 = (tileV + 1 - inset) / AtlasTiles;

        if (flip) {

            (u0, u1) = (u1, u0);

        }

        var tangent = new float4(flip ? -u : u, flip ? -1 : 1);
        var corners = new[] { (uLow, vLow, u0, v0), (uHigh, vLow, u1, v0), (uHigh, vHigh, u1, v1), (uLow, vHigh, u0, v1) };
        var index = new uint[4];

        for (var i = 0; i < 4; i++) {

            var (a, b, tu, tv) = corners[i];

            index[i] = mesh.Vertex(new MeshVertex(center + u * a + v * b, normal, new float2(tu, tv)) { Tangent = tangent });

        }

        mesh.Triangle(index[0], index[1], index[2], material);
        mesh.Triangle(index[0], index[2], index[3], material);

    }

    // Rasterises sample cells of the scan, face-on and across, into an atlas the cards share.
    private static CardLibrary BuildLibrary(Foliage foliage, float cardSize, TextureData[] textures, Recipe recipe) {

        var size = TileTexels * AtlasTiles;
        var albedo = new byte[size * size * 4];
        var normal = new byte[size * size * 4];
        var surface = new byte[size * size * 4];
        var tiles = new[] { new[] { new List<int>(), new List<int>() }, new[] { new List<int>(), new List<int>() } };
        var random = new Random(recipe.Seed * 31 + 17);
        var next = 0;

        // Three quarters of the atlas for card-sized cells, the rest for the distant level's larger ones.
        for (var large = 0; large < 2; large++) {

            var cells = Cluster(foliage, cardSize * (large == 1 ? LargeCell : 1));
            var sorted = cells.OrderBy(c => c.Weight).ToList();
            var candidates = sorted.Skip(sorted.Count * 2 / 5).Take(Math.Max(1, sorted.Count / 2)).ToList();
            var count = large == 0 ? AtlasTiles * AtlasTiles * 3 / 8 : AtlasTiles * AtlasTiles / 8;

            for (var i = 0; i < count; i++) {

                var cell = candidates[random.Next(candidates.Count)];
                var (majorLow, majorHigh, middleLow, middleHigh, minorLow, minorHigh) = Extents(foliage, cell);

                for (var cross = 0; cross < 2; cross++) {

                    var side = cross == 0 ? cell.Middle : cell.Minor;
                    var facing = float3.NormalizeOrZero(float3.Cross(cell.Major, side));
                    var sideLow = cross == 0 ? middleLow : minorLow;
                    var sideHigh = cross == 0 ? middleHigh : minorHigh;
                    var across = MathF.Max(sideHigh - sideLow, 0.45f * (middleHigh - middleLow));
                    var middle = (sideLow + sideHigh) * 0.5f;

                    Rasterise(foliage, cell, textures, cell.Major, side, facing, majorLow, majorHigh, middle - across * 0.5f, middle + across * 0.5f, next, albedo, normal, surface, size);
                    tiles[large][cross].Add(next);
                    next++;

                }

            }

        }

        Dilate(albedo, size);

        return new CardLibrary {

            Albedo = new TextureData { Name = Path.GetFileNameWithoutExtension(recipe.Source) + "_cards_albedo", Width = size, Height = size, Pixels = albedo, Srgb = true },
            Normal = new TextureData { Name = Path.GetFileNameWithoutExtension(recipe.Source) + "_cards_normal", Width = size, Height = size, Pixels = normal, Srgb = false },
            Surface = new TextureData { Name = Path.GetFileNameWithoutExtension(recipe.Source) + "_cards_surface", Width = size, Height = size, Pixels = surface, Srgb = false },
            Tiles = tiles,

        };

    }

    private static void Rasterise(Foliage foliage, Cell cell, TextureData[] textures, float3 u, float3 v, float3 w, float uLow, float uHigh, float vLow, float vHigh, int tile, byte[] albedo, byte[] normal, byte[] surface, int atlasSize) {

        const int side = TileTexels * Supersample;

        var depth = new float[side * side];
        var color = new float3[side * side];
        var facing = new float3[side * side];

        Array.Fill(depth, float.NegativeInfinity);

        var uScale = side / MathF.Max(uHigh - uLow, 1e-4f);
        var vScale = side / MathF.Max(vHigh - vLow, 1e-4f);
        var nearest = float.NegativeInfinity;
        var farthest = float.PositiveInfinity;

        foreach (var t in cell.Triangles) {

            var screen = new float2[3];
            var z = new float[3];

            for (var k = 0; k < 3; k++) {

                var d = foliage.Positions[t * 3 + k] - cell.Center;

                screen[k] = new float2((float3.Dot(d, u) - uLow) * uScale, (float3.Dot(d, v) - vLow) * vScale);
                z[k] = float3.Dot(d, w);

            }

            var area = (screen[1].X - screen[0].X) * (screen[2].Y - screen[0].Y) - (screen[2].X - screen[0].X) * (screen[1].Y - screen[0].Y);

            if (MathF.Abs(area) < 1e-6f) {

                continue;

            }

            var x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(screen[0].X, MathF.Min(screen[1].X, screen[2].X))));
            var x1 = Math.Min(side - 1, (int)MathF.Ceiling(MathF.Max(screen[0].X, MathF.Max(screen[1].X, screen[2].X))));
            var y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(screen[0].Y, MathF.Min(screen[1].Y, screen[2].Y))));
            var y1 = Math.Min(side - 1, (int)MathF.Ceiling(MathF.Max(screen[0].Y, MathF.Max(screen[1].Y, screen[2].Y))));

            for (var y = y0; y <= y1; y++) {

                for (var x = x0; x <= x1; x++) {

                    var p = new float2(x + 0.5f, y + 0.5f);
                    var b0 = ((screen[1].X - p.X) * (screen[2].Y - p.Y) - (screen[2].X - p.X) * (screen[1].Y - p.Y)) / area;
                    var b1 = ((screen[2].X - p.X) * (screen[0].Y - p.Y) - (screen[0].X - p.X) * (screen[2].Y - p.Y)) / area;
                    var b2 = 1 - b0 - b1;

                    if (b0 < 0 || b1 < 0 || b2 < 0) {

                        continue;

                    }

                    var depthHere = b0 * z[0] + b1 * z[1] + b2 * z[2];
                    var index = y * side + x;

                    if (depthHere <= depth[index]) {

                        continue;

                    }

                    var uv = foliage.Uvs[t * 3] * b0 + foliage.Uvs[t * 3 + 1] * b1 + foliage.Uvs[t * 3 + 2] * b2;
                    var texel = Sample(textures[foliage.Textures[t]], uv);

                    // Leaf cards in the source are cut out by their own alpha.
                    if (texel.W < 0.5f) {

                        continue;

                    }

                    var n = float3.NormalizeOrZero(foliage.Normals[t * 3] * b0 + foliage.Normals[t * 3 + 1] * b1 + foliage.Normals[t * 3 + 2] * b2);
                    var local = new float3(float3.Dot(n, u), float3.Dot(n, v), float3.Dot(n, w));

                    depth[index] = depthHere;
                    color[index] = new float3(texel.X, texel.Y, texel.Z);
                    facing[index] = local.Z < 0 ? -local : local;
                    nearest = MathF.Max(nearest, depthHere);
                    farthest = MathF.Min(farthest, depthHere);

                }

            }

        }

        var originX = tile % AtlasTiles * TileTexels;
        var originY = tile / AtlasTiles * TileTexels;
        var spread = MathF.Max(nearest - farthest, 1e-4f);

        for (var y = 0; y < TileTexels; y++) {

            for (var x = 0; x < TileTexels; x++) {

                var covered = 0;
                var sumColor = float3.Zero;
                var sumNormal = float3.Zero;
                var sumDepth = 0f;

                for (var sy = 0; sy < Supersample; sy++) {

                    for (var sx = 0; sx < Supersample; sx++) {

                        var index = (y * Supersample + sy) * side + x * Supersample + sx;

                        if (float.IsNegativeInfinity(depth[index])) {

                            continue;

                        }

                        covered++;
                        sumColor += color[index];
                        sumNormal += facing[index];
                        sumDepth += (depth[index] - farthest) / spread;

                    }

                }

                var o = ((originY + y) * atlasSize + originX + x) * 4;

                if (covered == 0) {

                    normal[o] = 128;
                    normal[o + 1] = 128;
                    normal[o + 2] = 255;
                    normal[o + 3] = 255;
                    surface[o] = 255;
                    surface[o + 1] = 200;
                    surface[o + 3] = 255;

                    continue;

                }

                // Needles are a fraction of a texel wide, so partial coverage is boosted to survive the alpha test.
                var coverage = covered / (float)(Supersample * Supersample);
                var c = sumColor / covered;
                var nrm = float3.NormalizeOrZero(sumNormal);
                var inner = sumDepth / covered;

                albedo[o] = ToByte(c.X);
                albedo[o + 1] = ToByte(c.Y);
                albedo[o + 2] = ToByte(c.Z);
                albedo[o + 3] = ToByte(MathF.Min(1, coverage * 3f));
                normal[o] = ToByte(nrm.X * 0.5f + 0.5f);
                normal[o + 1] = ToByte(nrm.Y * 0.5f + 0.5f);
                normal[o + 2] = ToByte(nrm.Z * 0.5f + 0.5f);
                normal[o + 3] = 255;
                surface[o] = ToByte(0.55f + 0.45f * inner);
                surface[o + 1] = ToByte(0.78f);
                surface[o + 2] = 0;
                surface[o + 3] = 255;

            }

        }

    }

    // sRGB texel values averaged as stored; the texture is decoded RGBA8.
    private static float4 Sample(TextureData texture, float2 uv) {

        var x = (uv.X - MathF.Floor(uv.X)) * texture.Width - 0.5f;
        var y = (uv.Y - MathF.Floor(uv.Y)) * texture.Height - 0.5f;
        var ix = (int)MathF.Floor(x);
        var iy = (int)MathF.Floor(y);
        var fx = x - ix;
        var fy = y - iy;
        var result = float4.Zero;

        for (var k = 0; k < 4; k++) {

            var px = ((ix + (k & 1)) % texture.Width + texture.Width) % texture.Width;
            var py = ((iy + (k >> 1)) % texture.Height + texture.Height) % texture.Height;
            var weight = ((k & 1) == 1 ? fx : 1 - fx) * ((k >> 1) == 1 ? fy : 1 - fy);
            var o = (py * texture.Width + px) * 4;

            result += new float4(texture.Pixels[o], texture.Pixels[o + 1], texture.Pixels[o + 2], texture.Pixels[o + 3]) * (weight / 255f);

        }

        return result;

    }

    // Bleeds colour into empty texels so mip levels do not darken towards the black background.
    private static void Dilate(byte[] pixels, int size) {

        var filled = new bool[size * size];

        for (var i = 0; i < filled.Length; i++) {

            filled[i] = pixels[i * 4 + 3] > 0;

        }

        for (var pass = 0; pass < 8; pass++) {

            var next = (bool[])filled.Clone();

            for (var y = 0; y < size; y++) {

                for (var x = 0; x < size; x++) {

                    var i = y * size + x;

                    if (filled[i]) {

                        continue;

                    }

                    var sum = float3.Zero;
                    var count = 0;

                    for (var k = 0; k < 4; k++) {

                        var nx = x + (k == 0 ? 1 : k == 1 ? -1 : 0);
                        var ny = y + (k == 2 ? 1 : k == 3 ? -1 : 0);

                        if (nx < 0 || ny < 0 || nx >= size || ny >= size || !filled[ny * size + nx]) {

                            continue;

                        }

                        var o = (ny * size + nx) * 4;

                        sum += new float3(pixels[o], pixels[o + 1], pixels[o + 2]);
                        count++;

                    }

                    if (count > 0) {

                        pixels[i * 4] = (byte)(sum.X / count);
                        pixels[i * 4 + 1] = (byte)(sum.Y / count);
                        pixels[i * 4 + 2] = (byte)(sum.Z / count);
                        next[i] = true;

                    }

                }

            }

            filled = next;

        }

    }

    private static byte ToByte(float value) => (byte)Math.Clamp((int)MathF.Round(value * 255), 0, 255);

    private readonly record struct UvTransform(float2 Offset, float2 Scale, float Rotation) {

        public static readonly UvTransform Identity = new(float2.Zero, float2.One, 0);

        public float2 Apply(float2 uv) {

            var s = uv * Scale;
            var c = MathF.Cos(Rotation);
            var n = MathF.Sin(Rotation);

            return new float2(c * s.X + n * s.Y, -n * s.X + c * s.Y) + Offset;

        }

    }

    // KHR_texture_transform on each material's base colour, which the model loader does not apply.
    private static Dictionary<string, UvTransform> TextureTransforms(string path) {

        var result = new Dictionary<string, UvTransform>();

        if (!path.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase)) {

            return result;

        }

        using var document = JsonDocument.Parse(File.ReadAllText(path));

        if (!document.RootElement.TryGetProperty("materials", out var materials)) {

            return result;

        }

        foreach (var material in materials.EnumerateArray()) {

            if (!material.TryGetProperty("name", out var name) || !material.TryGetProperty("pbrMetallicRoughness", out var pbr) || !pbr.TryGetProperty("baseColorTexture", out var texture) || !texture.TryGetProperty("extensions", out var extensions) || !extensions.TryGetProperty("KHR_texture_transform", out var transform)) {

                continue;

            }

            var offset = transform.TryGetProperty("offset", out var o) ? new float2(o[0].GetSingle(), o[1].GetSingle()) : float2.Zero;
            var scale = transform.TryGetProperty("scale", out var s) ? new float2(s[0].GetSingle(), s[1].GetSingle()) : float2.One;
            var rotation = transform.TryGetProperty("rotation", out var r) ? r.GetSingle() : 0;

            result[name.GetString() ?? ""] = new UvTransform(offset, scale, rotation);

        }

        return result;

    }

}
