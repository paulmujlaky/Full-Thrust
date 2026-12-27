using System.Numerics;
using Brutal.Numerics;
using FullThrust.Assets;
using FullThrust.ModelGen.Ksp;
using static FullThrust.ModelGen.Vehicles.PartWriter;

namespace FullThrust.ModelGen.Vehicles;

// SLS Block 1 and Orion from Benjee10's Artemis Construction Kit, put together as its own craft file does; Launch Complex 39's pad by VaNnadin (CC BY-NC-SA),
// NASA's own model of Mobile Launcher 1, its swing arms from AlphaMensae's Modular Launch Pads (CC BY-NC-SA) and the lightning towers of Tundra's Space Center.
public sealed class Artemis {

    // Bring the core stage to 8.4 m across, and Orion's crew module to 5.02 m.
    private const float LaunchScale = 1.68f;
    private const float OrionScale = 1.62f;

    // Brings the RS-25's bell to its own 2.4 m.
    private const float EngineScale = 1.5f;

    // The launcher is drawn in halves of a hundred metres, and its tower's arms so that one size reaches the core stage and the other the narrower stages over it.
    private const float LauncherScale = 50;
    private const float ArmScale = 0.8f;
    private const float LongArmScale = 0.92f;

    // Tundra's towers are a good two thirds as tall as the real ones' 181 m, and stand closer in.
    private const float TowerScale = 1.464f;
    private const float TowerHeight = 2.06f;

    private const int HullTextures = 2048;
    private const int PartTextures = 1024;

    // The craft's axis, and the heights in it where the stages meet: the boosters' skirts, the core's adapter, the spacecraft's adapter, and the heat shield.
    private static readonly Vector3 Axis = new(0.1906f, 0, -0.6402f);
    private const float Foot = 2.0f;
    private const float Upper = 43.665f;
    private const float Service = 47.70f;
    private const float Crew = 49.529f;

    // Other paint schemes and mounts that share the parts' files.
    private static readonly HashSet<string> Hidden = [
        "BlackBody", "Rings", "NoseTan", "TanBody", "ForwardConnectionTan", "Left", "DCSSlength", "dualEngine", "1875attach", "25attach", "sts-mount", "innerGlow",
        "thrustStructure_pipeBracket_grey", "thrustStructure_pipeBracket_white", "engineSection_foil", "orionCapsuleA", "orionCapsuleB", "orionWindowFrameA", "orionWindowFrameB",
        "orionHeatShieldA", "orionHeatShieldB", "orion_SMtank_stack", "forwardBayCoverA", "forwardBayCoverB", "fairingPanel_short", "AJ10_shield", "LIDS", "sepMotor_flat", "sepMotor_angleLeft",
    ];

    private readonly string _kit;
    private readonly string _external;
    private readonly PartWriter _parts;

    private Artemis(string external, string modelsRoot) {

        _external = external;
        _kit = Path.Combine(external, "artemis", "Benjee10_Orion_v1.4.0", "GameData");
        _parts = new PartWriter(modelsRoot, Skip);

    }

    public static void Build(string external, string modelsRoot) {

        var artemis = new Artemis(external, modelsRoot);

        artemis.Launcher();
        artemis.Orion();
        artemis.Pad();

    }

    private static bool Skip(MuObject node) => Hidden.Contains(node.Name);

    private MuScene Part(string path) {

        var scene = new MuScene(Path.Combine(_kit, path + ".mu"));

        // The darker of the foam's two shades.
        for (var i = 0; i < scene.File.Textures.Count; i++) {

            scene.File.Textures[i] = scene.File.Textures[i] is "SLS_1_diff" or "SLS_2_diff" ? scene.File.Textures[i] + "_dark" : scene.File.Textures[i];

        }

        return scene;

    }

    private MuScene Sls(string name) => Part($"Benjee10_Orion/SLS/Parts/{name}");

    private MuScene Capsule(string name) => Part($"Benjee10_Orion/Orion/Parts/orion_{name}");

    // Where the craft file puts a part.
    private static Matrix4x4 At(float x, float y, float z, Quaternion? turn = null) => Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(turn ?? Quaternion.Identity)) * Matrix4x4.CreateTranslation(new Vector3(x, y, z) - Axis);

    private static Matrix4x4 At(float y) => At(Axis.X, y, Axis.Z);

    private static Matrix4x4 From(float foot, float scale) => Matrix4x4.CreateTranslation(0, -foot, 0) * Matrix4x4.CreateScale(scale) * MuModelBuilder.MirrorZ;

    private void Launcher() {

        var core = From(Foot, LaunchScale);
        var tank = Sls("SLS_coreStage");
        var section = Sls("SLS_engineSection");
        var adapter = Sls("SLS_LVSA");
        var engine = Part("Benjee10_Orion/SSME/Parts/rmm_cotopaxi");
        var boot = engine.Find("sls-mount");

        // The craft's four engines, in their places and turns.
        var mounts = new[] {
            At(-1.0414f, 2.2971f, -1.8721f),
            At(-1.0414f, 2.2971f, 0.5918f, new Quaternion(0, 0.70711f, 0, 0.70711f)),
            At(1.4226f, 2.2971f, 0.5918f, new Quaternion(0, 1, 0, 0)),
            At(1.4226f, 2.2971f, -1.8721f, new Quaternion(0, 0.70711f, 0, -0.70711f)),
        };

        _parts.Write("kits/sls/core", HullTextures, b => {

            b.Add(tank, tank.File.Root, At(24.3781f) * core, Skip);
            b.Add(section, section.File.Root, At(5.0114f) * core, Skip);

            foreach (var mount in mounts) {

                b.Add(engine, boot, mount * core, Skip);

            }

        });

        // Drawn in to the width of the upper stage on top of it.
        var head = Height(adapter, "LVSA_topNode");
        var foot = Height(adapter, "LVSA_bottomNode");

        _parts.Write("kits/sls/stage-adapter", HullTextures, b => b.Add(adapter, adapter.File.Root, From(foot, LaunchScale), Skip), after: m => Narrow(m, (head - foot) * LaunchScale, OrionScale / LaunchScale));
        Print("core, adapter's foot and head", (24.3781f + Height(tank, "CS_topNode") - Foot) * LaunchScale, (40.8282f + foot - Foot) * LaunchScale, (40.8282f + head - Foot) * LaunchScale);

        // The first engine's bearing taken out of its model, so that every engine of the ring turns with it.
        var pivot = Height(engine, "gimbalTransform");
        var at = Vector3.Transform(Vector3.Zero, mounts[0] * MuModelBuilder.MirrorZ);
        var bearing = MathF.Atan2(-at.Z, at.X);

        _parts.Write("kits/sls/rs-25", PartTextures, b => b.Add(engine, engine.File.Root, From(pivot, EngineScale) * Matrix4x4.CreateRotationY(-bearing), n => Skip(n) || n == boot), after: m => Decimator.Reduce(m, 18_000));
        Print("rs-25 radius, azimuth, pivot, length", new Vector2(at.X, at.Z).Length() * LaunchScale, bearing * 180 / MathF.PI, (2.2971f + pivot - Foot) * LaunchScale, (pivot + 1.6f) * EngineScale);

        var body = Part("Benjee10_Orion/Booster/Parts/PC_5Seg_RSRM");
        var nose = Part("Benjee10_Orion/Booster/Parts/PC_Nose");
        var avionics = Part("Benjee10_Orion/Booster/Parts/PC_RSRM_Avionics");
        var struts = Part("Benjee10_Orion/Booster/Parts/PC_RSRM_RadialDecoupler");
        var separation = Part("Benjee10_Orion/BOLE/Parts/SLS_SRB_sepMotor");
        var nozzle = body.Find("Gimbal");
        var side = Matrix4x4.CreateTranslation(-(4.0282f - Axis.X), 0, 0) * core;
        var inward = new Quaternion(0, -0.70711f, 0, 0.70711f);

        _parts.Write("kits/sls/booster", HullTextures, b => {

            b.Add(body, body.File.Root, At(4.0282f, 14.7735f, -0.6401f, inward) * side, n => Skip(n) || n == nozzle || n.Name == "WhiteBody");
            b.Add(avionics, avionics.File.Root, At(4.0282f, 28.7322f, -0.6401f, inward) * side, Skip);
            b.Add(nose, nose.File.Root, At(4.0282f, 30.8342f, -0.6401f, new Quaternion(0, 0.92388f, 0, -0.38268f)) * side, Skip);
            b.Add(struts, struts.File.Root, At(4.0282f, 4.4735f, -0.6401f, new Quaternion(0, 1, 0, 0)) * side, Skip);
            b.Add(separation, separation.File.Root, At(3.6384f, 2.8735f, -1.7161f, new Quaternion(-0.06526f, 0.85862f, -0.49572f, -0.11304f)) * side, Skip);

        });

        var throat = Height(body, "Gimbal");

        _parts.Write("kits/sls/booster-nozzle", PartTextures, b => b.Add(body, nozzle, From(throat, LaunchScale)));
        Print("booster height, nozzle pivot, length", (30.8342f + 2.05f - Foot) * LaunchScale, (14.7735f + throat - Foot) * LaunchScale, (throat + 13.77f) * LaunchScale);

    }

    private void Orion() {

        var upper = From(Upper, OrionScale);
        var stage = Part("Benjee10_Orion/ICPS/Parts/Delta/DCSS/bluedog_DeltaIV_DCSS_5m");
        var ring = Capsule("stageAdapter_3-125");
        var cone = Capsule("SM_adapter");
        var rl10 = Part("Benjee10_Orion/ICPS/Parts/Centaur/bluedog_CentaurD_RL10B2");

        _parts.Write("kits/sls/icps", HullTextures, b => {

            b.Add(stage, stage.File.Root, At(43.1252f) * upper, Skip);
            b.Add(ring, ring.File.Root, At(46.0620f) * upper, Skip);
            b.Add(cone, cone.File.Root, At(47.1084f) * upper, Skip);

        }, after: m => Decimator.Reduce(m, 36_000));

        // Flown with its nozzle's skirt let down.
        rl10.Pose(rl10.File.Root.Descendants().First(n => n.Clips.Any(c => c.Name == "deploy")), "deploy", 1);

        var pivot = Height(rl10, "gimbalTransform");

        _parts.Write("kits/sls/rl10b-2", PartTextures, b => b.Add(rl10, rl10.File.Root, From(pivot, OrionScale), Skip));
        Print("icps length, rl10 pivot, length", (Service - Upper) * OrionScale, (40.0526f + pivot - Upper) * OrionScale, (pivot - Height(rl10, "thrustTransform")) * OrionScale);

        var service = From(Service, OrionScale);
        var tank = Capsule("SM_tank");
        var quad = Capsule("RCS");
        var pair = Capsule("auxThruster_2");
        var collar = Capsule("SM_decoupler");
        var aj10 = Part("Benjee10_sharedAssets/Parts/Engines/AJ10_v2");

        _parts.Write("kits/orion/service-module", HullTextures, b => {

            b.Add(tank, tank.File.Root, At(48.5161f) * service, Skip);
            b.Add(collar, collar.File.Root, At(49.6891f) * service, Skip);

            foreach (var place in new[] {
                At(0.1906f, 47.9255f, -1.8503f, new Quaternion(0, 0.70698f, -0.70723f, 0)),
                At(-1.0193f, 47.9255f, -0.6404f, new Quaternion(-0.50009f, 0.49991f, -0.50009f, -0.49991f)),
                At(0.1906f, 47.9255f, 0.5695f, new Quaternion(-0.70723f, 0, 0, -0.70698f)),
                At(1.4005f, 47.9255f, -0.6404f, new Quaternion(-0.50009f, -0.49991f, 0.50009f, -0.49991f)),
                At(0.1906f, 48.9997f, -1.8485f, new Quaternion(-0.50009f, 0.49991f, -0.50009f, 0.49991f)),
                At(0.1906f, 48.9997f, 0.5677f, new Quaternion(-0.50009f, 0.49991f, 0.50009f, -0.49991f)),
            }) {

                b.Add(quad, quad.File.Root, place * service, Skip);

            }

            foreach (var place in new[] {
                At(-0.4527f, 47.6552f, 0.0028f, new Quaternion(0.92388f, 0, -0.38268f, 0)),
                At(0.8339f, 47.6552f, 0.0028f, new Quaternion(0.38268f, 0, -0.92388f, 0)),
                At(0.8339f, 47.6552f, -1.2837f, new Quaternion(0.38268f, 0, 0.92388f, 0)),
                At(-0.4527f, 47.6552f, -1.2837f, new Quaternion(0.92388f, 0, 0.38268f, 0)),
            }) {

                b.Add(pair, pair.File.Root, place * service, Skip);

            }

        });

        var gimbal = Height(aj10, "gimbal");

        _parts.Write("kits/orion/aj10-190", PartTextures, b => b.Add(aj10, aj10.File.Root, From(gimbal, OrionScale), Skip));
        Print("service module length, aj10 pivot, length", (Crew - Service) * OrionScale, (47.6775f + gimbal - Service) * OrionScale, (gimbal + 0.76f) * OrionScale);

        // A panel's own frame faces out along +x already.
        var panel = Capsule("fairingPanel");

        _parts.Write("kits/orion/panel", PartTextures, b => b.Add(panel, panel.File.Root, From(0, OrionScale), Skip));
        Print("panel radius, height", (1.8324f - Axis.X) * OrionScale, (46.6179f - Service) * OrionScale);

        // A wing's faces in.
        var wing = Capsule("solarArray");
        var root = wing.Find("orion_solarArray");
        var folds = Moved(wing, root, "deploy");
        var outward = Matrix4x4.CreateScale(-OrionScale, OrionScale, OrionScale);

        _parts.Write("kits/orion/wing-mount", PartTextures, b => b.Add(wing, wing.File.Root, outward, n => Skip(n) || folds.ContainsKey(n)));
        _parts.Rig("kits/orion/wing", wing, root, "deploy", root, outward, PartTextures);
        Print("wing radius, height", new Vector2(1.2363f - Axis.X, -1.2441f - Axis.Z).Length() * OrionScale, (48.0945f - Service) * OrionScale);

        var crew = From(Crew, OrionScale);
        var cabin = Capsule("Capsule");
        var shield = Capsule("heatShield");
        var port = Part("Benjee10_sharedAssets/Parts/APAS/NDS");
        var cover = Capsule("forwardBayCover");

        _parts.Write("kits/orion/crew-module", HullTextures, b => {

            b.Add(cabin, cabin.File.Root, At(50.3787f) * crew, Skip);
            b.Add(shield, shield.File.Root, At(49.8692f) * crew, Skip);
            b.Add(port, port.File.Root, At(51.5505f) * crew, Skip);

        });

        _parts.Write("kits/orion/bay-cover", PartTextures, b => b.Add(cover, cover.File.Root, From(0, OrionScale), Skip));
        Print("bay cover height, docking face", (51.2801f - Crew) * OrionScale, (51.5505f + 0.26f - Crew) * OrionScale);

        _parts.Write("kits/orion/escape", HullTextures, b => {

            foreach (var (name, y) in new[] { ("abort_BPC", 51.5065f), ("abort_adapter", 53.0087f), ("abort_abortMotor", 55.1853f), ("abort_jetMotor", 56.8443f), ("abort_attitudeMotor", 57.8787f), ("abort_cone", 58.5520f) }) {

                var part = Capsule(name);

                b.Add(part, part.File.Root, At(y) * crew, Skip);

            }

        });

    }

    private void Pad() {

        // The vehicle stands over the trench, whose middle runs north and south at this x.
        var mount = new Vector3(-11, 0, -12);
        var ground = new MuScene(Path.Combine(_external, "lc-39", "asset", "VnDLC39.mu"));

        var place = MuModelBuilder.MirrorZ * Matrix4x4.CreateTranslation(-mount);

        _parts.Write("site/lc-39b/pad", HullTextures * 2, b => b.Add(ground, ground.Find("main"), place), after: Unlawn);
        _parts.Write("site/lc-39b/pad-equipment", HullTextures, b => b.Add(ground, ground.File.Root, place, n => n.Name == "main"), after: m => Decimator.Reduce(m, 40_000));

        // The rocket's axis is its origin and the tower stands along its +x, which is north here.
        var north = float4x4.CreateScale(LauncherScale) * float4x4.CreateRotationY(MathF.PI / 2);
        var launcher = GltfModelLoader.Load(Path.Combine(_external, "mobile-launcher", "launcher.glb"));

        Lighten(launcher);

        static bool Arm(float3 p) => p.Z > -17.3f && p.X > (p.Z < -14 ? 5.5f : 1.2f) && p.Y is > 95 and < 104;

        Save("site/lc-39b/launcher", launcher, north, (a, b, c) => !(Arm(a) && Arm(b) && Arm(c)));

        var hinge = new float3(8.2f, 98, -17.1f);

        // Turned out until its cabin just meets the crew module.
        var ajar = float4x4.CreateRotationY(4 * MathF.PI / 180);

        Save("site/lc-39b/crew-arm", launcher, north, (a, b, c) => Arm(a) && Arm(b) && Arm(c), float4x4.CreateTranslation(-hinge) * ajar);

        var bases = Path.Combine(_external, "launch-pads", "GameData", "ModularLaunchPads", "General_Bases");
        var arm = new MuScene(Path.Combine(bases, "SwingArmGeneralMedium.mu"));

        foreach (var (name, scale) in new[] { ("swing-arm", ArmScale), ("swing-arm-long", LongArmScale) }) {

            _parts.Write($"site/lc-39b/{name}", PartTextures, b => b.Add(arm, arm.File.Root, MuModelBuilder.MirrorZ * Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(MathF.PI / 2), Skip), after: m => Thin(m, 7_000));

        }

        var tundra = new MuScene(Path.Combine(_external, "tundra-space-center", "TundrasSpaceCenterV2.0.2", "GameData", "TundraSpaceCenter", "Pads", "TSC_39", "TSC_39B.mu"));

        _parts.Write("site/lc-39b/lightning-towers", PartTextures, b => b.Add(tundra, tundra.Find("TOWERS"), Matrix4x4.CreateTranslation(0, -4.77f, 0) * Matrix4x4.CreateScale(TowerScale, TowerHeight, TowerScale) * MuModelBuilder.MirrorZ, Skip), after: m => Thin(m, 30_000));

    }

    private void Save(string name, ModelData source, float4x4 place, Func<float3, float3, float3, bool> keep, float4x4? then = null) {

        var model = new ModelData { Name = Path.GetFileName(name), Vertices = source.Vertices, Indices = source.Indices, Primitives = source.Primitives, Meshes = source.Meshes, Instances = source.Instances, Materials = source.Materials, Textures = source.Textures };

        Keep(model, place, keep);

        if (then is { } last) {

            Keep(model, last, (_, _, _) => true);

        }

        _parts.Save(name, model);

    }

    // Bakes a model's placements into one mesh, with only the triangles `keep` takes by their corners.
    private static void Keep(ModelData model, float4x4 place, Func<float3, float3, float3, bool> keep) {

        var vertices = new List<MeshVertex>();
        var indices = new List<uint>();
        var primitives = new List<PrimitiveData>();

        foreach (var instance in model.Instances) {

            var whole = instance.Transform * place;
            var mesh = model.Meshes[instance.Mesh];

            for (var p = mesh.FirstPrimitive; p < mesh.FirstPrimitive + mesh.PrimitiveCount; p++) {

                var primitive = model.Primitives[p];
                var first = indices.Count;
                var moved = new Dictionary<uint, uint>();

                for (var i = primitive.FirstIndex; i + 2 < primitive.FirstIndex + primitive.IndexCount; i += 3) {

                    var corners = new[] { model.Indices[i], model.Indices[i + 1], model.Indices[i + 2] };
                    var points = corners.Select(c => float3.Transform(model.Vertices[c].Position, whole)).ToArray();

                    if (!keep(points[0], points[1], points[2])) {

                        continue;

                    }

                    for (var c = 0; c < 3; c++) {

                        if (!moved.TryGetValue(corners[c], out var index)) {

                            var vertex = model.Vertices[corners[c]];

                            vertex.Position = points[c];
                            vertex.Normal = float3.Normalize(float3.TransformNormal(vertex.Normal, whole));
                            index = (uint)vertices.Count;
                            vertices.Add(vertex);
                            moved[corners[c]] = index;

                        }

                        indices.Add(index);

                    }

                }

                if (indices.Count > first) {

                    primitives.Add(new PrimitiveData(first, indices.Count - first, primitive.Material));

                }

            }

        }

        model.Vertices = [.. vertices];
        model.Indices = [.. indices];
        model.Primitives = [.. primitives];
        model.Meshes = [new MeshRange(0, primitives.Count, model.Name)];
        model.Instances = [new MeshInstance(0, float4x4.Identity)];

    }

    // Lets the game's own ground show for the lawn that the level round the pad is painted with, and leaves out its edges.
    private static void Unlawn(ModelData model) {

        const float LeastBlue = 0.72f;
        const float Level = 0.5f;
        const float Edge = -5;

        static bool Low(float3 a, float3 b, float3 c) => MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) < Level;

        Keep(model, float4x4.Identity, (a, b, c) => MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) > Edge);

        var whole = new ModelData { Name = model.Name, Vertices = model.Vertices, Indices = model.Indices, Primitives = model.Primitives, Meshes = model.Meshes, Instances = model.Instances };

        Keep(model, float4x4.Identity, (a, b, c) => !Low(a, b, c));
        Keep(whole, float4x4.Identity, (a, b, c) => Low(a, b, c));

        var paint = model.Materials[0];
        var picture = model.Textures[paint.BaseColorTexture];
        var pixels = picture.Pixels;

        for (var i = 0; i < pixels.Length; i += 4) {

            pixels[i + 3] = (byte)(pixels[i + 2] < LeastBlue * pixels[i + 1] ? 0 : 255);

        }

        picture.Png = null;
        picture.Jpeg = null;

        // Bumps this wide need no more than half of the paint's detail.
        model.Textures[paint.NormalTexture] = Halve(model.Textures[paint.NormalTexture]);
        model.Materials = [paint, new MaterialData { Name = paint.Name + "-level", Metallic = paint.Metallic, Roughness = paint.Roughness, BaseColorTexture = paint.BaseColorTexture, NormalTexture = paint.NormalTexture, AlphaMode = AlphaMode.Mask }];

        var (vertices, indices) = ((uint)model.Vertices.Length, model.Indices.Length);

        model.Primitives = [.. model.Primitives, .. whole.Primitives.Select(p => new PrimitiveData(p.FirstIndex + indices, p.IndexCount, 1))];
        model.Vertices = [.. model.Vertices, .. whole.Vertices];
        model.Indices = [.. model.Indices, .. whole.Indices.Select(i => i + vertices)];
        model.Meshes = [new MeshRange(0, model.Primitives.Length, model.Name)];

    }

    // Its loose bars joined at their corners first, without which there is little to take away.
    private static void Thin(ModelData model, int triangles) {

        MeshCleaner.Weld(model, 0.03f, 14, 0.004f);
        Decimator.Reduce(model, triangles);
        MeshCleaner.Crease(model, 40);

    }

    private static TextureData Halve(TextureData picture) {

        var (width, height) = (picture.Width / 2, picture.Height / 2);
        var pixels = new byte[width * height * 4];

        for (var i = 0; i < pixels.Length; i++) {

            var (x, y) = (i / 4 % width * 2, i / 4 / width * 2);

            int At(int across, int down) => picture.Pixels[((y + down) * picture.Width + x + across) * 4 + i % 4];

            pixels[i] = (byte)((At(0, 0) + At(1, 0) + At(0, 1) + At(1, 1) + 2) / 4);

        }

        return new TextureData { Name = picture.Name, Width = width, Height = height, Pixels = pixels, Srgb = picture.Srgb };

    }

    // NASA draws the launcher darker and bluer than its grey steel is.
    private static void Lighten(ModelData model) {

        const float Share = 1.55f;

        foreach (var picture in model.Textures) {

            for (var i = 0; i < picture.Pixels.Length; i += 4) {

                var most = MathF.Max(picture.Pixels[i], MathF.Max(picture.Pixels[i + 1], picture.Pixels[i + 2]));

                for (var c = 0; c < 3; c++) {

                    picture.Pixels[i + c] = (byte)MathF.Min(float.Lerp(picture.Pixels[i + c], most, 0.88f) * Share, 235);

                }

            }

            picture.Png = null;
            picture.Jpeg = null;

        }

    }

    // Draws a model in towards its axis, more the higher up, to `share` of its width at `height`.
    private static void Narrow(ModelData model, float height, float share) {

        for (var i = 0; i < model.Vertices.Length; i++) {

            var p = model.Vertices[i].Position;
            var width = 1 + (share - 1) * Math.Clamp(p.Y / height, 0, 1);

            model.Vertices[i].Position = new float3(p.X * width, p.Y, p.Z * width);

        }

    }

}
