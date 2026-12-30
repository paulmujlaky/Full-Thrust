using Brutal.Numerics;
using FullThrust.Core.Rendering;
using FullThrust.Core.Vehicles;

namespace FullThrust.Assets;

// Paints small pictures of models on the processor, lit as in a studio, for lists of things to choose from.
public static class ModelPainter {

    // Part of a picture's key: raise it when the same models come out differently.
    public const string Version = "1";

    // Rows and columns painted for each of the picture's.
    private const int Fine = 3;

    // Share of the picture that is filled, and how many times as long as wide something is drawn at most.
    private const float Filled = 0.92f;
    private const float Longest = 5;

    // Something longer than this many times its width leans, by so many radians.
    private const float LeansFrom = 1.8f;
    private const float Lean = 0.95f;

    private const float Pitch = 0.2f;

    private static readonly float3 Key = float3.Normalize(new float3(-0.55f, 0.65f, 0.6f));
    private static readonly float3 Rim = float3.Normalize(new float3(0.85f, 0.25f, -0.35f));

    private struct Corner {

        public float3 Position;
        public float3 Normal;
        public float2 Uv;

    }

    private sealed record Coat(float3 Color, float Metallic, float Roughness, TextureData? Picture, TextureData? Surface, float Cutoff);

    private sealed class Canvas(int width, int height) {

        public readonly int Width = width;
        public readonly int Height = height;
        public readonly float[] Depth = CreateDepth(width * height);
        public readonly float3[] Color = new float3[width * height];

        private static float[] CreateDepth(int count) {

            var depth = new float[count];

            Array.Fill(depth, float.NegativeInfinity);

            return depth;

        }

    }

    // `turn` is which way round its axis the side to be seen looks. Returns sRGB pixels with their opacity multiplied in.
    public static byte[] Paint(IReadOnlyList<(ModelDefinition Model, double3 Position, doubleQuat Rotation)> pieces, string modelsRoot, double turn, int width, int height) {

        var triangles = new List<(Coat Coat, List<Corner> Corners)>();

        foreach (var (model, position, rotation) in pieces) {

            var place = float4x4.CreateScale(new float3((float)model.Scale.X, (float)model.Scale.Y, (float)model.Scale.Z)) * float4x4.CreateFromQuaternion(new floatQuat((float)rotation.X, (float)rotation.Y, (float)rotation.Z, (float)rotation.W)) * float4x4.CreateTranslation(new float3((float)position.X, (float)position.Y, (float)position.Z));

            foreach (var piece in model.Pieces ?? [new HullPieceData { Model = model.File }]) {

                Add(triangles, piece, place, modelsRoot);

            }

        }

        var canvas = new Canvas(width * Fine, height * Fine);

        Aim(triangles, (float)turn, canvas);

        foreach (var (coat, corners) in triangles) {

            for (var i = 0; i + 2 < corners.Count; i += 3) {

                Raster(canvas, coat, corners[i], corners[i + 1], corners[i + 2]);

            }

        }

        return Shrink(canvas, width, height);

    }

    private static void Add(List<(Coat, List<Corner>)> triangles, HullPieceData piece, in float4x4 place, string modelsRoot) {

        // A plain shape's skin is even enough for its mean to do.
        var shaped = piece.Model is null ? HullShapes.Build(piece, modelsRoot) : null;
        var model = shaped?.Model ?? GltfModelLoader.Load(Path.Combine(modelsRoot, piece.Model!));
        var spin = floatQuat.CreateFromAxisAngle(float3.UnitY, (float)(piece.YawDeg * Math.PI / 180));

        float4x4.Invert(place, out var back);

        var normals = float4x4.Transpose(back);

        var coats = model.Materials.Select(m => {

            var color = new float3(m.BaseColor.X, m.BaseColor.Y, m.BaseColor.Z);

            return new Coat(shaped is not null && m.BaseColorTexture >= 0 ? color * shaped.Textures[m.BaseColorTexture].Mean : color, m.Metallic, shaped is not null && m.MetallicRoughnessTexture >= 0 ? m.Roughness * 0.5f : m.Roughness,
                shaped is null && m.BaseColorTexture >= 0 ? model.Textures[m.BaseColorTexture] : null,
                shaped is null && m.MetallicRoughnessTexture >= 0 ? model.Textures[m.MetallicRoughnessTexture] : null,
                m.AlphaMode == AlphaMode.Opaque ? -1 : m.AlphaCutoff);

        }).ToList();

        foreach (var instance in model.Instances) {

            var mesh = model.Meshes[instance.Mesh];

            float4x4.Invert(instance.Transform, out var inverse);

            var own = float4x4.Transpose(inverse);

            for (var p = mesh.FirstPrimitive; p < mesh.FirstPrimitive + mesh.PrimitiveCount; p++) {

                var primitive = model.Primitives[p];
                var corners = new List<Corner>(primitive.IndexCount);

                for (var i = primitive.FirstIndex; i < primitive.FirstIndex + primitive.IndexCount; i++) {

                    var vertex = model.Vertices[model.Indices[i]];
                    var at = float3.Transform(vertex.Position, instance.Transform);
                    var normal = float3.TransformNormal(vertex.Normal, own);

                    if (piece.Model is not null) {

                        at = new float3(at.X * (float)piece.Wide, HullBuilder.Height(piece, at.Y).Height, at.Z * (float)piece.Wide);

                    }

                    at = spin * at + new float3(0, (float)piece.Y, 0);
                    corners.Add(new Corner { Position = float3.Transform(at, place), Normal = float3.NormalizeOrZero(float3.TransformNormal(spin * normal, normals)), Uv = vertex.Uv });

                }

                triangles.Add((coats[primitive.Material], corners));

            }

        }

    }

    // Turns everything towards the eye and fits it into the picture: x and y in its pixels, z towards the eye.
    private static void Aim(List<(Coat Coat, List<Corner> Corners)> triangles, float turn, Canvas canvas) {

        var (least, most) = Bounds(triangles);
        var middle = (least + most) / 2;
        var size = most - least;
        var wide = MathF.Max(size.X, size.Z);
        var squash = MathF.Min(1, wide * Longest / size.Y);
        var lean = size.Y * squash > wide * LeansFrom ? Lean : 0;

        // Its own side a little off to the left, seen from somewhat above.
        var view = floatQuat.CreateFromAxisAngle(float3.UnitZ, -lean) * floatQuat.CreateFromAxisAngle(float3.UnitX, Pitch) * floatQuat.CreateFromAxisAngle(float3.UnitY, -turn - MathF.PI / 2 - 0.45f);

        Change(c => {

            c.Position = view * ((c.Position - middle) * new float3(1, squash, 1));
            c.Normal = float3.NormalizeOrZero(view * (c.Normal / new float3(1, squash, 1)));

            return c;

        });

        (least, most) = Bounds(triangles);
        middle = (least + most) / 2;
        size = most - least;

        var scale = Filled * MathF.Min(canvas.Width / size.X, canvas.Height / size.Y);

        Change(c => {

            c.Position = new float3(canvas.Width / 2f + (c.Position.X - middle.X) * scale, canvas.Height / 2f - (c.Position.Y - middle.Y) * scale, c.Position.Z);

            return c;

        });

        void Change(Func<Corner, Corner> change) {

            foreach (var (_, corners) in triangles) {

                for (var i = 0; i < corners.Count; i++) {

                    corners[i] = change(corners[i]);

                }

            }

        }

    }

    private static (float3 Least, float3 Most) Bounds(List<(Coat Coat, List<Corner> Corners)> triangles) {

        var (least, most) = (new float3(float.MaxValue), new float3(float.MinValue));

        foreach (var (_, corners) in triangles) {

            foreach (var corner in corners) {

                (least, most) = (float3.Min(least, corner.Position), float3.Max(most, corner.Position));

            }

        }

        return (least, most);

    }

    private static void Raster(Canvas canvas, Coat coat, in Corner a, in Corner b, in Corner c) {

        var (p, q, r) = (a.Position, b.Position, c.Position);
        var area = (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);

        if (MathF.Abs(area) < 1e-6f) {

            return;

        }

        var (left, right) = ((int)MathF.Max(MathF.Min(p.X, MathF.Min(q.X, r.X)), 0), (int)MathF.Min(MathF.Max(p.X, MathF.Max(q.X, r.X)), canvas.Width - 1));
        var (top, bottom) = ((int)MathF.Max(MathF.Min(p.Y, MathF.Min(q.Y, r.Y)), 0), (int)MathF.Min(MathF.Max(p.Y, MathF.Max(q.Y, r.Y)), canvas.Height - 1));

        for (var y = top; y <= bottom; y++) {

            for (var x = left; x <= right; x++) {

                var (px, py) = (x + 0.5f, y + 0.5f);
                var u = ((q.X - px) * (r.Y - py) - (q.Y - py) * (r.X - px)) / area;
                var v = ((r.X - px) * (p.Y - py) - (r.Y - py) * (p.X - px)) / area;
                var w = 1 - u - v;

                if (u < 0 || v < 0 || w < 0) {

                    continue;

                }

                var at = y * canvas.Width + x;
                var depth = p.Z * u + q.Z * v + r.Z * w;

                if (depth <= canvas.Depth[at]) {

                    continue;

                }

                var uv = a.Uv * u + b.Uv * v + c.Uv * w;
                var texel = coat.Picture is { } picture ? Sample(picture, uv) : new float4(1, 1, 1, 1);

                if (texel.W < coat.Cutoff) {

                    continue;

                }

                var surface = coat.Surface is { } rough ? Sample(rough, uv) : new float4(1, 1, 1, 1);
                var normal = float3.NormalizeOrZero(a.Normal * u + b.Normal * v + c.Normal * w);

                canvas.Depth[at] = depth;
                canvas.Color[at] = Light(coat.Color * Linear(texel), normal.Z < 0 ? -normal : normal, coat.Metallic * surface.Z, Math.Clamp(coat.Roughness * surface.Y, 0.08f, 1));

            }

        }

    }

    // A big lamp up at the left, a strip behind at the right, and a pale room all round.
    private static float3 Light(float3 color, float3 normal, float metallic, float rough) {

        var soft = float3.Lerp(new float3(0.20f, 0.21f, 0.23f), new float3(0.62f, 0.64f, 0.68f), normal.Y * 0.5f + 0.5f);
        var diffuse = color * (1 - metallic) * (soft + new float3(1.25f, 1.2f, 1.12f) * MathF.Max(float3.Dot(normal, Key), 0) + new float3(0.5f, 0.55f, 0.65f) * MathF.Max(float3.Dot(normal, Rim), 0));

        var mirrored = normal * (2 * normal.Z) - float3.UnitZ;
        var tight = 2 / MathF.Pow(rough, 3);
        var room = float3.Lerp(new float3(0.10f, 0.105f, 0.115f), new float3(0.85f, 0.87f, 0.92f), Smooth(mirrored.Y * 0.5f + 0.5f));
        var lamps = MathF.Pow(MathF.Max(float3.Dot(mirrored, Key), 0), tight) * MathF.Min(tight * 0.25f, 4) + MathF.Pow(MathF.Max(float3.Dot(mirrored, Rim), 0), tight) * MathF.Min(tight * 0.12f, 2);
        var edge = MathF.Pow(1 - Math.Clamp(normal.Z, 0, 1), 5) * (1 - rough);
        var shine = float3.Lerp(new float3(0.04f), color, metallic);

        return diffuse + (shine + (new float3(1) - shine) * edge) * (room + new float3(lamps));

    }

    private static float Smooth(float share) => share * share * (3 - 2 * share);

    private static float4 Sample(TextureData texture, float2 uv) {

        var x = Math.Clamp((int)((uv.X - MathF.Floor(uv.X)) * texture.Width), 0, texture.Width - 1);
        var y = Math.Clamp((int)((uv.Y - MathF.Floor(uv.Y)) * texture.Height), 0, texture.Height - 1);
        var i = (y * texture.Width + x) * 4;

        return new float4(texture.Pixels[i], texture.Pixels[i + 1], texture.Pixels[i + 2], texture.Pixels[i + 3]) / 255;

    }

    private static float3 Linear(float4 color) => new(MathF.Pow(color.X, 2.2f), MathF.Pow(color.Y, 2.2f), MathF.Pow(color.Z, 2.2f));

    private static byte[] Shrink(Canvas canvas, int width, int height) {

        var pixels = new byte[width * height * 4];

        for (var y = 0; y < height; y++) {

            for (var x = 0; x < width; x++) {

                var (sum, cover) = (float3.Zero, 0f);

                for (var i = 0; i < Fine * Fine; i++) {

                    var at = (y * Fine + i / Fine) * canvas.Width + x * Fine + i % Fine;

                    if (canvas.Depth[at] > float.NegativeInfinity) {

                        var color = canvas.Color[at] * 0.9f;

                        // The brightest is rolled off, so that shine keeps its shape.
                        sum += color * (new float3(1) + color * 0.15f) / (new float3(1) + color * 0.6f);
                        cover++;

                    }

                }

                const float share = 1f / (Fine * Fine);

                byte Shown(float value) => (byte)Math.Clamp(MathF.Pow(Math.Clamp(value * share, 0, 1), 1 / 2.2f) * 255 + 0.5f, 0, 255);

                (pixels[(y * width + x) * 4], pixels[(y * width + x) * 4 + 1], pixels[(y * width + x) * 4 + 2], pixels[(y * width + x) * 4 + 3]) = (Shown(sum.X), Shown(sum.Y), Shown(sum.Z), (byte)(cover * share * 255 + 0.5f));

            }

        }

        return pixels;

    }

}
