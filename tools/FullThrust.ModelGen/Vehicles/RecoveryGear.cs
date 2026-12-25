using System.Numerics;
using FullThrust.Assets;
using FullThrust.ModelGen.Ksp;

namespace FullThrust.ModelGen.Vehicles;

// Landing legs and grid fins from Kerbal Reusability Expansion (a Kerbal Space Program mod by EmbersArc, MIT licence), at the size a
// 3.66 m stage carries them. Each model is written about its hinge or mount, standing on the hull at azimuth 0 with +x outwards.
public static class RecoveryGear {

    public const string Folder = "kits/recovery/";

    private const int Textures = 1024;

    // For a leg's brackets and strut, which are small.
    private const int SmallTextures = 512;

    // Brings the feet of a deployed set to 18 m across.
    private const float LegScale = 2.4f;

    private const float FinScale = 1.0f;

    // The leg swings out along the mod's -z.
    private static readonly Matrix4x4 Outwards = new(0, 0, -1, 0, 0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 0, 1);

    public static void Build(string source, string modelsRoot) {

        var output = Path.Combine(modelsRoot, Folder);

        Directory.CreateDirectory(output);

        Leg(output, new MuScene(Path.Combine(source, "StageLegs", "StageLegs.mu")));
        Fin(output, new MuScene(Path.Combine(source, "GridFinsTitanium", "GridFinTitanium.mu")));

    }

    // The leg itself, its fixed hinge brackets, and the four sections of the strut that pushes it out.
    private static void Leg(string output, MuScene scene) {

        // The model names a paint the mod comes without: its part picks a black or a white one.
        var paints = scene.File.Textures;

        for (var i = 0; i < paints.Count; i++) {

            paints[i] = paints[i] switch { "StageLegTexture" => "LegTextureBlack", "StageLegTexture_BMP" => "LegTexture_BMP", var other => other };

        }

        var toHull = Matrix4x4.CreateScale(LegScale) * Outwards;
        var mounts = scene.Find("leg_mounts");
        var swing = scene.Find("Rotator");
        var strut = scene.Find("piston1");

        Write(output, "leg-mount", b => b.Add(scene, mounts, toHull, n => n == swing || n == strut), SmallTextures);
        Write(output, "leg", b => b.Add(scene, swing, toHull));

        var foot = Vector3.Transform(scene.Origin(strut), toHull);
        var end = Vector3.Transform(scene.Origin(scene.Find("piston5")), toHull);

        Console.WriteLine($"  strut from {foot:F3} to {end:F3} on the stowed leg, {Vector3.Distance(foot, end):F3} long");

        // Sections nest in one another as the mod keeps them stowed; each is written along +y from the strut's foot.
        var sections = new[] { "piston1", "piston2", "piston3", "piston4" };

        for (var i = 0; i < sections.Length; i++) {

            var next = i + 1 < sections.Length ? scene.Find(sections[i + 1]) : null;

            Write(output, $"leg-strut-{i}", b => b.Add(scene, scene.Find(sections[i]), toHull * Matrix4x4.CreateTranslation(-foot), n => n == next), SmallTextures);

        }

    }

    private static void Fin(string output, MuScene scene) {

        foreach (var name in new[] { "Mount", "Pivot", "Fin" }) {

            Console.WriteLine($"  {name} at {scene.Origin(scene.Find(name)):F3}, x {Vector3.TransformNormal(Vector3.UnitX, scene.World(scene.Find(name))):F2}, y {Vector3.TransformNormal(Vector3.UnitY, scene.World(scene.Find(name))):F2}");

        }

        var pivot = scene.Find("Pivot");
        var lattice = scene.Find("Fin");
        var toHull = Matrix4x4.CreateScale(FinScale) * MuModelBuilder.MirrorZ;

        Write(output, "gridfin-mount", b => b.Add(scene, scene.Find("Mount"), toHull));
        Write(output, "gridfin-pivot", b => b.Add(scene, pivot, Matrix4x4.CreateTranslation(-scene.Origin(pivot)) * toHull, n => n == lattice));
        Write(output, "gridfin", b => b.Add(scene, lattice, Matrix4x4.CreateTranslation(-scene.Origin(lattice)) * toHull));

    }

    private static void Write(string output, string name, Action<MuModelBuilder> add, int textures = Textures) {

        var builder = new MuModelBuilder(textures);

        add(builder);

        var model = builder.Build(name);

        model.ComputeBounds();
        GltfModelWriter.WriteGlb(model, Path.Combine(output, name + ".glb"), "FullThrust.ModelGen");

        Console.WriteLine($"{Folder}{name}.glb: {model.TriangleCount} triangles, bounds {model.BoundsMin} .. {model.BoundsMax}");

    }

}
