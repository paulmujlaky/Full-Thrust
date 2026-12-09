using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen;

// Procedural foliage cards, bark and blade gradients. Each style always draws the same pixels, so every variant shares its textures.
public static class PlantTextures {

    private const int CardSize = 256;

    // Foliage card: the twig enters at the bottom centre and the spray reaches the top edge.
    public static TextureData Foliage(string style) {

        var canvas = new Canvas(CardSize, style.Aggregate(17, (h, c) => h * 31 + c) & 0x7FFF);

        switch (style) {

            case "needle-tuft":
                NeedleTufts(canvas, new float3(0.20f, 0.30f, 0.12f), 5, 0.42f);
                break;

            case "needle-tuft-sparse":
                NeedleTufts(canvas, new float3(0.21f, 0.31f, 0.11f), 3, 0.48f);
                break;

            case "spruce-spray":
                Spray(canvas, new float3(0.09f, 0.17f, 0.10f), 0.035f, 0.012f, 7, 0.9f);
                break;

            case "fir-spray":
                Spray(canvas, new float3(0.07f, 0.15f, 0.09f), 0.03f, 0.014f, 8, 0.95f);
                break;

            case "oak-small":
                LeafSpray(canvas, new float3(0.11f, 0.17f, 0.07f), 0.05f, 0.024f, 320, 0.12f);
                break;

            case "broadleaf":
                LeafSpray(canvas, new float3(0.14f, 0.24f, 0.07f), 0.075f, 0.036f, 150, 0.14f);
                break;

            case "broadleaf-large":
                LeafSpray(canvas, new float3(0.10f, 0.21f, 0.06f), 0.13f, 0.055f, 56, 0.12f);
                break;

            case "leaflet":
                LeafSpray(canvas, new float3(0.15f, 0.21f, 0.08f), 0.024f, 0.011f, 560, 0.16f);
                break;

            case "myrtle":
                LeafSpray(canvas, new float3(0.10f, 0.18f, 0.08f), 0.055f, 0.018f, 240, 0.1f);
                break;

            case "dwarf":
                LeafSpray(canvas, new float3(0.17f, 0.17f, 0.07f), 0.028f, 0.016f, 260, 0.25f);
                break;

            case "thorn":
                LeafSpray(canvas, new float3(0.16f, 0.19f, 0.08f), 0.02f, 0.009f, 300, 0.2f);
                break;

            case "palm-fan":
                Fan(canvas, new float3(0.15f, 0.24f, 0.09f), 34, 1.0f);
                break;

            case "palm-fan-dead":
                Fan(canvas, new float3(0.36f, 0.27f, 0.14f), 30, 0.85f);
                break;

            case "palmetto":
                Fan(canvas, new float3(0.17f, 0.26f, 0.12f), 26, 0.95f);
                break;

            default:
                throw new InvalidDataException($"Unknown foliage style '{style}'.");

        }

        // Painted colours read well on the card; measured leaf albedo is about half of them.
        return canvas.Texture("foliage_" + style, 0.55f);

    }

    // Bark wrapping once around a stem: u runs around, v along one metre-ish repeat.
    public static (TextureData Color, TextureData Normal) Bark(string style) {

        const int Width = 128;
        const int Height = 256;
        var texture = new TextureBuilder(Width, Height);

        var (color, depth, plates, roughness) = style switch {

            "pine" => (new float3(0.17f, 0.085f, 0.05f), 0.012f, 4, 0.9f),
            "oak" => (new float3(0.075f, 0.065f, 0.055f), 0.018f, 9, 0.93f),
            "spruce" => (new float3(0.09f, 0.07f, 0.055f), 0.006f, 14, 0.9f),
            "smooth" => (new float3(0.19f, 0.18f, 0.16f), 0.002f, 3, 0.8f),
            "palm" => (new float3(0.16f, 0.14f, 0.11f), 0.014f, 6, 0.92f),
            "shrub" => (new float3(0.11f, 0.09f, 0.07f), 0.004f, 7, 0.9f),
            "stalk" => (new float3(0.16f, 0.2f, 0.08f), 0.001f, 2, 0.75f),
            _ => throw new InvalidDataException($"Unknown bark style '{style}'."),

        };

        var seed = style.Length * 131;

        texture.Paint((u, v, t) => {

            var fissure = Noise.Fbm(u, v * 0.5f, plates, 4, seed);
            var fine = Noise.Fbm(u, v, plates * 4, 3, seed + 13);
            var ridges = style == "palm" ? MathF.Abs(MathF.Sin((u * 6 + v * 7) * MathF.PI)) * MathF.Abs(MathF.Sin((u * 6 - v * 7) * MathF.PI)) : 0;
            var crack = Math.Clamp((fissure - 0.42f) * 4, 0, 1);
            var lift = crack * 0.8f + fine * 0.2f + ridges * 0.6f;

            t.Height = lift * depth;
            t.Color = color * (0.55f + 0.6f * lift) * (0.9f + 0.2f * fine);
            t.Roughness = roughness;
            t.Metallic = 0;
            t.Occlusion = 0.6f + 0.4f * lift;

        });

        return (texture.BaseColor("bark_" + style), texture.Normal("bark_" + style + "_normal", 0.5f / Width, 1.0f / Height));

    }

    // Grass and leaf strips: dark at the base, lighter and drier towards the tip along v.
    public static TextureData Blade(string style) {

        const int Width = 8;
        const int Height = 64;
        var (root, tip) = style switch {

            "meadow" => (new float3(0.04f, 0.07f, 0.025f), new float3(0.12f, 0.17f, 0.06f)),
            "dry" => (new float3(0.09f, 0.08f, 0.045f), new float3(0.26f, 0.22f, 0.12f)),
            "saw" => (new float3(0.05f, 0.07f, 0.03f), new float3(0.16f, 0.17f, 0.08f)),
            "wire" => (new float3(0.05f, 0.065f, 0.03f), new float3(0.15f, 0.15f, 0.08f)),
            "sedge" => (new float3(0.05f, 0.07f, 0.035f), new float3(0.14f, 0.15f, 0.07f)),
            "corn" => (new float3(0.04f, 0.08f, 0.03f), new float3(0.09f, 0.16f, 0.05f)),
            "wheat" => (new float3(0.13f, 0.12f, 0.05f), new float3(0.32f, 0.26f, 0.13f)),
            _ => throw new InvalidDataException($"Unknown blade style '{style}'."),

        };

        var texture = new TextureBuilder(Width, Height);

        texture.Paint((u, v, t) => {

            var along = 1 - v;
            var edge = 1 - 0.25f * MathF.Abs(u * 2 - 1);

            t.Color = float3.Lerp(root, tip, MathF.Pow(along, 0.8f)) * edge;
            t.Roughness = 0.85f;
            t.Metallic = 0;

        });

        return texture.BaseColor("blade_" + style);

    }

    private static void NeedleTufts(Canvas canvas, float3 color, int tufts, float reach) {

        var random = canvas.Random;

        canvas.Line(new float2(0.5f, 1.0f), new float2(0.5f, 0.45f), 0.012f, color * 0.35f);

        // Several small tufts spread over the card, so distance blurs them into a clumpy mass with gaps, not one ball.
        for (var t = 0; t < tufts * 2; t++) {

            var spread = (t + 0.5f) / (tufts * 2) - 0.5f;
            var origin = new float2(0.5f + spread * 0.55f + (random.NextSingle() - 0.5f) * 0.08f, 0.32f + MathF.Abs(spread) * 0.45f + random.NextSingle() * 0.12f);
            var needles = 24;

            canvas.Line(new float2(0.5f, 0.8f), origin, 0.008f, color * 0.4f);

            for (var n = 0; n < needles; n++) {

                var angle = -MathF.PI / 2 + (random.NextSingle() - 0.5f) * MathF.PI * 1.6f;
                var length = reach * 0.45f * (0.55f + 0.45f * random.NextSingle());
                var tip = origin + new float2(MathF.Cos(angle), MathF.Sin(angle)) * length;
                var shade = 0.7f + 0.6f * random.NextSingle();

                canvas.Line(origin, tip, 0.0075f, color * shade);

            }

        }

    }

    private static void Spray(Canvas canvas, float3 color, float needle, float width, int twigs, float reach) {

        var random = canvas.Random;
        var top = new float2(0.5f, 1 - reach);

        Twig(canvas, new float2(0.5f, 1.0f), top, needle, width, color, random);

        for (var t = 0; t < twigs; t++) {

            var along = 0.15f + 0.75f * t / twigs;
            var start = float2.Lerp(new float2(0.5f, 1.0f), top, along);
            var side = t % 2 == 0 ? -1 : 1;
            var length = (1 - along) * 0.42f + 0.08f;
            var end = start + new float2(side * length * 0.85f, -length * 0.55f);

            Twig(canvas, start, end, needle * 0.85f, width, color, random);

        }

    }

    private static void Twig(Canvas canvas, float2 from, float2 to, float needle, float width, float3 color, Random random) {

        var axis = to - from;
        var length = axis.Length();
        var direction = axis / length;
        var normal = new float2(-direction.Y, direction.X);
        var count = (int)(length / (width * 0.9f));

        canvas.Line(from, to, width * 0.6f, color * 0.45f);

        for (var i = 0; i < count; i++) {

            var p = from + axis * ((i + random.NextSingle()) / count);

            for (var s = -1; s <= 1; s += 2) {

                var tip = p + (normal * s * 0.8f + direction * 0.6f) * needle * (0.8f + 0.4f * random.NextSingle());

                canvas.Line(p, tip, width * 0.5f, color * (0.75f + 0.5f * random.NextSingle()));

            }

        }

    }

    private static void LeafSpray(Canvas canvas, float3 color, float length, float width, int leaves, float hueJitter) {

        var random = canvas.Random;
        var stem = new float2(0.5f, 1.0f);
        var top = new float2(0.5f, 0.12f);

        canvas.Line(stem, top, 0.01f, color * 0.4f);

        var twigEnds = new List<(float2 From, float2 To)>();

        for (var t = 0; t < 9; t++) {

            var along = 0.12f + 0.8f * t / 9;
            var from = float2.Lerp(stem, top, along);
            var side = t % 2 == 0 ? -1 : 1;
            var reach = (1 - along) * 0.45f + 0.12f;
            var to = from + new float2(side * reach * 0.9f, -reach * 0.5f);

            canvas.Line(from, to, 0.006f, color * 0.4f);
            twigEnds.Add((from, to));

        }

        twigEnds.Add((stem, top));

        for (var l = 0; l < leaves; l++) {

            var (from, to) = twigEnds[random.Next(twigEnds.Count)];
            var at = float2.Lerp(from, to, 0.25f + 0.75f * random.NextSingle());
            var angle = random.NextSingle() * MathF.Tau;
            var direction = new float2(MathF.Cos(angle), MathF.Sin(angle));
            var shade = 0.7f + 0.55f * random.NextSingle();
            var hue = 1 + (random.NextSingle() - 0.5f) * hueJitter * 2;
            var tint = new float3(color.X * hue, color.Y, color.Z / hue) * shade;
            var scale = 0.75f + 0.5f * random.NextSingle();

            canvas.Leaf(at, direction, length * scale, width * scale, tint);

        }

    }

    private static void Fan(Canvas canvas, float3 color, int segments, float reach) {

        var random = canvas.Random;
        var origin = new float2(0.5f, 0.98f);

        for (var s = 0; s < segments; s++) {

            var t = (s + 0.5f) / segments;
            var angle = -MathF.PI * (0.06f + 0.88f * t);
            var direction = new float2(MathF.Cos(angle), MathF.Sin(angle));
            var length = reach * 0.5f * (0.82f + 0.18f * MathF.Sin(t * MathF.PI)) * (0.92f + 0.12f * random.NextSingle());
            var shade = 0.8f + 0.4f * random.NextSingle();

            canvas.Leaf(origin + direction * length * 0.18f, direction, length * 0.82f, 0.028f, color * shade, split: true);

        }

        canvas.Line(origin, origin + new float2(0, -0.12f), 0.01f, color * 0.5f);

    }

    private sealed class Canvas {

        private readonly float4[] _pixels;

        public Canvas(int size, int seed) {

            Size = size;
            Random = new Random(seed);

            _pixels = new float4[size * size];

        }

        public int Size { get; }

        public Random Random { get; }

        // Anti-aliased capsule from a to b in [0, 1] card units.
        public void Line(float2 a, float2 b, float width, float3 color) {

            var radius = width * 0.5f * Size;
            var pa = a * Size;
            var pb = b * Size;
            var x0 = (int)MathF.Floor(MathF.Min(pa.X, pb.X) - radius - 1);
            var x1 = (int)MathF.Ceiling(MathF.Max(pa.X, pb.X) + radius + 1);
            var y0 = (int)MathF.Floor(MathF.Min(pa.Y, pb.Y) - radius - 1);
            var y1 = (int)MathF.Ceiling(MathF.Max(pa.Y, pb.Y) + radius + 1);
            var ab = pb - pa;
            var lengthSquared = MathF.Max(float2.Dot(ab, ab), 1e-6f);

            for (var y = Math.Max(0, y0); y < Math.Min(Size, y1); y++) {

                for (var x = Math.Max(0, x0); x < Math.Min(Size, x1); x++) {

                    var p = new float2(x + 0.5f, y + 0.5f);
                    var h = Math.Clamp(float2.Dot(p - pa, ab) / lengthSquared, 0, 1);
                    var distance = (p - pa - ab * h).Length();
                    var coverage = Math.Clamp(radius + 0.5f - distance, 0, 1);

                    Blend(x, y, color, coverage);

                }

            }

        }

        // A pointed leaf from its base along direction; split leaves fork at the tip like palm segments.
        public void Leaf(float2 basePoint, float2 direction, float length, float width, float3 color, bool split = false) {

            var normal = new float2(-direction.Y, direction.X);
            var reach = MathF.Max(length, width) * Size + 2;
            var origin = basePoint * Size;
            var x0 = (int)MathF.Floor(origin.X - reach);
            var x1 = (int)MathF.Ceiling(origin.X + reach);
            var y0 = (int)MathF.Floor(origin.Y - reach);
            var y1 = (int)MathF.Ceiling(origin.Y + reach);
            var lengthPixels = length * Size;
            var halfWidth = width * 0.5f * Size;

            for (var y = Math.Max(0, y0); y < Math.Min(Size, y1); y++) {

                for (var x = Math.Max(0, x0); x < Math.Min(Size, x1); x++) {

                    var d = new float2(x + 0.5f, y + 0.5f) - origin;
                    var a = float2.Dot(d, direction) / lengthPixels;
                    var b = float2.Dot(d, normal);

                    if (a <= 0 || a >= 1) {

                        continue;

                    }

                    var profile = MathF.Pow(MathF.Sin(MathF.PI * MathF.Min(a * 1.15f, 1)), 0.7f) * halfWidth;

                    if (split && a > 0.75f) {

                        profile *= 1 - (a - 0.75f) * 2.5f;

                    }

                    var coverage = Math.Clamp(profile + 0.5f - MathF.Abs(b), 0, 1);

                    if (split && a > 0.7f) {

                        coverage *= Math.Clamp(MathF.Abs(b) * 1.5f - 0.2f, 0, 1);

                    }

                    var vein = 1 - 0.3f * Math.Clamp(1 - MathF.Abs(b) * 1.2f, 0, 1);
                    var light = 0.85f + 0.3f * MathF.Abs(b) / MathF.Max(profile, 0.5f);

                    Blend(x, y, color * vein * light, coverage);

                }

            }

        }

        private void Blend(int x, int y, float3 color, float coverage) {

            if (coverage <= 0) {

                return;

            }

            ref var pixel = ref _pixels[y * Size + x];

            var rgb = new float3(pixel.X, pixel.Y, pixel.Z);

            rgb = float3.Lerp(rgb, color, coverage);
            pixel = new float4(rgb, MathF.Max(pixel.W, coverage));

        }

        // Colour bleeds into transparent texels, so mips and filtering do not fringe dark.
        public TextureData Texture(string name, float gain = 1) {

            var filled = new float4[_pixels.Length];

            Array.Copy(_pixels, filled, _pixels.Length);

            for (var pass = 0; pass < 8; pass++) {

                var source = (float4[])filled.Clone();

                for (var y = 0; y < Size; y++) {

                    for (var x = 0; x < Size; x++) {

                        if (source[y * Size + x].W > 0) {

                            continue;

                        }

                        var sum = float3.Zero;
                        var count = 0;

                        for (var dy = -1; dy <= 1; dy++) {

                            for (var dx = -1; dx <= 1; dx++) {

                                var nx = x + dx;
                                var ny = y + dy;

                                if (nx < 0 || ny < 0 || nx >= Size || ny >= Size) {

                                    continue;

                                }

                                var n = source[ny * Size + nx];

                                if (n.W > 0 || n.X + n.Y + n.Z > 0) {

                                    sum += new float3(n.X, n.Y, n.Z);
                                    count++;

                                }

                            }

                        }

                        if (count > 0) {

                            filled[y * Size + x] = new float4(sum / count, 0);

                        }

                    }

                }

            }

            var pixels = new byte[Size * Size * 4];

            for (var i = 0; i < filled.Length; i++) {

                var p = filled[i];

                pixels[i * 4] = ToSrgb(p.X * gain);
                pixels[i * 4 + 1] = ToSrgb(p.Y * gain);
                pixels[i * 4 + 2] = ToSrgb(p.Z * gain);
                pixels[i * 4 + 3] = (byte)MathF.Round(Math.Clamp(_pixels[i].W, 0, 1) * 255);

            }

            return new TextureData { Name = name, Width = Size, Height = Size, Pixels = pixels, Srgb = true };

        }

        private static byte ToSrgb(float c) {

            c = Math.Clamp(c, 0, 1);

            var s = c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;

            return (byte)MathF.Round(s * 255);

        }

    }

}
