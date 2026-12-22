using System.Numerics;
using FullThrust.Assets;
using FullThrust.ModelGen.Ksp;

namespace FullThrust.ModelGen.Vehicles;

// Starship's Pad B from F3's GSE (a Kerbal Space Program mod by F3, with parts and terrain by the Starship Launch Expansion and
// Starship Ground Extensions teams; all rights reserved, kept under external/f3s-gse for private use and never committed).
// Every model is written about its own pivot in the site's frame, x towards the vehicle from the tower and z along the trench,
// and the layout printed here is what the site's structures in data/celestial name.
public static class PadB {

    private const string Folder = "site/pad-b/";

    private const float PartScale = 1.6f;
    private const float MountScale = 1.6512f;

    // Site heights: the platform's top over the terrain, and the mount's origin over that top.
    private const float Platform = 12.1f;
    private const float MountOverPlatform = 4.46f;

    // Mount to tower axis, which brings the ship quick disconnect's tip to the hull.
    private const float TowerX = -33;

    private const int LargeTextures = 2048;

    // The game holds textures uncompressed, so everything seen from further off than the ground is halved.
    private const int PartTextures = 1024;

    private const float BlackSteel = 0.042f;
    private const float PulleySteel = 0.16f;

    private static readonly Vector3 TowerAxis = new(-0.90f, 0, 0.36f);

    // The tower's arms leave it along (-x, -z); that diagonal becomes +x.
    private static readonly Matrix4x4 FaceMount = new(-Half, 0, -Half, 0, 0, 1, 0, 0, -Half, 0, Half, 0, 0, 0, 0, 1);

    private const float Half = 0.70710678f;

    private static string _output = "";
    private static string _only = "";

    public static void Build(string source, string modelsRoot, string only) {

        _output = Path.Combine(modelsRoot, Folder);
        _only = only;

        Directory.CreateDirectory(_output);

        var parts = Path.Combine(source, "F3's GSE");
        var ground = Path.Combine(source, "StarshipGroundExtensions", "Starbase", "LaunchSite", "LaucnhSite.mu");

        Parallel.Invoke(new ParallelOptions { MaxDegreeOfParallelism = 4 },
            () => Mount(new MuScene(Path.Combine(parts, "OLM_B2.mu"))),
            () => Tower(Path.Combine(parts, "OLIT_2.mu"), Path.Combine(parts, "Pad_B_Chopsticks.mu"), Path.Combine(parts, "Sqd_2.mu")),
            () => Ground(new MuScene(ground)));

    }

    private static void Ground(MuScene scene) {

        var center = scene.Origin(scene.Find("Pad2Point"));

        // The trench runs along (0.927, -0.374) in the source; that becomes z, and the open side of the platform x.
        var turn = new Matrix4x4(0.374f, 0, 0.927f, 0, 0, 1, 0, 0, 0.927f, 0, -0.374f, 0, 0, 0, 0, 1);
        var top = 10.16f;

        Write("ground", new Vector3(0, Platform - top, 0), 300000, 0.1f, 12, builder => builder.Add(scene, scene.File.Root, Matrix4x4.CreateTranslation(-center) * turn));

    }

    private static void Mount(MuScene scene) {

        var place = Matrix4x4.CreateScale(MountScale) * MuModelBuilder.MirrorZ * Matrix4x4.CreateTranslation(0, Platform + MountOverPlatform, 0);
        var arms = scene.Find("Qd Arms");
        var hoods = scene.Find("Bqds");
        var moving = new[] { "Cube.453", "Cube.045", "BQD Door Hinge.001", "BQD Door Hinge.002" }.Select(name => hoods.Children.First(c => c.Name == name)).ToArray();
        var retract = hoods.Clips.First(c => c.Name == "Bqd");

        Print("mount node", Vector3.Transform(scene.Origin(scene.Find("MountNode")), place));

        Write("mount", Vector3.Zero, 320000, 0.05f, 12, builder => builder.Add(scene, scene.File.Root, place, n => n == arms || moving.Contains(n)));

        for (var i = 0; i < moving.Length; i++) {

            var node = moving[i];

            Hinge(scene, node, retract, node.Name, place);
            Write($"booster-qd-{(i < 2 ? "hood" : "door")}-{(i % 2 == 0 ? "a" : "b")}", Pivot(scene, node, place), i < 2 ? 14000 : 3000, 0.04f, 255, builder => builder.Add(scene, node, place));

        }

        // One hold-down arm with the pad it carries, and its strut; the site places them round the ring.
        var swing = arms.Parent!.Clips.First(c => c.Name == "Arm");
        var arm = arms.Children.First(c => c.Name == "ClampArm");
        var at = scene.Origin(arm);
        var carried = arms.Children.Where(c => (scene.Origin(c) - at).Length() < 0.05f).ToArray();
        var strut = arms.Children.Where(c => !carried.Contains(c)).MinBy(c => Aside(scene.Origin(c)))!;

        Hinge(scene, arm, swing, "Qd Arms/" + arm.Name, place);
        Write("clamp", Pivot(scene, arm, place), 6000, 0.05f, 255, builder => Array.ForEach(carried, c => builder.Add(scene, c, place)), 0.03f);

        Hinge(scene, strut, swing, "Qd Arms/" + strut.Name, place);
        Write("clamp-strut", Pivot(scene, strut, place), 1000, 0.05f, 255, builder => builder.Add(scene, strut, place));

        foreach (var name in new[] { "WaterEmpty", "TrenchEmpty", "DssEmpty", "PlumeEmpty" }) {

            foreach (var node in scene.File.Root.Descendants().Where(n => n.Name.StartsWith(name, StringComparison.Ordinal))) {

                Print(node.Name, Vector3.Transform(scene.Origin(node), place));

            }

        }

    }

    private static float Aside(Vector3 p) => p.Z > 0 ? MathF.Abs(p.X) : float.MaxValue;

    private static void Tower(string towerPath, string armsPath, string disconnectPath) {

        var tower = new MuScene(towerPath);
        var place = Matrix4x4.CreateTranslation(-TowerAxis) * FaceMount * Matrix4x4.CreateTranslation(TowerX, Platform, 0);

        Write("tower", new Vector3(TowerX, Platform, 0), 200000, 0.05f, 12, builder => builder.Add(tower, tower.File.Root, place, n => n.Name.StartsWith("FullClad", StringComparison.Ordinal)));
        Print("tower vent", Vector3.Transform(tower.Origin(tower.Find("TowerVent")), place));

        Arms(new MuScene(armsPath), tower, place);
        ShipDisconnect(new MuScene(disconnectPath), tower, place);

    }

    private static void Arms(MuScene scene, MuScene tower, Matrix4x4 towerPlace) {

        var place = Join(scene, "node_stack_connect01", tower, "node_stack_connect01", towerPlace);
        var carriage = scene.Find("Chopsticks");
        var left = carriage.Children.First(c => c.Name == "Arm2");
        var right = carriage.Children.First(c => c.Name == "Arm1");
        var cables = scene.File.Root.Descendants().Where(n => n.Parent?.Name == "PulleyAnim" && n.Name.StartsWith("PulleyCables", StringComparison.Ordinal)).ToArray();

        Write("arms-pulleys", new Vector3(TowerX, Platform, 0), 25000, 0.05f, 255, builder => builder.Add(scene, scene.File.Root, place, n => n == carriage || cables.Contains(n)));
        Write("arms-carriage", Pivot(scene, carriage, place), 35000, 0.05f, 255, builder => builder.Add(scene, carriage, place, n => n == left || n == right));
        Write("arm-left", Pivot(scene, left, place), 45000, 0.05f, 255, builder => builder.Add(scene, left, place));
        Write("arm-right", Pivot(scene, right, place), 45000, 0.05f, 255, builder => builder.Add(scene, right, place));
        Write("arms-cables", Pivot(scene, cables[0], place), 400, 0, 255, builder => Array.ForEach(cables, c => builder.Add(scene, c, place)));

    }

    private static void ShipDisconnect(MuScene scene, MuScene tower, Matrix4x4 towerPlace) {

        var place = Join(scene, "node_stack_connect02", tower, "node_stack_connect02", towerPlace);
        var arm = scene.Find("Qd Hinge");

        // Hoses on the plate hang from the part's root, but travel with the arm.
        bool Fixed(MuObject node) => node.Mesh is null || !node.Rendered || node.Mesh.Positions.Average(p => Vector3.Transform(new Vector3(p.X, p.Y, p.Z), scene.World(node)).X) > 0;

        Hinge(scene, arm, arm.Parent!.Clips.First(c => c.Name == "Hinge"), arm.Name, place);
        Write("ship-qd-base", Pivot(scene, arm, place), 15000, 0.05f, 255, builder => builder.Add(scene, scene.File.Root, place, n => n == arm || !Fixed(n)));

        Write("ship-qd-arm", Pivot(scene, arm, place), 110000, 0.05f, 255, builder => {

            builder.Add(scene, arm, place);

            foreach (var hose in scene.File.Root.Children.Where(c => c != arm && !Fixed(c))) {

                builder.Add(scene, hose, place);

            }

        });

    }

    // Part to site, with the part's attach node on the other's and facing against it.
    private static Matrix4x4 Join(MuScene part, string node, MuScene other, string otherNode, Matrix4x4 otherPlace) {

        var facing = Vector3.TransformNormal(Vector3.UnitZ, other.World(other.Find(otherNode)) * otherPlace);
        var scaled = Matrix4x4.CreateScale(PartScale) * MuModelBuilder.MirrorZ;
        var own = Vector3.TransformNormal(Vector3.UnitZ, part.World(part.Find(node)) * scaled);
        var turned = scaled * Matrix4x4.CreateRotationY(MathF.Atan2(own.Z, own.X) - MathF.Atan2(-facing.Z, -facing.X));

        return turned * Matrix4x4.CreateTranslation(Vector3.Transform(other.Origin(other.Find(otherNode)), otherPlace) - Vector3.Transform(part.Origin(part.Find(node)), turned));

    }

    private static Vector3 Pivot(MuScene scene, MuObject node, Matrix4x4 place) => Vector3.Transform(scene.Origin(node), place);

    // Prints the turn a clip gives an object, as an axis and angle in the site's frame.
    private static void Hinge(MuScene scene, MuObject node, MuClip clip, string path, Matrix4x4 place) {

        float Key(string part, bool last) {

            var keys = clip.Curves.First(c => c.Path == path && c.Property == "m_LocalRotation." + part).Keys;

            return (last ? keys[^1] : keys[0]).Y;

        }

        var from = new Quaternion(Key("x", false), Key("y", false), Key("z", false), Key("w", false));
        var to = new Quaternion(Key("x", true), Key("y", true), Key("z", true), Key("w", true));
        var turn = Quaternion.Normalize(to * Quaternion.Inverse(from));
        var axis = new Vector3(turn.X, turn.Y, turn.Z);
        var angle = 2 * MathF.Atan2(axis.Length(), turn.W) * 180 / MathF.PI;

        // A mirrored frame turns the other way about the same axis.
        axis = -Vector3.Normalize(Vector3.TransformNormal(axis, scene.World(node.Parent!) * place));

        Console.WriteLine($"  {node.Name}: turns {(angle > 180 ? angle - 360 : angle):F1} deg about {axis:F3}");

    }

    private static void Print(string name, Vector3 at) => Console.WriteLine($"  {name} at {at:F2}");

    private static void Write(string name, Vector3 pivot, int triangles, float smallest, float uniform, Action<MuModelBuilder> fill, float cell = 0.0005f) {

        if (!name.StartsWith(_only, StringComparison.Ordinal)) {

            return;

        }

        var builder = new MuModelBuilder(name == "ground" ? LargeTextures : PartTextures);

        fill(builder);

        var model = builder.Build(name);
        var before = model.TriangleCount;

        // Everything was placed in the site's frame; the pivot becomes the model's origin.
        for (var i = 0; i < model.Vertices.Length; i++) {

            model.Vertices[i].Position -= new Brutal.Numerics.float3(pivot.X, pivot.Y, pivot.Z);

        }

        MeshCleaner.Weld(model, smallest, uniform, cell);
        Decimator.Reduce(model, triangles);
        MeshCleaner.Crease(model, 40);

        // The mod leaves its chopsticks in their modeller's default grey; the real ones are black steel.
        if (name.StartsWith("arm", StringComparison.Ordinal) && name != "arms-cables") {

            foreach (var material in model.Materials.Where(m => !m.Name.Contains("lights", StringComparison.Ordinal))) {

                var shade = material.Name.StartsWith("Pulley", StringComparison.Ordinal) ? PulleySteel : BlackSteel;

                material.BaseColor = new Brutal.Numerics.float4(shade, shade, shade, 1);

            }

        }

        // Plain colours run from pure black to bare white; real paint does not.
        foreach (var material in model.Materials.Where(m => m.BaseColorTexture < 0)) {

            var color = material.BaseColor;

            material.BaseColor = new Brutal.Numerics.float4(Math.Clamp(color.X, 0.025f, 0.5f), Math.Clamp(color.Y, 0.025f, 0.5f), Math.Clamp(color.Z, 0.025f, 0.5f), 1);

        }

        foreach (var texture in model.Textures) {

            if (!model.Materials.Any(m => m.AlphaMode == AlphaMode.Mask && m.BaseColorTexture >= 0 && model.Textures[m.BaseColorTexture] == texture)) {

                texture.Jpeg = SourceModel.EncodeJpeg(texture);

            }

        }

        model.ComputeBounds();

        var output = Path.Combine(_output, name + ".glb");

        GltfModelWriter.WriteGlb(model, output, "FullThrust.ModelGen");
        Console.WriteLine($"{Folder}{name}.glb: {before} to {model.TriangleCount} triangles, {new FileInfo(output).Length / 1024} KiB, pivot {pivot:F3}, bounds {model.BoundsMin} .. {model.BoundsMax}");

    }

}
