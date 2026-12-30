using System.Numerics;
using FullThrust.Assets;
using FullThrust.ModelGen.Ksp;

namespace FullThrust.ModelGen.Vehicles;

// Starbase's first launch pad, its bays and its test stands, from mods unpacked under external/: the launch mount, tower and shielding from Starship Launch Expansion (SAMCG14, MIT)
// as THINGS carries it (BlackDinosShadows), the bays from Starbase Parts (Sputnik_Planitia, CC BY-NC-SA), the stands from Starship Test Stands (EarthAndMoon).
// What belongs to the pad is written in its site's frame, x from the tower to the mount.
public static class Starbase {

    private const string Folder = "site/starbase/";

    private const float Scale = 1.6f;

    private const int LargestTexture = 2048;

    // In the parts' own frames: the underside of the mount's legs and of the tower, the tower's middle from the mount's, and what the parts are stacked by.
    private const float LegsFoot = -8.82f;
    private const float TowerFoot = -3.5f;
    private const float CoreFoot = 3.519f;
    private const float TopFoot = 76.998f;
    private static readonly Vector3 TowerFromMount = new(20.844f, 0, 1.059f);

    // Mega Bay walls as the map has them over those of the mod's Wide Bay.
    private static readonly Vector3 BayScale = new(1.22f, 1.235f, 1.07f);

    private static PartWriter _parts = null!;

    public static void Build(string external, string modelsRoot) {

        _parts = new PartWriter(modelsRoot, _ => false);

        var data = Path.Combine(Directory.GetDirectories(Path.Combine(external, "starbase-things")).Single(), "GameData");
        var pads = Path.Combine(data, "StarshipLaunchExpansion", "Parts", "SSPads");

        MuScene Pad(string name) => new(Path.Combine(pads, name + ".mu"));

        // The tower stands at -x of the site and at +x of the parts.
        var turned = Matrix4x4.CreateScale(-Scale, Scale, Scale);
        var mount = Matrix4x4.CreateTranslation(0, -LegsFoot, 0) * turned;
        var tower = Matrix4x4.CreateTranslation(TowerFromMount) * Matrix4x4.CreateTranslation(0, -TowerFoot, 0) * turned;

        Mount(Pad("SLE_SS_OLM"), new MuScene(Path.Combine(data, "THINGS", "Parts", "Shielding", "OLM-Shielding.mu")), mount);
        Tower(Pad("SLE_SS_OLIT_Base"), Pad("SLE_SS_OLIT_Core"), Pad("SLE_SS_OLIT_Top"), new MuScene(Path.Combine(data, "THINGS", "Parts", "OLITpanels", "OLIT_Panels.mu")), tower);
        Arms(Pad("SLE_SS_OLIT_MZ"), Pad("SLE_SS_OLIT_Core"), tower);

        Bay(new MuScene(Directory.GetFiles(Path.Combine(external, "starbase-parts"), "WideBay.mu", SearchOption.AllDirectories).Single()));
        Stands(external);

    }

    private static void Mount(MuScene scene, MuScene shielding, Matrix4x4 place) {

        var carrier = scene.File.Root.Descendants().First(n => n.Clips.Any(c => c.Name == "Clamp_Release"));

        scene.Pose(carrier, "Clamp_Release", 0);

        var clamps = scene.Find("Clamps");
        var clamp = scene.Find("Clamp1");
        var hood = new[] { "QD Main", "QD Mover", "QD Mover 2" }.Select(scene.Find).ToArray();

        // The shielding was made facing the other way.
        var shield = Matrix4x4.CreateScale(-1, 1, -1) * place;

        Write("mount", Vector3.Zero, 90000, b => {

            b.Add(scene, scene.File.Root, place, n => n == clamps || hood.Contains(n));
            b.Add(shielding, shielding.File.Root, shield, n => n.Name is "MiddleShield" or "BottomShield");

        });

        Write("clamp", Pivot(scene, clamp, place), 5000, b => b.Add(scene, clamp, place, n => n.Name.StartsWith("RQD Pipe", StringComparison.Ordinal)));
        Write("booster-qd", Pivot(scene, hood[0], place), 6000, b => Array.ForEach(hood, h => b.Add(scene, h, place)));

    }

    private static void Tower(MuScene foot, MuScene core, MuScene top, MuScene panels, Matrix4x4 place) {

        Write("tower", Vector3.Transform(new Vector3(0, TowerFoot, 0), place), 130000, b => {

            b.Add(foot, foot.File.Root, place, n => n.Name == "Exterior");
            b.Add(core, core.File.Root, Matrix4x4.CreateTranslation(0, CoreFoot, 0) * place);
            b.Add(top, top.File.Root, Matrix4x4.CreateTranslation(0, TopFoot, 0) * place);
            b.Add(panels, panels.File.Root, place, n => n.Name.StartsWith("PanelShort", StringComparison.Ordinal));

        });

    }

    private static void Arms(MuScene scene, MuScene core, Matrix4x4 towerPlace) {

        var place = Matrix4x4.CreateTranslation(core.Origin(core.Find("node_stack_connect01")) + new Vector3(0, CoreFoot, 0) - scene.Origin(scene.Find("node_stack_connect01"))) * towerPlace;
        var carriage = scene.Find("Chopsticks");
        var left = scene.Find("Arm1");
        var right = scene.Find("Arm2");
        var cables = scene.Find("PulleyCables");

        Write("arms-pulleys", Pivot(scene, scene.File.Root, place), 30000, b => b.Add(scene, scene.File.Root, place, n => n == carriage || n == cables));
        Write("arms-carriage", Pivot(scene, scene.Find("ChopstickLeft"), place), 30000, b => b.Add(scene, carriage, place, n => n == left || n == right));
        Write("arm-a", Pivot(scene, scene.Find("ChopstickRight"), place), 20000, b => b.Add(scene, left, place));
        Write("arm-b", Pivot(scene, scene.Find("ChopstickLeft"), place), 20000, b => b.Add(scene, right, place));
        Write("arms-cables", Pivot(scene, cables, place), 400, b => b.Add(scene, cables, place));

    }

    // The mod has its walls near black; photographs of both show a middling grey.
    private static void Bay(MuScene scene) => Write("mega-bay", Vector3.Zero, 12000, b => b.Add(scene, scene.File.Root, MuModelBuilder.MirrorZ * Matrix4x4.CreateScale(BayScale)), bright: 2);

    private static void Stands(string external) {

        var stands = Path.Combine(external, "test-stands");

        foreach (var (name, file) in new[] { ("ship-stand", "Massey.mu"), ("booster-stand", "Sub.mu") }) {

            var scene = new MuScene(Directory.GetFiles(stands, file, SearchOption.AllDirectories).Single());

            Write(name, Vector3.Zero, 14000, b => b.Add(scene, scene.File.Root, MuModelBuilder.MirrorZ * Matrix4x4.CreateScale(Scale)));

        }

        var transport = new MuScene(Directory.GetFiles(Path.Combine(external, "transport-stands"), "StarshipTransportStand.mu", SearchOption.AllDirectories).Single());

        Write("transport-stand", Vector3.Zero, 24000, b => b.Add(transport, transport.File.Root, MuModelBuilder.MirrorZ));

    }

    private static Vector3 Pivot(MuScene scene, MuObject node, Matrix4x4 place) => Vector3.Transform(scene.Origin(node), place);

    // Everything is placed in the site's frame; the pivot becomes the model's origin.
    private static void Write(string name, Vector3 pivot, int triangles, Action<MuModelBuilder> add, float bright = 1) {

        Console.WriteLine($"  {name} at [{pivot.X:F3}, {pivot.Y:F3}, {pivot.Z:F3}]");

        _parts.Write(Folder + name, LargestTexture, add, after: model => {

            for (var i = 0; i < model.Vertices.Length; i++) {

                model.Vertices[i].Position -= new Brutal.Numerics.float3(pivot.X, pivot.Y, pivot.Z);

            }

            MeshCleaner.Weld(model, 0.03f, 255, 0.0005f);
            Decimator.Reduce(model, triangles);
            MeshCleaner.Crease(model, 40);

            // Plain colours run from pure black to bare white; real paint does not.
            foreach (var material in model.Materials.Where(m => m.BaseColorTexture < 0)) {

                material.BaseColor = new Brutal.Numerics.float4(Math.Clamp(material.BaseColor.X, 0.025f, 0.5f), Math.Clamp(material.BaseColor.Y, 0.025f, 0.5f), Math.Clamp(material.BaseColor.Z, 0.025f, 0.5f), 1);

            }

            foreach (var texture in model.Textures.Where(_ => bright != 1)) {

                for (var i = 0; i < texture.Pixels.Length; i++) {

                    texture.Pixels[i] = i % 4 == 3 ? texture.Pixels[i] : (byte)MathF.Min(texture.Pixels[i] * bright, 200);

                }

            }

            foreach (var texture in model.Textures.Where(t => !model.Materials.Any(m => m.AlphaMode == AlphaMode.Mask && m.BaseColorTexture >= 0 && model.Textures[m.BaseColorTexture] == t))) {

                texture.Jpeg = SourceModel.EncodeJpeg(texture);

            }

        });

    }

}
