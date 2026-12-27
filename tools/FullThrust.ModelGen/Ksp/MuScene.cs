using System.Numerics;
using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen.Ksp;

// A loaded part model with every object's placement worked out. Matrices are row-vector (a point times the matrix),
// in Unity's left-handed frame and the part's own units. The root object's position is where its author parked it in their scene
// and means nothing, but its rotation is how the part sits on the vehicle, so that is kept.
public sealed class MuScene {

    public MuFile File { get; }

    public string Folder { get; }

    private readonly Dictionary<MuObject, Matrix4x4> _world = [];

    // Set `upright` for a part that its config places as a MODEL, which drops the turn its author left on the root.
    public MuScene(string path, bool upright = false) {

        File = MuFile.Load(path);

        if (upright) {

            File.Root.Rotation = new float4(0, 0, 0, 1);

        }

        Folder = Path.GetDirectoryName(path)!;

        Place(File.Root, Matrix4x4.Identity, true);

    }

    private void Place(MuObject node, Matrix4x4 parent, bool root) {

        var local = root
            ? Matrix4x4.CreateFromQuaternion(new Quaternion(node.Rotation.X, node.Rotation.Y, node.Rotation.Z, node.Rotation.W))
            : Matrix4x4.CreateScale(node.Scale.X, node.Scale.Y, node.Scale.Z)
                * Matrix4x4.CreateFromQuaternion(new Quaternion(node.Rotation.X, node.Rotation.Y, node.Rotation.Z, node.Rotation.W))
                * Matrix4x4.CreateTranslation(node.Position.X, node.Position.Y, node.Position.Z);

        var world = local * parent;

        _world[node] = world;

        foreach (var child in node.Children) {

            Place(child, world, false);

        }

    }

    public Matrix4x4 World(MuObject node) => _world[node];

    // Puts everything a clip moves where it is at a share of its length; `carrier` is the object the clip is on.
    public void Pose(MuObject carrier, string clip, float share) {

        var curves = Clip(carrier, clip).Curves;
        var time = curves.Max(c => c.Keys[^1].X) * share;
        var turns = new Dictionary<MuObject, Vector3>();

        foreach (var curve in curves) {

            if (Along(carrier, curve.Path) is not { } node) {

                continue;

            }

            var value = At(curve, time);

            switch (curve.Property) {

                case "m_LocalPosition.x": node.Position.X = value; break;
                case "m_LocalPosition.y": node.Position.Y = value; break;
                case "m_LocalPosition.z": node.Position.Z = value; break;
                case "m_LocalRotation.x": node.Rotation.X = value; break;
                case "m_LocalRotation.y": node.Rotation.Y = value; break;
                case "m_LocalRotation.z": node.Rotation.Z = value; break;
                case "m_LocalRotation.w": node.Rotation.W = value; break;
                case "localEulerAnglesRaw.x": turns[node] = turns.GetValueOrDefault(node) with { X = value }; break;
                case "localEulerAnglesRaw.y": turns[node] = turns.GetValueOrDefault(node) with { Y = value }; break;
                case "localEulerAnglesRaw.z": turns[node] = turns.GetValueOrDefault(node) with { Z = value }; break;

            }

        }

        foreach (var (node, turn) in turns) {

            var turned = Quaternion.CreateFromYawPitchRoll(turn.Y * MathF.PI / 180, turn.X * MathF.PI / 180, turn.Z * MathF.PI / 180);

            node.Rotation = new float4(turned.X, turned.Y, turned.Z, turned.W);

        }

        Place(File.Root, Matrix4x4.Identity, true);

    }

    // The shares of a clip between which an object is under way, leaving out the first and last `still` of its travel.
    public (float From, float Until) Span(MuObject carrier, string clip, MuObject node, float still) {

        var curves = Clip(carrier, clip).Curves;
        var length = curves.Max(c => c.Keys[^1].X);
        var (from, until) = (1f, 0f);

        foreach (var curve in curves.Where(c => !c.Property.Contains("Scale", StringComparison.Ordinal) && Along(carrier, c.Path) == node)) {

            var travel = curve.Keys[^1].Y - curve.Keys[0].Y;

            if (MathF.Abs(travel) < 0.005f) {

                continue;

            }

            const int Looks = 200;

            for (var i = 0; i <= Looks; i++) {

                var share = (At(curve, length * i / Looks) - curve.Keys[0].Y) / travel;

                from = share > still ? MathF.Min(from, (float)i / Looks) : from;
                until = share < 1 - still ? MathF.Max(until, (float)i / Looks) : until;

            }

        }

        return (from, until);

    }

    private static MuClip Clip(MuObject carrier, string name) => carrier.Clips.Find(c => c.Name == name) ?? throw new InvalidDataException($"'{carrier.Name}' has no clip '{name}'.");

    private static MuObject? Along(MuObject carrier, string path) => path.Length == 0 ? carrier : path.Split('/').Aggregate((MuObject?)carrier, (at, name) => at?.Children.Find(c => c.Name == name));

    private static float At(MuCurve curve, float time) {

        var next = Array.FindIndex(curve.Keys, k => k.X >= time);

        if (next <= 0) {

            return next < 0 ? curve.Keys[^1].Y : curve.Keys[0].Y;

        }

        var (a, b) = (curve.Keys[next - 1], curve.Keys[next]);

        return a.Y + (b.Y - a.Y) * (time - a.X) / (b.X - a.X);

    }

    public MuObject Find(string name) => File.Root.Descendants().FirstOrDefault(n => n.Name == name)
        ?? throw new InvalidDataException($"'{File.Name}' has no object '{name}'.");

    public IEnumerable<MuObject> All(string name) => File.Root.Descendants().Where(n => n.Name == name);

    // Where an object sits, in the part's frame.
    public Vector3 Origin(MuObject node) => World(node).Translation;

}

// Gathers objects from part models into one of the game's models and turns KSP's packed material maps into metallic-roughness ones.
// The caller's matrices take a part's frame all the way to the model's, including the mirror that turns Unity's left-handed
// frame into the game's right-handed one.
public sealed class MuModelBuilder {

    private readonly MeshBuilder _mesh = new();
    private readonly Dictionary<(MuScene, int), int> _materials = [];
    private readonly Dictionary<string, int> _textures = [];
    private readonly int _maxTexture;

    // Least roughness a fully metallic surface is given.
    private const float MirrorFloor = 0.32f;

    // Least share of a smoothness map that is kept.
    private const float DullFloor = 0.45f;

    public MuModelBuilder(int maxTexture) {

        _maxTexture = maxTexture;

    }

    public int Triangles { get; private set; }

    // Stands in for materials whose textures came with the game a mod was made for rather than with the mod; by name, null for those that have their own.
    public Func<string, MaterialData?>? Paint { get; init; }

    // Where in the target model anything is taken from, or null for everywhere.
    public (Vector3 Low, Vector3 High)? Within { get; set; }

    // Unity's frame with z mirrored: the plainest way into a right-handed frame, for parts kept in their own axes.
    public static readonly Matrix4x4 MirrorZ = Matrix4x4.CreateScale(1, 1, -1);

    // Adds `subtree` and everything under it, except objects `skip` rejects (with their children). `placement` takes the
    // part's frame to the target model's.
    public void Add(MuScene scene, MuObject subtree, Matrix4x4 placement, Func<MuObject, bool>? skip = null) {

        if (skip?.Invoke(subtree) == true) {

            return;

        }

        if (subtree.Rendered && subtree.Mesh is { } mesh && mesh.Positions.Length > 0) {

            AddMesh(scene, subtree, mesh, scene.World(subtree) * placement);

        }

        foreach (var child in subtree.Children) {

            Add(scene, child, placement, skip);

        }

    }

    // One object's own mesh, wherever its part has put it.
    public void AddRaw(MuScene scene, MuObject node, Matrix4x4 placement) => AddMesh(scene, node, node.Mesh!, placement);

    private void AddMesh(MuScene scene, MuObject node, MuMesh mesh, Matrix4x4 world) {

        Matrix4x4.Invert(world, out var inverse);

        var normalMatrix = Matrix4x4.Transpose(inverse);

        var mirrored = world.GetDeterminant() < 0;
        var first = new uint[mesh.Positions.Length];

        for (var i = 0; i < mesh.Positions.Length; i++) {

            var p = Vector3.Transform(new Vector3(mesh.Positions[i].X, mesh.Positions[i].Y, mesh.Positions[i].Z), world);
            var n = i < mesh.Normals.Length ? Vector3.TransformNormal(new Vector3(mesh.Normals[i].X, mesh.Normals[i].Y, mesh.Normals[i].Z), normalMatrix) : Vector3.UnitY;

            n = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;

            var vertex = new MeshVertex(new float3(p.X, p.Y, p.Z), new float3(n.X, n.Y, n.Z), i < mesh.Uvs.Length ? mesh.Uvs[i] : default);

            if (i < mesh.Tangents.Length) {

                var t = Vector3.TransformNormal(new Vector3(mesh.Tangents[i].X, mesh.Tangents[i].Y, mesh.Tangents[i].Z), world);

                t = t.LengthSquared() > 1e-12f ? Vector3.Normalize(t) : Vector3.UnitX;
                vertex.Tangent = new float4(t.X, t.Y, t.Z, mesh.Tangents[i].W * (mirrored ? -1 : 1));

            }

            first[i] = _mesh.Vertex(vertex);

        }

        for (var s = 0; s < mesh.Submeshes.Count; s++) {

            var material = Material(scene, s < node.Materials.Length ? node.Materials[s] : node.Materials.Length > 0 ? node.Materials[^1] : -1);
            var indices = mesh.Submeshes[s];

            for (var i = 0; i + 2 < indices.Length; i += 3) {

                if (Within is { } box && !Enumerable.Range(i, 3).All(k => Inside(mesh.Positions[indices[k]], world, box))) {

                    continue;

                }

                // Unity's front faces wind clockwise as seen in its left-handed frame. Mirrored into a right-handed frame the
                // picture is unchanged, so they still wind clockwise and must be turned to face outward.
                if (mirrored) {

                    _mesh.Triangle(first[indices[i]], first[indices[i + 2]], first[indices[i + 1]], material);

                } else {

                    _mesh.Triangle(first[indices[i]], first[indices[i + 1]], first[indices[i + 2]], material);

                }

            }

            Triangles += indices.Length / 3;

        }

    }

    private static bool Inside(float3 position, Matrix4x4 world, (Vector3 Low, Vector3 High) box) {

        var p = Vector3.Transform(new Vector3(position.X, position.Y, position.Z), world);

        return p == Vector3.Clamp(p, box.Low, box.High);

    }

    private int Material(MuScene scene, int index) {

        if (_materials.TryGetValue((scene, index), out var known)) {

            return known;

        }

        var result = new MaterialData { Name = "ksp-default", BaseColor = new float4(0.5f, 0.5f, 0.5f, 1), Metallic = 0, Roughness = 0.6f };

        if (index >= 0 && index < scene.File.Materials.Count && Paint?.Invoke(scene.File.Materials[index].Name) is { } painted) {

            result = painted;

        } else if (index >= 0 && index < scene.File.Materials.Count) {

            var source = scene.File.Materials[index];

            string? Slot(string name) {

                if (!source.Textures.TryGetValue(name, out var slot) || slot.Texture < 0 || slot.Texture >= scene.File.Textures.Count) {

                    return null;

                }

                var path = Path.Combine(scene.Folder, scene.File.Textures[slot.Texture]);

                return System.IO.File.Exists(path + ".dds") ? path + ".dds" : System.IO.File.Exists(path + ".mbm") ? path + ".mbm" : path + ".png";

            }

            var cutOut = source.Shader.Contains("Alpha", StringComparison.Ordinal);

            result = new MaterialData { Name = source.Name, Metallic = 1, Roughness = 1, AlphaMode = cutOut ? AlphaMode.Mask : AlphaMode.Opaque };

            if (source.Colors.TryGetValue("_Color", out var tint)) {

                result.BaseColor = new float4(tint.X, tint.Y, tint.Z, 1);

            }

            var color = Slot("_MainTex");
            var mask = Slot("_MaskMap") ?? Slot("_MetalMap");
            var smoothness = source.Floats.GetValueOrDefault("_Smoothness", 1);

            if (color is not null && System.IO.File.Exists(color)) {

                result.BaseColorTexture = Texture(color, cutOut ? "cutout" : "color", () => BaseColor(color, cutOut));

            }

            if (Slot("_BumpMap") is { } bump && System.IO.File.Exists(bump)) {

                result.NormalTexture = Texture(bump, "normal", () => Normal(bump));

            }

            if (mask is not null && mask.Contains("MetallicSmoothness", StringComparison.Ordinal) && System.IO.File.Exists(mask)) {

                result.MetallicRoughnessTexture = Texture($"{mask}|{source.Name}", "finish", () => UnityFinish(mask, source.Floats.GetValueOrDefault("_Metalness", 1), smoothness));

            } else if (mask is not null && System.IO.File.Exists(mask)) {

                // SEP's PackedMask keeps metal in red, smoothness in green and occlusion in blue; its PackedAO shader keeps
                // metal in red and occlusion in green, with smoothness in the colour map's alpha as stock KSP shaders do.
                var packedAo = source.Textures.ContainsKey("_MetalMap");

                result.MetallicRoughnessTexture = Texture(mask + (packedAo ? "|" + color : ""), "finish", () => Finish(mask, packedAo ? color : null, smoothness));
                result.OcclusionTexture = result.MetallicRoughnessTexture;
                result.OcclusionStrength = source.Floats.GetValueOrDefault("_AOStrength", 1);

            } else {

                result.Metallic = 0;
                result.Roughness = 0.6f;

            }

        }

        var added = _mesh.AddMaterial(result);

        _materials[(scene, index)] = added;

        return added;

    }

    private int Texture(string key, string role, Func<TextureData> load) {

        if (!_textures.TryGetValue(key + "#" + role, out var index)) {

            index = _mesh.AddTexture(load());
            _textures[key + "#" + role] = index;

        }

        return index;

    }

    private DdsImage Load(string path) => Path.GetExtension(path).ToLowerInvariant() switch { ".png" => DdsImage.LoadPng(path, _maxTexture), ".mbm" => DdsImage.LoadMbm(path, _maxTexture), _ => DdsImage.Load(path, _maxTexture) };

    private TextureData BaseColor(string path, bool keepAlpha) {

        var image = Load(path);

        for (var i = 3; !keepAlpha && i < image.Pixels.Length; i += 4) {

            image.Pixels[i] = 255;

        }

        return new TextureData { Name = Path.GetFileNameWithoutExtension(path), Width = image.Width, Height = image.Height, Pixels = image.Pixels, Srgb = true };

    }

    // KSP normal maps keep x in alpha and y in green, plain ones x in red; z is rebuilt. Mirroring the model's z leaves tangent-space normals as they are.
    private TextureData Normal(string path) {

        var image = Load(path);
        var pixels = image.Pixels;
        var xAt = path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? 0 : 3;

        for (var i = 0; i < pixels.Length; i += 4) {

            var x = pixels[i + xAt] / 255f * 2 - 1;
            var y = pixels[i + 1] / 255f * 2 - 1;
            var z = MathF.Sqrt(MathF.Max(1 - x * x - y * y, 0));

            pixels[i] = (byte)MathF.Round((x * 0.5f + 0.5f) * 255);
            pixels[i + 1] = (byte)MathF.Round((y * 0.5f + 0.5f) * 255);
            pixels[i + 2] = (byte)MathF.Round((z * 0.5f + 0.5f) * 255);
            pixels[i + 3] = 255;

        }

        return new TextureData { Name = Path.GetFileNameWithoutExtension(path), Width = image.Width, Height = image.Height, Pixels = pixels, Srgb = false };

    }

    // Unity's own packing: metal in red, smoothness in alpha, each scaled by the material. A scale of none would leave steel as dull as chalk.
    private TextureData UnityFinish(string path, float metalness, float smoothness) {

        var image = Load(path);
        var pixels = image.Pixels;

        for (var i = 0; i < pixels.Length; i += 4) {

            var metal = (byte)(pixels[i] * metalness);

            pixels[i + 1] = (byte)MathF.Max(255 - pixels[i + 3] * MathF.Max(smoothness, DullFloor), MirrorFloor * metal);
            pixels[i + 2] = metal;
            pixels[i] = 255;
            pixels[i + 3] = 255;

        }

        return new TextureData { Name = Path.GetFileNameWithoutExtension(path), Width = image.Width, Height = image.Height, Pixels = pixels, Srgb = false };

    }

    // glTF wants occlusion in red, roughness in green and metalness in blue.
    private TextureData Finish(string maskPath, string? colorPath, float smoothness) {

        var mask = DdsImage.Load(maskPath, _maxTexture);
        var color = colorPath is not null && System.IO.File.Exists(colorPath) ? DdsImage.Load(colorPath, _maxTexture) : null;
        var pixels = new byte[mask.Pixels.Length];

        for (var y = 0; y < mask.Height; y++) {

            for (var x = 0; x < mask.Width; x++) {

                var i = (y * mask.Width + x) * 4;
                float metal = mask.Pixels[i];
                float smooth;
                float occlusion;

                if (color is null) {

                    smooth = mask.Pixels[i + 1];
                    occlusion = mask.Pixels[i + 2];

                } else {

                    smooth = color.Pixels[(y * color.Height / mask.Height * color.Width + x * color.Width / mask.Width) * 4 + 3];
                    occlusion = mask.Pixels[i + 1];

                }

                pixels[i] = (byte)occlusion;
                // Polished metal is kept off a perfect mirror: with only the sky to reflect it would draw nearly black.
                pixels[i + 1] = (byte)Math.Clamp(MathF.Max(255 - smooth * smoothness, MirrorFloor * metal), 0, 255);
                pixels[i + 2] = (byte)metal;
                pixels[i + 3] = 255;

            }

        }

        return new TextureData { Name = Path.GetFileNameWithoutExtension(maskPath) + "-finish", Width = mask.Width, Height = mask.Height, Pixels = pixels, Srgb = false };

    }

    public ModelData Build(string name) => _mesh.Build(name);

}
