using System.Numerics;
using Brutal.Numerics;
using FullThrust.Assets;
using FullThrust.ModelGen.Ksp;

namespace FullThrust.ModelGen.Vehicles;

// What the scan could not see: the payload bay with its bulkheads and radiators, from Benjee10's Shuttle Orbiter Construction Kit, brought to the scan's own measures.
public sealed partial class ShuttleParts(string external, ShuttleScan scan, int textures) {

    // The bay's sill and its ends in the kit's own frame, and what brings them to the real ones.
    private const float KitSill = 0.281f;
    private const float Wide = 1.753f;
    private const float Deep = 1.865f;

    private readonly string _kit = Path.Combine(external, "sock", "Shuttle-Orbiter-Construction-Kit_1.1.8", "GameData");

    public string Decals => Path.Combine(_kit, "Benjee10_shuttleOrbiter", "Parts", "wingDecals.dds");

    public MuScene Orbiter(string name) => new(Path.Combine(_kit, "Benjee10_shuttleOrbiter", "Parts", $"{name}.mu"));

    public MuScene Shared(string name) => new(Path.Combine(_kit, "Benjee10_sharedAssets", "Parts", $"{name}.mu"));

    // From the kit's frame, x to starboard, y to the nose and z to the belly, into the orbiter's.
    public static Matrix4x4 Frame(Vector3 scale, Vector3 at) => new(0, 0, scale.X, 0, 0, scale.Y, 0, 0, scale.Z, 0, 0, 0, at.X, at.Y, at.Z, 1);

    // Maps the kit's heights `from` and `to` onto the orbiter's.
    private static Matrix4x4 Fuselage(float from, float to, float y0, float y1) {

        var along = (y1 - y0) / (to - from);

        return Frame(new Vector3(Wide, along, Deep), new Vector3(ShuttleScan.Sill + KitSill * Deep, y0 - from * along, 0));

    }

    private ModelData Model(string name, Action<MuModelBuilder> add) {

        var builder = new MuModelBuilder(textures);

        add(builder);

        return builder.Build(name);

    }

    public ModelData Bay() {

        const float Aft = 7.79f;
        const float Fore = 26.37f;

        var middle = Orbiter("OV_midFuselage");
        var nose = Orbiter("OV_forwardFuselage");
        var tail = Orbiter("OV_aftFuselage");

        var liner = Model("payload-bay", b => b.Add(middle, middle.File.Root, Fuselage(-4.408f, 5.99f, Aft, Fore), n => n.Name.StartsWith("door", StringComparison.Ordinal)));

        // The kit's bay is a block with its own outer skin, which the scan stands in for.
        Keep(liner, (a, b, c, n) => {

            var middle = (a + b + c) / 3;

            var end = MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) - MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) < 0.02f && (middle.Y < Aft + 0.02f || middle.Y > Fore - 0.02f);

            return !end && middle.X < 2.45f && !(n.Z * middle.Z > 0 && MathF.Abs(middle.Z) > 2.44f && MathF.Abs(n.Z) > 0.5f);

        });

        var front = Model("bulkhead-front", b => b.Add(nose, nose.File.Root, Fuselage(-2.094f, 0, Fore, Fore + 2.094f * 1.786f), n => n.Name.StartsWith("nameplate", StringComparison.Ordinal)));
        var back = Model("bulkhead-back", b => b.Add(tail, tail.File.Root, Fuselage(0, 1.688f, Aft - 1.688f * 1.786f, Aft)));

        Keep(front, (a, b, c, _) => MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) < Fore + 0.06f);
        Keep(back, (a, b, c, n) => MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) > Aft - 0.04f && n.Y > 0);

        Within(liner, new HullProfile(scan.Scan, 17), 0.012f, float.MaxValue);
        Within(front, new HullProfile(scan.Scan, Fore + 0.03f), 0.012f, 0.9f);
        Within(back, new HullProfile(scan.Scan, Aft + 0.05f), 0.012f, 0.9f);

        return Join("payload-bay", liner, front, back, Ceiling(Aft, ShuttleScan.BayAft + 0.02f));

    }

    // The underside of the fixed skin between the aft bulkhead and the doors' hole.
    private ModelData Ceiling(float from, float to) {

        const int Steps = 48;

        var outline = new HullProfile(scan.Scan, (from + to) / 2);
        var mesh = new MeshBuilder();
        var material = mesh.AddMaterial(new MaterialData { Name = "bay-ceiling", BaseColor = new float4(0.55f, 0.55f, 0.53f, 1), Metallic = 0, Roughness = 0.8f });

        for (var i = 0; i < Steps; i++) {

            var (a, b) = (-MathF.PI * 0.5f + MathF.PI * i / Steps, -MathF.PI * 0.5f + MathF.PI * (i + 1) / Steps);

            Vector3 At(float angle, float y) => HullProfile.Around(angle, outline.Radius(angle) - 0.05f, y);

            uint Corner(float angle, float y) {

                var (p, inward) = (At(angle, y), Vector3.Normalize(HullProfile.Around(angle, 0, y) - At(angle, y)));

                return mesh.Vertex(new MeshVertex(new float3(p.X, p.Y, p.Z), new float3(inward.X, inward.Y, inward.Z), default) { Tangent = new float4(0, 1, 0, 1) });

            }

            var (p, q, r, s) = (Corner(a, from), Corner(b, from), Corner(b, to), Corner(a, to));

            mesh.Triangle(p, r, q, material);
            mesh.Triangle(p, s, r, material);

        }

        return mesh.Build("bay-ceiling");

    }

    // A door's inner face with its radiators, shut.
    public ModelData Radiators(int side) {

        var part = Orbiter("OV_midFuselage");
        var carrier = part.Find("OV_midFuselage");

        part.Pose(carrier, "OV_payloadBayDeploy", 1);

        var root = part.Find(side < 0 ? "doorLRoot" : "doorRRoot");
        var model = Model("radiators", b => b.Add(part, root, Fuselage(-4.408f, 6.014f, ShuttleScan.BayAft + 0.01f, ShuttleScan.BayFore - 0.01f)));

        static Vector3 In(Vector3 p) => HullProfile.Around(0, 0, p.Y) - p;

        // The scan has the door's outside, and its own edges close it.
        Keep(model, (a, b, c, n) => MathF.Abs(n.Y) < 0.5f && Vector3.Dot(n, Vector3.Normalize(In((a + b + c) / 3))) > 0.5f);

        for (var i = 0; i < 2; i++) {

            Divide(model);

        }

        var outline = new HullProfile(scan.Scan, 17);
        var panels = model.Primitives.Where(p => model.Materials[p.Material].Name == "shuttleUV3").SelectMany(p => Enumerable.Range(p.FirstIndex, p.IndexCount)).Select(i => model.Indices[i]).ToHashSet();

        for (var i = 0; i < model.Vertices.Length; i++) {

            ref var v = ref model.Vertices[i];
            var (angle, _) = HullProfile.Around(new Vector3(v.Position.X, v.Position.Y, v.Position.Z));
            var p = HullProfile.Around(angle, outline.Radius(angle) - (panels.Contains((uint)i) ? 0.07f : 0.045f), v.Position.Y);

            v.Position = new float3(MathF.Min(p.X, ShuttleScan.Sill), p.Y, side * MathF.Max(p.Z * side, 0.01f));

        }

        // Silvered Teflon over aluminium.
        foreach (var material in model.Materials.Where(m => m.Name == "shuttleUV3")) {

            (material.Metallic, material.Roughness) = (0.7f, 0.34f);

        }

        return Join("radiators", model);

    }

    // Cuts every triangle in four.
    private static void Divide(ModelData model) {

        var vertices = model.Vertices.ToList();
        var indices = new List<uint>();
        var halves = new Dictionary<(uint, uint), uint>();

        uint Half(uint a, uint b) {

            var key = a < b ? (a, b) : (b, a);

            if (!halves.TryGetValue(key, out var middle)) {

                var (p, q) = (vertices[(int)a], vertices[(int)b]);

                halves[key] = middle = (uint)vertices.Count;
                vertices.Add(new MeshVertex((p.Position + q.Position) * 0.5f, float3.Normalize(p.Normal + q.Normal), (p.Uv + q.Uv) * 0.5f) { Tangent = p.Tangent });

            }

            return middle;

        }

        for (var p = 0; p < model.Primitives.Length; p++) {

            var primitive = model.Primitives[p];
            var first = indices.Count;

            for (var i = primitive.FirstIndex; i < primitive.FirstIndex + primitive.IndexCount; i += 3) {

                var (a, b, c) = (model.Indices[i], model.Indices[i + 1], model.Indices[i + 2]);
                var (ab, bc, ca) = (Half(a, b), Half(b, c), Half(c, a));

                indices.AddRange([a, ab, ca, ab, b, bc, ca, bc, c, ab, bc, ca]);

            }

            model.Primitives[p] = new PrimitiveData(first, indices.Count - first, primitive.Material);

        }

        (model.Vertices, model.Indices) = ([.. vertices], [.. indices]);

    }

    // Leaves out the triangles that `keep` turns down, by corners and normal.
    public static void Keep(ModelData model, Func<Vector3, Vector3, Vector3, Vector3, bool> keep) {

        var indices = new List<uint>();

        for (var p = 0; p < model.Primitives.Length; p++) {

            var primitive = model.Primitives[p];
            var first = indices.Count;

            for (var i = primitive.FirstIndex; i < primitive.FirstIndex + primitive.IndexCount; i += 3) {

                var (a, b, c) = (At(model, i), At(model, i + 1), At(model, i + 2));
                var normal = Vector3.Cross(b - a, c - a);

                if (normal.LengthSquared() > 0 && keep(a, b, c, Vector3.Normalize(normal))) {

                    indices.AddRange([model.Indices[i], model.Indices[i + 1], model.Indices[i + 2]]);

                }

            }

            model.Primitives[p] = new PrimitiveData(first, indices.Count - first, primitive.Material);

        }

        model.Indices = [.. indices];

    }

    private static Vector3 At(ModelData model, int index) {

        var p = model.Vertices[model.Indices[index]].Position;

        return new Vector3(p.X, p.Y, p.Z);

    }

    // Draws in what would stand out through the hull, `clear` short of it, and brings what reaches past the share `edge` of the way right up to it.
    private static void Within(ModelData model, HullProfile outline, float clear, float edge) {

        for (var i = 0; i < model.Vertices.Length; i++) {

            ref var v = ref model.Vertices[i];
            var (angle, radius) = HullProfile.Around(new Vector3(v.Position.X, v.Position.Y, v.Position.Z));
            var most = outline.Radius(angle) - clear;

            if (radius <= most * MathF.Min(edge, 1)) {

                continue;

            }

            var p = HullProfile.Around(angle, most, v.Position.Y);

            v.Position = new float3(p.X, p.Y, p.Z);

        }

    }

    // Pictures without cover go as JPEG, a fraction of the size on disk.
    public static ModelData Slim(ModelData model) {

        foreach (var texture in model.Textures) {

            if (texture.Jpeg is null && texture.Width > 256 && !texture.Pixels.Where((_, i) => i % 4 == 3).Any(a => a < 255)) {

                texture.Jpeg = SourceModel.EncodeJpeg(texture);

            }

        }

        return model;

    }

    // Models that lie in one frame as one.
    public static ModelData Join(string name, params ModelData[] models) {

        var (vertices, indices, primitives, materials, textures) = (new List<MeshVertex>(), new List<uint>(), new List<PrimitiveData>(), new List<MaterialData>(), new List<TextureData>());

        foreach (var model in models) {

            var (vertex, index, material, texture) = ((uint)vertices.Count, indices.Count, materials.Count, textures.Count);

            int Moved(int slot) => slot < 0 ? slot : slot + texture;

            vertices.AddRange(model.Vertices);
            indices.AddRange(model.Indices.Select(i => i + vertex));
            primitives.AddRange(model.Primitives.Where(p => p.IndexCount > 0).Select(p => new PrimitiveData(p.FirstIndex + index, p.IndexCount, p.Material + material)));
            textures.AddRange(model.Textures);

            materials.AddRange(model.Materials.Select(m => new MaterialData {

                Name = m.Name,
                BaseColor = m.BaseColor,

                Metallic = m.Metallic,
                Roughness = m.Roughness,
                Emissive = m.Emissive,

                NormalScale = m.NormalScale,
                OcclusionStrength = m.OcclusionStrength,

                BaseColorTexture = Moved(m.BaseColorTexture),
                MetallicRoughnessTexture = Moved(m.MetallicRoughnessTexture),
                NormalTexture = Moved(m.NormalTexture),
                OcclusionTexture = Moved(m.OcclusionTexture),
                EmissiveTexture = Moved(m.EmissiveTexture),

                AlphaMode = m.AlphaMode,
                AlphaCutoff = m.AlphaCutoff,
                DoubleSided = m.DoubleSided,

            }));

        }

        return new ModelData {

            Name = name,

            Vertices = [.. vertices],
            Indices = [.. indices],

            Primitives = [.. primitives],
            Meshes = [new MeshRange(0, primitives.Count, name)],
            Instances = [new MeshInstance(0, float4x4.Identity)],

            Materials = [.. materials],
            Textures = [.. textures],

        };

    }

}
