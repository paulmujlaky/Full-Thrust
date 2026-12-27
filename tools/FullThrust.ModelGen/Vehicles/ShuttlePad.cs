using System.Numerics;
using Brutal.Numerics;
using FullThrust.Assets;
using FullThrust.ModelGen.Ksp;
using static FullThrust.ModelGen.Vehicles.PartWriter;

namespace FullThrust.ModelGen.Vehicles;

// Launch Complex 39A of the Shuttle: the service towers and arms from Modular Launch Pads (AlphaMensae, CC BY-NC-SA 4.0), the platform, its water main and
// the Mate-Demate Device from Real Launch Sites (ChrisPBacon, CC BY-SA 2.0), and the flame deflector from Katniss's Cape Canaveral (GPL-3.0).
// Every piece stands about the tank's axis with y = 0 on the hardstand, x east and z south; the orbiter's tail faces south and its hatch the tower in the west.
public sealed class ShuttlePad {

    private const int Textures = 1024;

    // From the craft file's units to metres sideways, where its boosters stand their true 12.7 m apart, and the tank's axis in it.
    private const float Wide = 1.6f;
    private static readonly Vector3 Axis = new(-0.03305f, 0, 1.19102f);

    // The fixed tower is 40 ft square with a floor every 20 ft, the lowest of them 27 ft over the hardstand, and its mast ends at 347 ft.
    private const float TowerWide = 12.19f / 7.8f;
    private const float Storey = 6.096f;
    private const float SectionTall = 3.9f;
    private const float FirstFloor = 8.23f;
    private const float CrewFloor = FirstFloor + 6 * Storey;
    private const float TopFloor = CrewFloor + 4 * Storey;
    private const float MastTip = 105.77f;

    // The rotating tower's room hangs from 59 to 189 ft over the hardstand, and stands 0.8 m clear of the platform's pipes.
    private const float RoomWide = 1.7f;
    private const float RoomTall = 1.742f;
    private const float RoomFoot = 45.29f;
    private const float Aside = 0.8f;
    private const float Rail = 0.3f;

    // The posts under the boosters, just over the platform's deck, which is 47 ft over the hardstand; the vehicle's y = 0 stands on them.
    private const float Posts = 14.53f;

    // The tank's tip over the posts, and how far the vent hood comes down over it.
    private const float TankTip = 54.64f;
    private const float Hooded = 1;

    private static readonly HashSet<string> Hidden = [

        "Panel_F", "Panel_B", "Panel_L", "Panel_R", "Panel_FP_R", "Elevator_1", "Elevator_2", "Crew_2x", "Side_1", "Side_1A", "Side_1C", "Crew_Walkway",
        "Crane_Mount", "General_Mount", "Legs_Default",

    ];

    // What weather and exhaust left of its paints, as mean sRGB read off NASA's photographs of the 2000s (EST).
    private static readonly float3 Steel = new(150, 147, 139);
    private static readonly float3 Beams = new(118, 117, 110);
    private static readonly float3 Hull = new(104, 109, 114);
    private static readonly float3 Deck = new(146, 140, 128);

    // No paint out there stays whiter.
    private const float White = 226;

    private readonly string _towers;
    private readonly string _sites;
    private readonly string _external;
    private readonly PartWriter _writer;

    private ShuttlePad(string external, string modelsRoot) {

        _external = external;
        _towers = Path.Combine(external, "launch-pads", "GameData", "ModularLaunchPads", "Saturn_Shuttle");
        _sites = Path.Combine(external, "real-launch-sites", "TWRLS");
        _writer = new PartWriter(modelsRoot, node => Hidden.Contains(node.Name), finish: Weather);

    }

    public static void Build(string external, string modelsRoot) {

        var pad = new ShuttlePad(external, modelsRoot);

        pad.Platform();
        pad.FixedTower();
        pad.RotatingTower();
        pad.Arms();
        pad.Ground();

    }

    private static string Name(string piece) => $"site/lc-39a-shuttle/{piece}";

    private MuScene Tower(string name) {

        var scene = new MuScene(Path.Combine(_towers, name + ".mu"), true);

        // The grey of its three paints.
        for (var i = 0; i < scene.File.Textures.Count; i++) {

            scene.File.Textures[i] = scene.File.Textures[i] == "SaturnTower" ? "SaturnTowerGray" : scene.File.Textures[i];

        }

        return scene;

    }

    // A part of the craft file, where it stands there across the ground and at a height of its own.
    private static Matrix4x4 At(float x, float z, float y, float wide, float tall) =>
        Matrix4x4.CreateScale(wide, tall, wide) * Matrix4x4.CreateTranslation((x - Axis.X) * Wide, y, (z - Axis.Z) * Wide) * MuModelBuilder.MirrorZ;

    private static Matrix4x4 At(float x, float z, float y) => At(x, z, y, Wide, Wide);

    private void Platform() {

        const float TankSouth = 1.73f;

        var scene = new MuScene(Path.Combine(_sites, "MLP_Shuttle.mu"), true);
        var place = MuModelBuilder.MirrorZ * Matrix4x4.CreateTranslation(0, Posts, -TankSouth) * Matrix4x4.CreateRotationY(MathF.PI);

        _writer.Write(Name("platform"), Textures * 2, b => b.Add(scene, scene.File.Root, place), after: m => MeshCleaner.Crease(m, 40));

        // The plate and hoses that feed the orbiter from a tail mast, reaching out along +x from the plate's face, for the west mast; the other is turned about.
        var mast = Tower("ShuttleLauncherTSM");
        var plate = mast.Find("Umbilical");
        var reach = Matrix4x4.CreateRotationY(MathF.PI / 2) * MuModelBuilder.MirrorZ * Matrix4x4.CreateScale(Wide);

        _writer.Write(Name("tail-umbilical"), Textures / 2, b => b.Add(mast, plate, reach), after: Forward);

    }

    private static void Weather(ModelData model) {

        Tone(model, Beams, "SaturnTowerMat");
        Tone(model, Steel, "CrewArm", "ArmLOX", "ShuttleLauncherRSS", "ArmIntertank", "BeanieCap", "ArmHyd");
        Tone(model, Hull, "greysides", "kscmisc", "metalbare", "metalscourched", "buildingwhite");
        Tone(model, Deck, "greypatched");

    }

    // Brings each of a model's textures whose material has one of the names to a colour, by the one that covers most of what it is on.
    private static void Tone(ModelData model, float3 to, params string[] names) {

        static float Linear(float c) => MathF.Pow(c / 255, 2.2f);

        foreach (var texture in model.Materials.Where(m => m.BaseColorTexture >= 0 && names.Any(n => m.Name.Contains(n, StringComparison.OrdinalIgnoreCase))).Select(m => m.BaseColorTexture).Distinct()) {

            var data = model.Textures[texture];
            var seen = new List<(float3 Color, float Area)>();

            foreach (var primitive in model.Primitives.Where(p => model.Materials[p.Material].BaseColorTexture == texture)) {

                for (var i = primitive.FirstIndex; i + 2 < primitive.FirstIndex + primitive.IndexCount; i += 3) {

                    var (a, b, c) = (model.Vertices[model.Indices[i]], model.Vertices[model.Indices[i + 1]], model.Vertices[model.Indices[i + 2]]);
                    var uv = (a.Uv + b.Uv + c.Uv) / 3;
                    var x = (int)((uv.X - MathF.Floor(uv.X)) * data.Width) % data.Width;
                    var y = (int)((uv.Y - MathF.Floor(uv.Y)) * data.Height) % data.Height;
                    var at = (y * data.Width + x) * 4;
                    var area = float3.Cross(b.Position - a.Position, c.Position - a.Position).Length();

                    seen.Add((new float3(Linear(data.Pixels[at]), Linear(data.Pixels[at + 1]), Linear(data.Pixels[at + 2])), area));

                }

            }

            var middle = Middle(seen);
            float[] gains = [Linear(to.X) / middle.X, Linear(to.Y) / middle.Y, Linear(to.Z) / middle.Z];
            var pixels = (byte[])data.Pixels.Clone();

            for (var i = 0; i < pixels.Length; i++) {

                if (i % 4 < 3) {

                    pixels[i] = (byte)Math.Clamp(255 * MathF.Pow(Linear(pixels[i]) * gains[i % 4], 1 / 2.2f), 0, White);

                }

            }

            model.Textures[texture] = new TextureData { Name = data.Name, Width = data.Width, Height = data.Height, Pixels = pixels, Srgb = data.Srgb };

        }

    }

    private static float3 Middle(List<(float3 Color, float Area)> seen) {

        var half = seen.Sum(s => s.Area) / 2;

        foreach (var (color, area) in seen.OrderBy(s => s.Color.Y)) {

            half -= area;

            if (half <= 0) {

                return new float3(MathF.Max(color.X, 0.01f), MathF.Max(color.Y, 0.01f), MathF.Max(color.Z, 0.01f));

            }

        }

        return new float3(1, 1, 1);

    }

    // Brings a model that points along x to end at x = 0, level with its own middle.
    private static void Forward(ModelData model) {

        model.ComputeBounds();

        var shift = new float3(-model.BoundsMax.X, -(model.BoundsMin.Y + model.BoundsMax.Y) / 2, -(model.BoundsMin.Z + model.BoundsMax.Z) / 2);

        for (var i = 0; i < model.Vertices.Length; i++) {

            model.Vertices[i].Position += shift;

        }

    }

    private void FixedTower() {

        const float X = -17.13313f;
        const float Z = 1.43095f;

        var foot = Tower("ShuttleFSSTowerBase");
        var core = Tower("ShuttleFSSTowerCoreSection");
        var crew = Tower("ShuttleFSSTowerCrewSection");
        var top = Tower("ShuttleFSSTowerTop");
        var mast = Tower("ShuttleLightningMast");
        var tall = Storey / SectionTall;

        _writer.Write(Name("fixed-tower"), Textures, b => {

            b.Add(foot, foot.File.Root, At(X, Z, 0, TowerWide, FirstFloor / 4), _writer.Hides);
            b.Add(core, core.File.Root, At(X, Z, FirstFloor, TowerWide, tall), _writer.Hides);
            b.Add(crew, crew.File.Root, At(X, Z, CrewFloor, TowerWide, tall), _writer.Hides);
            b.Add(core, core.File.Root, At(X, Z, CrewFloor + Storey, TowerWide, tall), n => _writer.Hides(n) || n.Name is "Section_4" or "Section_5" or "Section_6");
            b.Add(top, top.File.Root, At(X, Z, TopFloor, TowerWide, tall), _writer.Hides);

            var bottom = -1.25f;
            var stretch = (MastTip - TopFloor - Storey) / (15.64f - bottom);

            b.Add(mast, mast.File.Root, At(X, Z, TopFloor + Storey - bottom * stretch, Wide, stretch), _writer.Hides);

        });

        var walk = Tower("ShuttleTowerIntertankStructure");

        _writer.Write(Name("intertank-walkway"), Textures, b => b.Add(walk, walk.File.Root, At(-12.71315f, 5.57796f, CrewFloor + 1.75f), _writer.Hides));

    }

    private void RotatingTower() {

        const float X = -13.53313f - Aside / Wide;
        const float Z = -5.81806f;

        var hinge = Tower("ShuttleLauncherRSSHinge");
        var room = Tower("ShuttleLauncherRSS");
        var legs = room.Find("Legs_Alt");
        var column = (RoomFoot + 0.697f * RoomTall) / (25.9175f + 1.7f);

        _writer.Write(Name("rotating-tower-hinge"), Textures, b => b.Add(hinge, hinge.File.Root, At(X, Z, 1.7f * column, Wide, column), _writer.Hides));

        // Swung open as it stands for a launch, 120 degrees from the orbiter, and written about its hinge.
        var about = Matrix4x4.CreateTranslation(-(X - Axis.X) * Wide, 0, (Z - Axis.Z) * Wide);
        var knee = RoomFoot - 12.04f * RoomTall;
        var leg = (knee - Rail) / (25.02f - 12.04f);

        _writer.Write(Name("rotating-tower"), Textures * 2, b => {

            b.Add(room, room.File.Root, At(X, Z, RoomFoot, RoomWide, RoomTall) * about, n => _writer.Hides(n) || n == legs);
            b.Add(room, legs, At(X, Z, knee + 12.04f * leg, RoomWide, leg) * about);

        });

        Print("rotating tower's hinge", (X - Axis.X) * Wide, 0, -(Z - Axis.Z) * Wide);

    }

    private void Arms() {

        // Drawn a quarter turn from how it stands.
        var quarter = Matrix4x4.CreateRotationY(-MathF.PI / 2);

        Arm("crew-arm", Tower("ShuttleTowerCrewArm"), "ShuttleCrewArmRetract", quarter * At(-13.32315f, -0.46906f, CrewFloor + 0.78f));

        // Drawn 1.5 per cent larger, so that its hood hangs over the tank's axis.
        const float VentScale = 1.624f;

        Arm("oxygen-arm", Tower("ShuttleTowerArmLOX"), "ShuttleLOXArmRetract", At(-12.51317f, 4.38096f, Posts + TankTip - Hooded, VentScale, VentScale));
        Arm("hydrogen-arm", Tower("ShuttleTowerArmHydrogen"), "ShuttleHYDArmRetract", At(-8.14f, 5.09696f, CrewFloor + 1.75f + 4.45f));

        // Folded back days before a launch, once the vent line is on.
        var access = Tower("ShuttleTowerArmIntertank");

        access.Pose(access.File.Root.Descendants().First(n => n.Clips.Any(c => c.Name == "ShuttleIntertankArmRetract")), "ShuttleIntertankArmRetract", 1);
        _writer.Write(Name("intertank-arm"), Textures, b => b.Add(access, access.File.Root, At(-7.89112f, 6.77496f, CrewFloor + 1.75f + 4.5f), _writer.Hides));

    }

    private void Arm(string name, MuScene scene, string clip, Matrix4x4 place) {

        var carrier = scene.File.Root.Descendants().First(n => n.Clips.Any(c => c.Name == clip));
        var moved = Moved(scene, carrier, clip);

        _writer.Write(Name(name + "-mount"), Textures, b => b.Add(scene, scene.File.Root, place, n => _writer.Hides(n) || moved.ContainsKey(n)));
        _writer.Rig(Name(name), scene, carrier, clip, carrier, place, Textures);

    }

    private void Ground() {

        var tower = new MuScene(Path.Combine(_sites, "ShuttleTower.mu"), true);

        // Its hardstand is 11.95 m under its origin, and north is along its x: the main that feeds the platform crosses the trench beside the platform's north side.
        const float Hardstand = 11.95f;
        const float North = -10.3f;
        const float East = -0.3f;

        var turned = MuModelBuilder.MirrorZ * Matrix4x4.CreateRotationY(MathF.PI / 2);
        var main = turned * Matrix4x4.CreateTranslation(-East, Hardstand, North);

        _writer.Write(Name("water-main"), Textures, b => {

            b.Within = (new Vector3(-40, -2, -60), new Vector3(40, 14, -28));
            b.Add(tower, tower.File.Root, main);

        }, after: m => MeshCleaner.Crease(m, 40));

        var deflector = new MuScene(Path.Combine(_external, "cape-canaveral", "LC_39_69_Deflector.mu"), true);
        var concrete = new MaterialData { Name = "refractory-concrete", BaseColor = new float4(0.2f, 0.18f, 0.16f, 1), Metallic = 0, Roughness = 0.92f };

        _writer.Write(Name("flame-deflector"), Textures, b => b.Add(deflector, deflector.File.Root, MuModelBuilder.MirrorZ * Matrix4x4.CreateRotationY(MathF.PI / 2)), _ => concrete);

        // The site's ground lies over the bed of the trench as the pad's model has it.
        var floor = new MeshBuilder();
        var bed = TextureSets.Load(floor, "trench-floor", Path.Combine(_writer.Root, "polyhaven", "concrete_layers_02"), Textures);

        bed.BaseColor = new float4(0.7f, 0.64f, 0.58f, 1);
        floor.Box(new float3(-8.95f, -0.5f, -64), new float3(8.95f, 0.1f, 52), floor.AddMaterial(bed), uvMetres: 4);
        _writer.Save(Name("trench-floor"), floor.Build("trench-floor"));

        var device = new MuScene(Path.Combine(_sites, "STSMDD.mu"), true);

        _writer.Write(Name("mate-demate-device"), Textures, b => b.Add(device, device.File.Root, MuModelBuilder.MirrorZ), after: m => {

            MeshCleaner.Crease(m, 40);
            Tone(m, Steel, "metalbare");

        });

    }

}
