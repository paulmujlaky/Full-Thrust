using System.Numerics;
using FullThrust.Assets;
using FullThrust.ModelGen.Ksp;

namespace FullThrust.ModelGen.Vehicles;

// Where Falcons leave from and come back to: the two launch stands with their strongbacks from Tundra Exploration, the drone ship from
// Kartoffelkuchen's SpaceX Launch Vehicles (all rights reserved both, kept under external/ for private use and never committed), and
// the landing zones from Fossil Industries' SpaceX Landing Pads (MIT). Stands are written in the site's frame, x east and z south,
// with the strongback on the south side and the vehicle's axis at the centre; the layout printed here is what data/celestial names.
public static class FalconPads {

    private const float Scale = 1.464f;

    // Top of the concrete the stands rest on.
    private const float Platform = 9;

    // The octaweb's attach node over the lips of its nozzles, in mod units.
    private const float NodeOverLip = 0.1691f;

    // The barge is drawn 102.8 m long; the ship is 91.4 m.
    private const float ShipScale = 0.889f;

    // Brings LZ-1's round pad to the 86 m of the real one.
    private const float ZoneScale = 1.13f;

    private const int Textures = 2048;

    private static readonly Matrix4x4 South = MuModelBuilder.MirrorZ * Matrix4x4.CreateRotationY(MathF.PI);

    private static string _root = "";

    public static void Stands(string source, string modelsRoot) {

        _root = modelsRoot;

        SlcForty(new MuScene(Path.Combine(source, "TE_Ghidorah_Erector_3.mu")));
        Heavy(new MuScene(Path.Combine(source, "TE_Ghidorah_Erector.mu")));

    }

    // The stand at SLC-40, with a strongback whose arms hold the second stage.
    private static void SlcForty(MuScene scene) {

        var node = scene.Origin(scene.Find("node_stack_top"));
        var place = Place(node, -1.277f);

        Print("slc-40 mount height", new Vector3(0, Lip(node, place), 0));

        var tower = scene.Find("3degrees");
        var left = scene.Find("ArmLeft");
        var right = scene.Find("ArmRight");

        Write("site/falcon/slc-40-stand", Vector3.Zero, b => b.Add(scene, scene.File.Root, place, n => n == tower || n.Name.StartsWith("CLAMP_STICK", StringComparison.Ordinal)));
        Write("site/falcon/slc-40-tower", Pivot(scene, tower, place), b => b.Add(scene, tower, place, n => n == left || n == right));
        Write("site/falcon/slc-40-arm-left", Pivot(scene, left, place), b => b.Add(scene, left, place));
        Write("site/falcon/slc-40-arm-right", Pivot(scene, right, place), b => b.Add(scene, right, place));

        // One hold-down's jaw; the site places four round the vehicle.
        var jaw = scene.Find("CLAMP_STICK_1");

        Write("site/falcon/slc-40-clamp", Pivot(scene, jaw, place), b => b.Add(scene, jaw, place));

    }

    // LC-39A's, wide enough for the three cores of Falcon Heavy.
    private static void Heavy(MuScene scene) {

        var node = scene.Origin(scene.Find("node_stack_top"));
        var place = Place(node, 0.0806f);

        Print("lc-39a mount height", new Vector3(0, Lip(node, place), 0));

        var tower = scene.Find("TEL_3");
        var left = scene.Find("Arm_L");
        var right = scene.Find("Arm_R");
        var clamps = Enumerable.Range(1, 8).Select(i => scene.Find($"Clamp{i}")).ToArray();

        bool Jaw(MuObject n) => n.Name.EndsWith("_pull", StringComparison.Ordinal);

        Write("site/falcon/lc-39a-stand", Vector3.Zero, b => b.Add(scene, scene.File.Root, place, n => n == tower || n.Name is "BaseF9" or "Clamp9" or "Clamp10" || Jaw(n)));
        Write("site/falcon/lc-39a-tower", Pivot(scene, tower, place), b => b.Add(scene, tower, place, n => n == left || n == right || n.Name == "Retraction_Base_30"));
        Write("site/falcon/lc-39a-arm-left", Pivot(scene, left, place), b => b.Add(scene, left, place));
        Write("site/falcon/lc-39a-arm-right", Pivot(scene, right, place), b => b.Add(scene, right, place));

        var jaw = clamps[1].Children.First(Jaw);

        Write("site/falcon/lc-39a-clamp", Pivot(scene, jaw, place), b => b.Add(scene, jaw, place));

        foreach (var clamp in clamps) {

            var at = Pivot(scene, clamp.Children.First(Jaw), place);
            var back = Vector3.TransformNormal(-Vector3.UnitZ, scene.World(clamp) * place);

            Console.WriteLine($"  {clamp.Name} jaw at {at:F3}, pulls back along {Vector3.Normalize(back):F2}");

        }

    }

    public static void DroneShip(string source, string modelsRoot) {

        _root = modelsRoot;

        var scene = new MuScene(Path.Combine(source, "SpaceX_Barge.mu"));

        // Its length runs along z, bow to the north, and its deck is y = 0.
        var place = Matrix4x4.CreateScale(ShipScale) * MuModelBuilder.MirrorZ * Matrix4x4.CreateRotationY(MathF.PI / 2);
        var deck = Surface(scene, place, 6, 6);

        Write("site/drone-ship/drone-ship", new Vector3(0, deck, 0), b => b.Add(scene, scene.File.Root, place));

    }

    public static void LandingZones(string source, string modelsRoot) {

        _root = modelsRoot;

        foreach (var (part, name, turf) in new[] { ("LZ1", "landing-zone-1", "LZ1Grass"), ("LZ2", "landing-zone-2", "LZ2Grass") }) {

            var scene = new MuScene(Path.Combine(source, part, part + ".mu"));
            var scale = part == "LZ1" ? ZoneScale : 1;
            var place = Matrix4x4.CreateScale(scale) * MuModelBuilder.MirrorZ;
            var top = Surface(scene, place, 3, 3);

            // The turf round it would not match the ground here, and the second paint scheme lies on the first.
            Write("site/landing/" + name, new Vector3(0, top, 0), b => b.Add(scene, scene.File.Root, place, n => n.Name == turf || n.Name == "LZ1WhiteContainer"));

        }

    }

    // Puts the vehicle's axis at the centre and the stand's underside on the platform.
    private static Matrix4x4 Place(Vector3 node, float underside) {

        return Matrix4x4.CreateTranslation(-node.X, -underside, -node.Z) * Matrix4x4.CreateScale(Scale) * South * Matrix4x4.CreateTranslation(0, Platform, 0);

    }

    private static float Lip(Vector3 node, Matrix4x4 place) => Vector3.Transform(node - new Vector3(0, NodeOverLip, 0), place).Y;

    private static Vector3 Pivot(MuScene scene, MuObject node, Matrix4x4 place) => Vector3.Transform(scene.Origin(node), place);

    // Height of the topmost face over a point.
    private static float Surface(MuScene scene, Matrix4x4 place, float x, float z) {

        var top = float.MinValue;

        foreach (var node in scene.File.Root.Descendants().Where(n => n.Rendered && n.Mesh is not null)) {

            var world = scene.World(node) * place;
            var points = node.Mesh!.Positions.Select(p => Vector3.Transform(new Vector3(p.X, p.Y, p.Z), world)).ToArray();

            foreach (var indices in node.Mesh.Submeshes) {

                for (var i = 0; i + 2 < indices.Length; i += 3) {

                    var a = points[indices[i]];
                    var ab = points[indices[i + 1]] - a;
                    var ac = points[indices[i + 2]] - a;
                    var area = ab.X * ac.Z - ab.Z * ac.X;

                    if (MathF.Abs(area) < 1e-6f) {

                        continue;

                    }

                    var u = ((x - a.X) * ac.Z - (z - a.Z) * ac.X) / area;
                    var v = ((z - a.Z) * ab.X - (x - a.X) * ab.Z) / area;

                    if (u >= 0 && v >= 0 && u + v <= 1) {

                        top = MathF.Max(top, a.Y + ab.Y * u + ac.Y * v);

                    }

                }

            }

        }

        return top;

    }

    private static void Print(string name, Vector3 at) => Console.WriteLine($"  {name}: {at:F3}");

    private static void Write(string name, Vector3 pivot, Action<MuModelBuilder> add) {

        var builder = new MuModelBuilder(Textures);

        add(builder);

        var model = RocketKit.Placed(builder.Build(Path.GetFileName(name)), Brutal.Numerics.float4x4.CreateTranslation(-pivot.X, -pivot.Y, -pivot.Z));
        var output = Path.Combine(_root, name + ".glb");

        model.ComputeBounds();
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        GltfModelWriter.WriteGlb(model, output, "FullThrust.ModelGen");

        Console.WriteLine($"{name}.glb at {pivot:F3}: {model.TriangleCount} triangles, bounds {model.BoundsMin} .. {model.BoundsMax}");

    }

}
