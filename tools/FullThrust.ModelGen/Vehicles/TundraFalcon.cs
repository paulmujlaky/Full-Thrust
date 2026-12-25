using System.Numerics;
using FullThrust.Assets;
using FullThrust.ModelGen.Ksp;

namespace FullThrust.ModelGen.Vehicles;

// The Falcon kit from Tundra Exploration's Ghidorah parts (a Kerbal Space Program mod by Damon and Tundra Aerospace; its art is all
// rights reserved, kept under external/tundra for private use and never committed). Unlike Starship's builder it keeps the pieces of a
// stage apart, each with its own base at y = 0, so the kit in data/kits can stack and stretch them to any vehicle's size.
public static class TundraFalcon {

    public const string Folder = "kits/falcon/";

    // The mod builds a 3.66 m vehicle 2.5 units wide.
    private const float Scale = 1.464f;

    // The satellite's lower end below its middle, and how far forward of its frame its bulk lies, in mod units.
    private const float SatelliteFoot = 1.058f;
    private const float SatelliteMiddle = 0.05f;

    private const int HullTextures = 2048;
    private const int PartTextures = 1024;

    private static readonly Matrix4x4 ToMetres = Matrix4x4.CreateScale(Scale) * MuModelBuilder.MirrorZ;

    // Older blocks of the same part, a decal sheet of booster numbers, and Falcon Heavy's fittings.
    private static readonly string[] Hidden = ["TE_23_F9_S1_Engine_SHELL_B3", "TE_23_F9_S1_Engine_SHELL_B4", "TE_23_F9_S1_Interstage_B4", "TE_23_F9_S1_Interstage_B4_FH", "TE_23_F9_S1_Interstage_B5_FH", "Block4", "TE_23_F9_S2_Tank_2", "TE_BOOSTERNAME", "TE_23_FH_1", "TE_23_FH_2", "Decal"];

    private static bool Skip(MuObject node) => Hidden.Contains(node.Name);

    public static void Build(string source, string modelsRoot) {

        var output = Path.Combine(modelsRoot, Folder);

        Directory.CreateDirectory(output);

        MuScene Part(string name) => new(Path.Combine(source, name + ".mu"));

        // First stage: engine section, tanks and interstage meet at their attach nodes.
        var section = Part("TE_23_F9_S1_Engine_Empty");
        var tank = Part("TE_23_F9_S1_Tank");
        var interstage = Part("TE_23_F9_S1_Interstage");
        var cone = Part("TE_23_FH_NoseCone");
        var merlin = Part("TE2_19_F9_Merlin_1D");

        var mount = merlin.Origin(merlin.Find("node_top")).Y;
        var gimbal = merlin.Origin(merlin.Find("gimbalTransform")).Y;
        var exit = merlin.Origin(merlin.Find("node_bottom")).Y;
        var engines = section.File.Root.Descendants().Where(n => n.Name.StartsWith("node_engine_", StringComparison.Ordinal)).Select(section.Origin).ToArray();

        // y = 0 is the lowest nozzle's lip, as it is for every stage.
        var floor = engines.Min(e => e.Y) - (mount - exit);

        foreach (var at in engines) {

            Console.WriteLine($"  merlin: radius {MathF.Sqrt(at.X * at.X + at.Z * at.Z) * Scale:F3}, azimuth {Azimuth(at):F1}, pivot y {(at.Y - (mount - gimbal) - floor) * Scale:F3}");

        }

        Console.WriteLine($"  merlin length {(gimbal - exit) * Scale:F3}");

        var sectionTop = section.Origin(section.Find("NODE_TOP")).Y;

        Write(output, "engine-section", HullTextures, b => b.Add(section, section.File.Root, Matrix4x4.CreateTranslation(0, -floor, 0) * ToMetres, Skip), (sectionTop - floor) * Scale);

        Body(output, "tank", tank, "NODE_DOWN", "NODE_TOP");
        Body(output, "interstage", interstage, "NODE_DOWN", "NODE_TOP");
        Body(output, "nose-cone", cone, "NODE_DOWN", null);

        // Second stage and what it carries.
        Body(output, "upper-tank", Part("TE_23_F9_S2_Tank"), "NODE_DOWN", "NODE_TOP");

        var adapter = Part("TE_23_F9_Fairing_Adapter");

        Body(output, "payload-adapter", adapter, "NODE_L", null, n => n.Name.Contains("_093_", StringComparison.Ordinal) || n.Name.Contains("_150_", StringComparison.Ordinal));

        Fairing(output, "fairing", Part("TE_23_F9_Fairing"), adapter);
        Fairing(output, "fairing-long", Part("TE_23_F9_Extended_Fairing"), adapter);

        // Engines about their gimbal pivots, nozzle down.
        Engine(output, "merlin-1d", merlin, "gimbalTransform", "node_bottom");
        Engine(output, "merlin-vacuum", Part("TE_23_F9_M1DV"), "gimbalTransform", "node_bottom");

        Satellite(output, Path.Combine(source, "..", "..", "..", "TundraTechnologies", "Parts", "Sats"));

    }

    // An Iridium satellite standing on its end with its solar panels folded against its sloping sides.
    private static void Satellite(string output, string source) {

        var body = new MuScene(Path.Combine(source, "TT_19_IRI_BODY.mu"));
        var panel = new MuScene(Path.Combine(source, "TT_19_IRI_SOLAR.mu"));
        var hinge = body.File.Root.Descendants().Where(n => n.Name is "Node_L" or "Node_R").Select(body.Origin).First(p => p.X > 0);
        var place = Matrix4x4.CreateTranslation(0, SatelliteFoot, -SatelliteMiddle) * ToMetres;
        var right = Matrix4x4.CreateRotationY(MathF.PI) * Matrix4x4.CreateTranslation(hinge);

        Write(output, "satellite", PartTextures, b => {

            b.Add(body, body.File.Root, place);
            b.Add(panel, panel.File.Root, right * place);
            b.Add(panel, panel.File.Root, right * Matrix4x4.CreateScale(-1, 1, 1) * place);

        }, 0);

    }

    // A piece of the hull, standing on one attach node; the other gives its length.
    private static void Body(string output, string name, MuScene scene, string bottom, string? top, Func<MuObject, bool>? also = null) {

        var foot = scene.Origin(scene.Find(bottom)).Y;

        Write(output, name, HullTextures, b => b.Add(scene, scene.File.Root, Matrix4x4.CreateTranslation(0, -foot, 0) * ToMetres, n => Skip(n) || also?.Invoke(n) == true), top is null ? 0 : (scene.Origin(scene.Find(top)).Y - foot) * Scale);

    }

    // One half shell with its foot at the adapter's rim, bulging along +x.
    private static void Fairing(string output, string name, MuScene scene, MuScene adapter) {

        var node = scene.Origin(scene.Find("NODE_FAIRING"));
        var seat = adapter.Origin(adapter.Find("NODE_L"));
        var toAxis = Matrix4x4.CreateTranslation(-node.X, -node.Y, -node.Z + seat.Z);

        Write(output, name, HullTextures, b => b.Add(scene, scene.File.Root, toAxis * ToMetres * Matrix4x4.CreateRotationY(-MathF.PI / 2), Skip), 0);

    }

    private static void Engine(string output, string name, MuScene scene, string pivot, string exit) {

        var at = scene.Origin(scene.Find(pivot));

        Write(output, name, PartTextures, b => b.Add(scene, scene.File.Root, Matrix4x4.CreateTranslation(-at) * ToMetres), (at.Y - scene.Origin(scene.Find(exit)).Y) * Scale);

    }

    private static void Write(string output, string name, int textures, Action<MuModelBuilder> add, float length) {

        var builder = new MuModelBuilder(textures);

        add(builder);

        var model = builder.Build(name);

        model.ComputeBounds();
        GltfModelWriter.WriteGlb(model, Path.Combine(output, name + ".glb"), "FullThrust.ModelGen");

        Console.WriteLine($"{Folder}{name}.glb: {model.TriangleCount} triangles, length {length:F3}, bounds {model.BoundsMin} .. {model.BoundsMax}");

    }

    private static float Azimuth(Vector3 p) => (MathF.Atan2(p.Z, p.X) * 180 / MathF.PI + 360) % 360;

}
