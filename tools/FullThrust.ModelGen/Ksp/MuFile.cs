using System.Text;
using Brutal.Numerics;

namespace FullThrust.ModelGen.Ksp;

// One texture slot of a material: index into the file's texture list, with its tiling.
public readonly record struct MuTextureSlot(int Texture, float2 Scale, float2 Offset);

public sealed class MuMaterial {

    public string Name = "";
    public string Shader = "";

    public readonly Dictionary<string, float4> Colors = [];
    public readonly Dictionary<string, float> Floats = [];
    public readonly Dictionary<string, MuTextureSlot> Textures = [];

}

public sealed class MuMesh {

    public float3[] Positions = [];
    public float3[] Normals = [];
    public float2[] Uvs = [];
    public float4[] Tangents = [];

    // One index list per submesh; a renderer gives each its own material.
    public readonly List<int[]> Submeshes = [];

}

// One animated property of an object, named by its path below the object that carries the clip.
public sealed class MuCurve {

    public string Path = "";
    public string Property = "";

    // Time and value; tangents are dropped.
    public float2[] Keys = [];

}

public sealed class MuClip {

    public string Name = "";

    public readonly List<MuCurve> Curves = [];

}

// A Unity game object: transform, optional mesh and the materials it is drawn with, and children.
public sealed class MuObject {

    public string Name = "";

    // Unity's left-handed frame, as stored.
    public float3 Position;
    public float4 Rotation;
    public float3 Scale;

    public MuMesh? Mesh;
    public int[] Materials = [];
    public bool Rendered;
    public bool HasCollider;

    public readonly List<MuClip> Clips = [];

    public MuObject? Parent;
    public readonly List<MuObject> Children = [];

    public IEnumerable<MuObject> Descendants() {

        yield return this;

        foreach (var child in Children) {

            foreach (var below in child.Descendants()) {

                yield return below;

            }

        }

    }

}

// A Kerbal Space Program part model (.mu): a Unity object hierarchy with meshes, materials and texture names.
// Layout follows the entry stream KSP's PartTools writes; colliders, lights and particles are read past.
public sealed class MuFile {

    private const int Magic = 76543;

    public string Name = "";
    public int Version;
    public MuObject Root = new();

    public readonly List<MuMaterial> Materials = [];

    // Texture file names without extension, relative to the model's folder.
    public readonly List<string> Textures = [];

    public static MuFile Load(string path) {

        using var reader = new BinaryReader(File.OpenRead(path), Encoding.UTF8);

        var file = new MuFile();

        if (reader.ReadInt32() != Magic) {

            throw new InvalidDataException($"{path} is not a .mu model.");

        }

        file.Version = reader.ReadInt32();
        file.Name = reader.ReadString();
        file.Root = file.ReadObject(reader, null);

        return file;

    }

    private static float3 Vector(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

    private MuObject ReadObject(BinaryReader r, MuObject? parent) {

        var node = new MuObject { Parent = parent, Name = r.ReadString(), Position = Vector(r) };

        node.Rotation = new float4(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        node.Scale = Vector(r);

        while (r.BaseStream.Position < r.BaseStream.Length) {

            var entry = r.ReadInt32();

            switch (entry) {

                case 0:
                    node.Children.Add(ReadObject(r, node));
                    break;

                case 1:
                    return node;

                case 2:
                    ReadAnimation(r, node);
                    break;

                // Colliders: mesh, sphere, capsule, box; the later numbers add a trigger flag.
                case 3 or 25:
                    r.BaseStream.Position += entry == 25 ? 2 : 1;
                    ReadMesh(r);
                    node.HasCollider = true;
                    break;

                case 4 or 26:
                    r.BaseStream.Position += (entry == 26 ? 1 : 0) + 16;
                    node.HasCollider = true;
                    break;

                case 5 or 27:
                    r.BaseStream.Position += (entry == 27 ? 1 : 0) + 24;
                    node.HasCollider = true;
                    break;

                case 6 or 28:
                    r.BaseStream.Position += (entry == 28 ? 1 : 0) + 24;
                    node.HasCollider = true;
                    break;

                case 7:
                    node.Mesh = ReadMesh(r);
                    break;

                case 8:
                    if (Version > 0) {

                        r.BaseStream.Position += 2;

                    }

                    node.Materials = ReadInts(r, r.ReadInt32());
                    node.Rendered = true;
                    break;

                case 9: {

                    // Skinned renderer: materials, bounds, quality, bones, then the mesh in its bind pose.
                    node.Materials = ReadInts(r, r.ReadInt32());
                    r.BaseStream.Position += 12 + 12 + 4 + 1;

                    for (var bones = r.ReadInt32(); bones > 0; bones--) {

                        r.ReadString();

                    }

                    node.Mesh = ReadMesh(r);
                    node.Rendered = true;
                    break;

                }

                case 10:
                    for (var count = r.ReadInt32(); count > 0; count--) {

                        Materials.Add(ReadMaterial(r));

                    }

                    break;

                case 12:
                    for (var count = r.ReadInt32(); count > 0; count--) {

                        Textures.Add(Path.ChangeExtension(r.ReadString(), null));
                        r.ReadInt32();

                    }

                    break;

                case 23:
                    r.BaseStream.Position += 4 + 4 + 4 + 16 + 4 + (Version > 1 ? 4 : 0);
                    break;

                case 24:
                    r.ReadString();
                    r.ReadInt32();
                    break;

                case 29:
                    r.BaseStream.Position += 4 * 3 + 12 + 4 * 3 + 4 * 5 + 4 * 5;
                    break;

                case 30:
                    r.BaseStream.Position += 4 + 16 + 4 + 1 + 16;
                    break;

                case 31:
                    SkipParticles(r);
                    break;

                default:
                    throw new InvalidDataException($"Unknown .mu entry {entry} at {r.BaseStream.Position - 4:x} under '{node.Name}'.");

            }

        }

        return node;

    }

    private static int[] ReadInts(BinaryReader r, int count) {

        var values = new int[count];

        for (var i = 0; i < count; i++) {

            values[i] = r.ReadInt32();

        }

        return values;

    }

    private static MuMesh ReadMesh(BinaryReader r) {

        if (r.ReadInt32() != 13) {

            throw new InvalidDataException("Expected a mesh.");

        }

        var mesh = new MuMesh();
        var count = r.ReadInt32();

        r.ReadInt32();

        while (true) {

            var entry = r.ReadInt32();

            switch (entry) {

                case 22:
                    return mesh;

                case 14:
                    mesh.Positions = new float3[count];

                    for (var i = 0; i < count; i++) {

                        mesh.Positions[i] = Vector(r);

                    }

                    break;

                case 15:
                    mesh.Uvs = new float2[count];

                    for (var i = 0; i < count; i++) {

                        mesh.Uvs[i] = new float2(r.ReadSingle(), r.ReadSingle());

                    }

                    break;

                case 16:
                    r.BaseStream.Position += 8L * count;
                    break;

                case 17:
                    mesh.Normals = new float3[count];

                    for (var i = 0; i < count; i++) {

                        mesh.Normals[i] = Vector(r);

                    }

                    break;

                case 18:
                    mesh.Tangents = new float4[count];

                    for (var i = 0; i < count; i++) {

                        mesh.Tangents[i] = new float4(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

                    }

                    break;

                case 19:
                    mesh.Submeshes.Add(ReadInts(r, r.ReadInt32()));
                    break;

                case 20:
                    r.BaseStream.Position += 32L * count;
                    break;

                case 21:
                    var bones = r.ReadInt32();

                    r.BaseStream.Position += 64L * bones;
                    break;

                case 32:
                    r.BaseStream.Position += 4L * count;
                    break;

                default:
                    throw new InvalidDataException($"Unknown mesh entry {entry} at {r.BaseStream.Position - 4:x}.");

            }

        }

    }

    private MuMaterial ReadMaterial(BinaryReader r) {

        if (Version < 4) {

            return ReadNumberedMaterial(r);

        }

        var material = new MuMaterial { Name = r.ReadString(), Shader = r.ReadString() };

        for (var count = r.ReadInt32(); count > 0; count--) {

            var name = r.ReadString();

            switch (r.ReadInt32()) {

                case 0 or 1:
                    material.Colors[name] = new float4(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    break;

                case 2 or 3:
                    material.Floats[name] = r.ReadSingle();
                    break;

                case 4:
                    material.Textures[name] = new MuTextureSlot(r.ReadInt32(), new float2(r.ReadSingle(), r.ReadSingle()), new float2(r.ReadSingle(), r.ReadSingle()));
                    break;

                default:
                    throw new InvalidDataException($"Unknown material property type in '{material.Name}'.");

            }

        }

        return material;

    }

    // Before version 4 a material named one of KSP's own shaders by number, and each shader's fields came in a set order.
    private static MuMaterial ReadNumberedMaterial(BinaryReader r) {

        var material = new MuMaterial { Name = r.ReadString() };
        var shader = r.ReadInt32();

        void Texture(string name) => material.Textures[name] = new MuTextureSlot(r.ReadInt32(), new float2(r.ReadSingle(), r.ReadSingle()), new float2(r.ReadSingle(), r.ReadSingle()));
        void Color(string name) => material.Colors[name] = new float4(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        void Float(string name) => material.Floats[name] = r.ReadSingle();

        void Shine() {

            Color("_SpecColor");
            Float("_Shininess");

        }

        void Glow() {

            Texture("_Emissive");
            Color("_EmissiveColor");

        }

        material.Shader = shader switch { 8 or 9 => "KSP/Alpha/Cutoff", 10 or 11 => "KSP/Alpha/Translucent", 12 => "KSP/Alpha/Unlit Transparent", 13 => "KSP/Unlit", _ => "KSP/Diffuse" };

        Texture("_MainTex");

        if (shader is 3 or 4 or 7 or 9) {

            Texture("_BumpMap");

        }

        if (shader is 11) {

            Float("_Gloss");

        }

        if (shader is 2 or 4 or 6 or 7 or 11) {

            Shine();

        }

        if (shader is 5 or 6 or 7) {

            Glow();

        }

        if (shader is 8 or 9) {

            Float("_Cutoff");

        }

        if (shader is 12 or 13) {

            Color("_Color");

        }

        return material;

    }

    private static void ReadAnimation(BinaryReader r, MuObject node) {

        for (var clips = r.ReadInt32(); clips > 0; clips--) {

            var clip = new MuClip { Name = r.ReadString() };

            r.BaseStream.Position += 12 + 12 + 4;

            for (var curves = r.ReadInt32(); curves > 0; curves--) {

                var curve = new MuCurve { Path = r.ReadString(), Property = r.ReadString() };
                var type = r.ReadInt32();

                r.ReadInt32();

                var post = r.ReadInt32();

                // An old exporter left the type out, so the fields read one place early and the key count is already in hand.
                curve.Keys = new float2[type == 8 ? post : r.ReadInt32()];

                for (var k = 0; k < curve.Keys.Length; k++) {

                    curve.Keys[k] = new float2(r.ReadSingle(), r.ReadSingle());
                    r.BaseStream.Position += 12;

                }

                clip.Curves.Add(curve);

            }

            node.Clips.Add(clip);

        }

        r.ReadString();
        r.ReadByte();

    }

    private static void SkipParticles(BinaryReader r) {

        r.BaseStream.Position += 1 + 4 + 12 + 8 + 4 + 16 + 1 + 8 + 8 + 8 + 12 + 12 + 12 + 4 + 4 + 4 + 1 + 1 + 80 + 12 + 12 + 4 + 12 + 12 + 4 + 1 + 1 + 4 + 4 + 4 + 4 + 12 + 4;

    }

}
