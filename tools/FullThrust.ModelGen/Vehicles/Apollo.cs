using System.Numerics;
using FullThrust.Assets;
using FullThrust.ModelGen.Ksp;
using static FullThrust.ModelGen.Vehicles.PartWriter;

namespace FullThrust.ModelGen.Vehicles;

// Saturn V and Apollo from Bluedog Design Bureau (CobaltWolf and contributors, CC BY-NC-SA 4.0), put together as its own Apollo 11 and Saturn V craft
// files do, and the mobile launcher from Modular Launch Pads (AlphaMensae, CC BY-NC-SA 4.0). Both kept under external/ and never committed.
// What it prints about moving parts is what the kits in data/design name.
public sealed class Apollo {

    // Heights in the craft files at which the stack comes apart, and the scales that bring it to the stations of the real one.
    private const float Exit = 0.98424f;
    private const float FirstTop = 27.2308f;
    private const float RingTop = 30.8088f;
    private const float SecondTop = 45.999f;
    private const float ThirdTop = 54.4411f;
    private const float AdapterTop = 60.0009f;

    private const float Tall = 1.603f;
    private const float BoosterWide = 1.607f;
    private const float ThirdWide = 1.554f;
    private const float AdapterTall = 1.534f;
    private const float CraftScale = 1.564f;

    private const float ModuleFoot = 60.0009f;
    private const float CapsuleFoot = 62.535f;
    private const float LanderFoot = 54.6631f;
    private const float AscentFoot = 56.026f;

    private const int HullTextures = 4096;
    private const int PartTextures = 1024;

    // The lander's ladder and windows face along +x; the crew hatch faces +z, where the launcher's white room meets it.
    private static readonly Matrix4x4 LanderForward = Matrix4x4.CreateRotationY(MathF.PI / 2);

    // The turns that craft files give parts about the up axis.
    private static readonly Quaternion Ahead = Quaternion.Identity;

    private static readonly string[] Hidden = [

        "innerGlow", "depthMask", "DepthMask", "LASS_node1", "LASS_node2",
        "CenterCover", "Mount_3x", "Mount_6x", "EngineMount_7x", "Bits", "LongInterstage", "LongishInterstage", "ShortInterstage",
        "EngineMount_Dual", "EngineMount_Quad", "Extension", "INT21_IU", "S4_375mIU",
        "AARDV_Adapter", "Block3_Adapter", "Block4_Adapter", "DockingTarget", "SLAWide_JettisonPanel",
        "F1CW", "F1V", "F1B", "turbo_Late",
        "Variant_Shell", "SimBay", "Variant_SIM_Bay_Cover", "Block5", "FlatPlate", "VFB",
        "colorswitch_bp", "colorswitch_skylab", "Painted", "Boilerplate",
        "flag_1", "flag_2", "flagTransform1", "flagTransform2", "LM_Truck_Bits", "LM_Taxi_DescentTanks", "J_Class", "SPS_Cover", "Extended",

    ];

    private static string _parts = "";
    private static PartWriter _writer = null!;
    private static readonly Dictionary<string, MuScene> Scenes = [];

    // Tanks come in every length the mod offers.
    private static bool Skip(MuObject node) => Hidden.Contains(node.Name) || node.Name.StartsWith("tankkk_", StringComparison.Ordinal) || node.Name.StartsWith("Length", StringComparison.Ordinal) && node.Name != "Length1";

    public static void Build(string external, string modelsRoot) {

        _parts = Path.Combine(external, "bdb", "Gamedata", "Bluedog_DB", "Parts");
        _writer = new PartWriter(modelsRoot, Skip);

        Saturn();
        Spacecraft();
        Lander();
        Launcher(Path.Combine(external, "launch-pads", "GameData", "ModularLaunchPads", "Saturn_Shuttle"));

    }

    private static MuScene Part(string name) {

        if (!Scenes.TryGetValue(name, out var scene)) {

            scene = new MuScene(Path.Combine(_parts, name + ".mu"), true);
            Scenes[name] = scene;

        }

        return scene;

    }

    // Where a part stands in the craft file, carried to a model whose y = 0 is at `foot`.
    private static Matrix4x4 At(float x, float y, float z, Quaternion turn, float foot, float wide, float tall) =>
        Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(x, y - foot, z) * Matrix4x4.CreateScale(wide, tall, wide) * MuModelBuilder.MirrorZ;

    private static Quaternion Yaw(float degrees) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees * MathF.PI / 180);

    private static void Saturn() {

        void Add(MuModelBuilder b, string part, float x, float y, float z, float yaw, float foot, float wide, float tall = Tall) {

            var scene = Part("Saturn/bluedog_Saturn_" + part);

            b.Add(scene, scene.File.Root, At(x, y, z, Yaw(yaw), foot, wide, tall), Skip);

        }

        _writer.Write("kits/saturn/s-ic", HullTextures, b => {

            Add(b, "S1C_EngineMount", 0, 6.30135f, 0, 0, Exit, BoosterWide);
            Add(b, "S1C_Tank", 0, 17.14225f, 0, 0, Exit, BoosterWide);
            Add(b, "S1C_Decoupler", 0, 27.13611f, 0, 0, Exit, BoosterWide);

        });

        // One of four, standing out along +x from the axis.
        _writer.Write("kits/saturn/fin", PartTextures, b => {

            var scene = Part("Saturn/bluedog_Saturn_S1C_Fin");

            b.Add(scene, scene.File.Root, At(0, 5.0234f, 4.8503f, Ahead, Exit, BoosterWide, Tall) * Matrix4x4.CreateRotationY(-MathF.PI / 2), n => Skip(n) || n.Name is "A" or "B" or "C" or "D");

        });

        _writer.Write("kits/saturn/ring", HullTextures, b => {

            Add(b, "S2_Interstage", 0, 29.19876f, 0, 0, FirstTop, BoosterWide);

            for (var i = 0; i < 4; i++) {

                Add(b, "S2_Ullage", 3.2444f * MathF.Cos(MathF.PI / 4 + i * MathF.PI / 2), 28.35525f, 3.2444f * MathF.Sin(MathF.PI / 4 + i * MathF.PI / 2), 45 - i * 90, FirstTop, BoosterWide);

            }

        });

        _writer.Write("kits/saturn/s-ii", HullTextures, b => {

            Add(b, "S2_EngineMount", 0, 30.19737f, 0, 0, FirstTop, BoosterWide);
            Add(b, "S2_Tank", 0, 36.17416f, 0, 0, FirstTop, BoosterWide);
            Add(b, "S4B_Interstage", 0, 44.27655f, 0, 0, FirstTop, BoosterWide);

        });

        _writer.Write("kits/saturn/s-ivb", HullTextures, b => {

            Add(b, "S4B_EngineMount", 0, 46.74765f, 0, 0, SecondTop, ThirdWide);
            Add(b, "S4B_Tank", 0, 50.6012f, 0, 0, SecondTop, ThirdWide);
            Add(b, "S4B_InstrumentUnit", 0, 54.17743f, 0, 0, SecondTop, ThirdWide);
            Add(b, "S4B_APS_500", 0, 46.59235f, -2.22092f, 180, SecondTop, ThirdWide);
            Add(b, "S4B_APS_500", 0, 46.59235f, 2.22092f, 0, SecondTop, ThirdWide);
            Add(b, "S4B_Ullage", 2.16948f, 46.37748f, 0.78963f, -19.95f, SecondTop, ThirdWide);
            Add(b, "S4B_Ullage", -2.16948f, 46.37748f, -0.78963f, 160.05f, SecondTop, ThirdWide);

        });

        _writer.Write("kits/saturn/adapter", PartTextures, b => Add(b, "S4B_SLA_JettisonBase", 0, 54.65094f, 0, 0, ThirdTop, ThirdWide, AdapterTall));

        // One of four, out along +x.
        _writer.Write("kits/saturn/adapter-panel", PartTextures, b => {

            var panels = Part("Saturn/bluedog_Saturn_S4B_SLA_Panels");

            b.Add(panels, panels.File.Root, At(0, 58.23315f, -1.42835f, Ahead, ThirdTop, ThirdWide, AdapterTall) * Matrix4x4.CreateRotationY(MathF.PI / 2), n => Skip(n) || n.Name == "Nose");

        });

        // The turbine's exhaust pipe wraps each engine on its inner side.
        Engine("kits/saturn/f-1", "Saturn/Engines/bluedog_Saturn_Engine_F1", "gimbalTransform", Tall, MathF.PI, n => n.Name == "Foil" && n.Parent?.Name == "F1V");
        Engine("kits/saturn/j-2", "Saturn/Engines/bluedog_Saturn_Engine_J2", "gimbalTransform", Tall, -MathF.PI * 3 / 4);

        Print("stages", (FirstTop - Exit) * Tall, (SecondTop - FirstTop) * Tall, (ThirdTop - SecondTop) * Tall, (AdapterTop - ThirdTop) * AdapterTall);
        Print("f-1 pivot, ring radius", (2.59274f + 1.85492f - Exit) * Tall, 2.02504f * MathF.Sqrt(2) * BoosterWide);
        Print("j-2 pivots on the s-ii and s-ivb, ring radius", (28.34041f + 0.7857f - FirstTop) * Tall, (43.68786f + 0.7857f - SecondTop) * Tall, 1.17885f * MathF.Sqrt(2) * BoosterWide);

    }

    private static void Spacecraft() {

        void Add(MuModelBuilder b, string part, float x, float y, float z, Quaternion turn, float foot, Func<MuObject, bool>? skip = null) {

            var scene = Part("Apollo/bluedog_Apollo_" + part);

            b.Add(scene, scene.File.Root, At(x, y, z, turn, foot, CraftScale, CraftScale), n => Skip(n) || skip?.Invoke(n) == true);

        }

        _writer.Write("kits/apollo/service-module", HullTextures / 2, b => {

            Add(b, "Block2_SM", 0, 61.32827f, 0, Ahead, ModuleFoot);
            Add(b, "EngineMount", 0, 59.86987f, 0, Ahead, ModuleFoot);
            Add(b, "Decoupler", 0, 62.62968f, 0, Ahead, ModuleFoot);
            Add(b, "DockingSpotlight", -0.86709f, 62.61847f, -0.86709f, new Quaternion(0, 0.92388f, 0, -0.38268f), ModuleFoot);
            Add(b, "EVAFloodlight", 1.19461f, 62.73381f, -0.35095f, new Quaternion(0, 0.83147f, 0, 0.55557f), ModuleFoot);
            Add(b, "ScimitarAntenna", 0.89607f, 61.27218f, 0.89607f, new Quaternion(0, 0.38268f, 0, 0.92388f), ModuleFoot);
            Add(b, "ScimitarAntenna", -0.89607f, 61.27218f, -0.89607f, new Quaternion(0, 0.92388f, 0, -0.38268f), ModuleFoot);

            for (var i = 0; i < 4; i++) {

                var turn = Yaw(i * 90);
                var at = Vector3.Transform(new Vector3(0, 0, -1.23593f), turn);

                // The craft's own part turns the quad to face out and sinks it a little.
                Add(b, "RCS_Quad", at.X, 61.86735f, at.Z, turn * Yaw(180), ModuleFoot);

            }

        });

        Engine("kits/apollo/sps", "Apollo/bluedog_Apollo_Block2_SPS", "gimbalTransform", CraftScale, 0);

        var antenna = Part("Apollo/bluedog_Apollo_Block2_HGA");
        var antennaPlace = At(-0.77085f, 59.89887f, 0.77085f, new Quaternion(0, -0.92388f, 0, 0.38268f), ModuleFoot, CraftScale, CraftScale);
        var assembly = antenna.Find("HGA_Assembly");
        var swings = Moved(antenna, assembly, "deploy");

        _writer.Write("kits/apollo/antenna-foot", PartTextures, b => b.Add(antenna, assembly, antennaPlace, n => Skip(n) || swings.ContainsKey(n)));
        _writer.Rig("kits/apollo/antenna", antenna, assembly, "deploy", assembly, antennaPlace, PartTextures);

        _writer.Write("kits/apollo/command-module", HullTextures / 2, b => {

            Add(b, "CrewPod", 0, 63.45481f, 0, Ahead, CapsuleFoot);
            Add(b, "Heatshield", 0, 62.71464f, 0, Ahead, CapsuleFoot);
            Add(b, "ProbeDockingPort", 0, 64.24016f, 0, Ahead, CapsuleFoot);

        });

        _writer.Write("kits/apollo/forward-cover", PartTextures, b => Add(b, "ParachuteCover", 0, 63.99531f, 0, Ahead, CapsuleFoot));
        _writer.Write("kits/apollo/escape", PartTextures, b => Add(b, "LES", 0, 67.63805f, 0, Ahead, CapsuleFoot));

        Print("service module, command module", (CapsuleFoot - ModuleFoot) * CraftScale, (64.24016f + 0.04f - CapsuleFoot) * CraftScale);
        Print("sps pivot", (59.1497f + 0.76f - ModuleFoot) * CraftScale);

    }

    private static void Lander() {

        MuScene Scene(string part) => Part("Apollo/bluedog_LM_" + part);

        void Add(MuModelBuilder b, MuScene scene, float x, float y, float z, Quaternion turn, float foot) =>
            b.Add(scene, scene.File.Root, At(x, y, z, turn, foot, CraftScale, CraftScale) * LanderForward, Skip);

        _writer.Write("kits/apollo/lm-descent", HullTextures / 2, b => {

            Add(b, Scene("Descent_Tanks"), 0, 55.39657f, 0, Ahead, LanderFoot);
            Add(b, Scene("Descent_Separator"), 0, 55.98417f, 0, Ahead, LanderFoot);

        });

        var cockpit = Scene("Ascent_Cockpit");

        // Its radar and dish stay as they are once it flies by itself.
        cockpit.Pose(cockpit.File.Root.Descendants().First(n => n.Clips.Any(c => c.Name == "deploy")), "deploy", 1);

        _writer.Write("kits/apollo/lm-ascent", HullTextures / 2, b => {

            Add(b, cockpit, 0, 56.9133f, 0, Ahead, AscentFoot);
            Add(b, Part("Apollo/bluedog_Apollo_ConeDockingPort"), 0, 57.74859f, 0, Ahead, AscentFoot);

        });

        Engine("kits/apollo/dps", "Apollo/bluedog_LM_Descent_Engine", "gimbalTransform", CraftScale, 0);
        Engine("kits/apollo/aps", "Apollo/bluedog_LM_Ascent_Engine", "", CraftScale, 0);

        // A leg out along +x, folded as it rides to the Moon; only the forward one carries the ladder and porch, and the others a probe.
        var leg = Scene("Descent_Leg");
        var carrier = leg.File.Root.Descendants().First(n => n.Clips.Any(c => c.Name == "deploy"));
        var place = At(1.33179f, 55.44348f, 0, Ahead, LanderFoot, CraftScale, CraftScale);
        var folds = Moved(leg, carrier, "deploy");
        var plain = new PartWriter(_writer.Root, n => Skip(n) || n.Name is "Ladder" or "Porch" or "GroundProbe");

        plain.Write("kits/apollo/leg-frame", PartTextures, b => b.Add(leg, carrier, place, n => Skip(n) || folds.ContainsKey(n) || n.Name == "Porch"));
        plain.Rig("kits/apollo/leg", leg, carrier, "deploy", carrier, place, PartTextures);
        _writer.Write("kits/apollo/leg-porch", PartTextures, b => b.Add(leg, leg.Find("Porch"), place, Skip));
        _writer.Write("kits/apollo/leg-ladder", PartTextures, b => b.Add(leg, leg.Find("Ladder"), place, Skip));
        _writer.Rig("kits/apollo/leg-probe", leg, carrier, "deploy", leg.Find("GroundProbe"), place, PartTextures);

        Print("descent, ascent", (AscentFoot - LanderFoot) * CraftScale, (57.74859f + 0.04f - AscentFoot) * CraftScale);
        Print("dps, aps pivots", (55.01678f + 0.2f - LanderFoot) * CraftScale, (56.52207f - AscentFoot) * CraftScale);

    }

    // The launcher as its own Saturn V assembly has it, with the tower to the north and y = 0 on its deck.
    private static void Launcher(string source) {

        const float AxisX = -3.14972f;
        const float AxisZ = -0.59999f;
        const float Deck = 6.95249f;

        var writer = new PartWriter(_writer.Root, n => n.Name is "Size_SLS" or "Size_Saturn_IB" or "Shape_Rect_Short" or "Shape_Rect_Long" or "Shape_Rect_Alt_1" or "Shape_Rect_Alt_2"
            or "Footing" or "Cap" or "Elevator_Group" or "Pad_1A" or "Pad_2A" or "Section_10" or "Crew_2x" or "Side_2X" or "Mast_2" or "ShuttleCraneMountTube" or "Railing_Sec_1" or "Size_1875" or "Railing");

        MuScene Load(string name) => new(Path.Combine(source, name + ".mu"), true);

        Matrix4x4 Stand(float x, float y, float z, Quaternion turn) =>
            Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(x - AxisX, y - Deck, z - AxisZ) * Matrix4x4.CreateScale(Tall) * MuModelBuilder.MirrorZ * Matrix4x4.CreateRotationY(MathF.PI / 2);

        bool Off(MuObject node) => writer.Hides(node);

        var deck = Load("SaturnMobileLauncherClamp");

        writer.Write("site/lc-39a-apollo/launcher", HullTextures / 2, b => b.Add(deck, deck.File.Root, Stand(AxisX, 2.2925f, AxisZ, Ahead), Off));
        writer.Write("site/lc-39a-apollo/pedestals", PartTextures, b => b.Add(deck, deck.File.Root, Stand(AxisX, 2.2925f, AxisZ, Ahead), n => n.Name == "Launcher_Base"));

        var core = Load("SaturnTowerCoreSection");
        var tower = new (MuScene Scene, float X, float Y, float Z, Func<MuObject, bool> Skip)[] {

            (Load("SaturnTowerBaseAngled"), 10.85028f, 6.9525f, AxisZ, Off),
            (core, 10.85028f, 22.52143f, AxisZ, Off),
            (core, 10.85028f, 53.72143f, AxisZ, n => Off(n) || n.Name is "Section_4" or "Section_6" or "Section_8"),
            (Load("SaturnTowerCrewSection"), 10.85028f, 65.42142f, AxisZ, Off),
            (core, 10.85028f, 69.32144f, AxisZ, n => Off(n) || n.Name is "Section_2" or "Section_3" or "Section_4" or "Section_6" or "Section_8"),
            (Load("SaturnTowerTop"), 10.85028f, 73.22142f, AxisZ, Off),
            (Load("SaturnTowerCrewFloor"), 10.85028f, 66.19915f, AxisZ, Off),

        };

        writer.Write("site/lc-39a-apollo/tower", HullTextures / 2, b => {

            foreach (var (scene, x, y, z, skip) in tower) {

                b.Add(scene, scene.File.Root, Stand(x, y, z, Ahead), skip);

            }

        });

        var crane = Load("SaturnHammerheadCrane");

        writer.Write("site/lc-39a-apollo/crane", PartTextures, b => b.Add(crane, crane.File.Root, Stand(10.85028f, 77.65143f, AxisZ, Ahead), Off));

        // Each arm's mount stays on the tower, and the arm is written about its own hinge as it stands connected.
        foreach (var (name, file, x, y, z) in new[] {

            ("arm-1", "SaturnTowerSwingArm1", 6.23028f, 17.67962f, -3.54999f),
            ("arm-2", "SaturnTowerSwingArm2", 6.23028f, 29.03843f, -3.55481f),
            ("arm-3", "SaturnTowerSwingArm3", 6.5802f, 32.33889f, -3.55481f),
            ("arm-4", "SaturnTowerSwingArm4", 6.57257f, 35.43238f, -3.55481f),
            ("arm-5", "SaturnTowerSwingArm5", 6.23028f, 44.83321f, -3.55481f),
            ("arm-6", "SaturnTowerSwingArm6", 6.23028f, 49.58757f, -3.55481f),
            ("arm-7", "SaturnTowerSwingArm7", 6.23028f, 57.49476f, -3.55481f),
            ("arm-8", "SaturnTowerSwingArm8", 6.23028f, 65.33414f, -3.55481f),
            ("arm-9", "SaturnCrewArm", 6.85833f, 66.74634f, -5.55481f),

        }) {

            var scene = Load(file);
            var arm = scene.Find("Arm");
            var hinge = scene.Origin(arm);
            var clip = scene.File.Root.Descendants().SelectMany(n => n.Clips).First(c => !c.Name.Contains("Copy")).Name;
            var swing = Quaternion.CreateFromRotationMatrix(Moved(scene, scene.File.Root, clip)[arm]);
            var place = Stand(x, y, z, Ahead);
            var at = Vector3.Transform(hinge, place);
            var bare = file is "SaturnTowerSwingArm1" ? "Size_1" : file is "SaturnTowerSwingArm2" ? "SaturnTowerArmJExt" : "";

            Print($"{name} hinge, swing", at.X, at.Y, at.Z, -2 * MathF.Atan2(swing.Y, swing.W) * 180 / MathF.PI);
            writer.Write($"site/lc-39a-apollo/{name}-mount", PartTextures, b => b.Add(scene, scene.File.Root, place * Matrix4x4.CreateTranslation(-at), n => Off(n) || n == arm));
            writer.Write($"site/lc-39a-apollo/{name}", PartTextures, b => b.Add(scene, arm, place * Matrix4x4.CreateTranslation(-at), n => Off(n) || n.Name == bare));

        }

        // One of four arms that hold it down, out along +x from the axis.
        var hold = Load("HoldArmSaturnV");
        var holdPlace = Matrix4x4.CreateTranslation(-4.18332f, 0, 0) * Matrix4x4.CreateScale(Tall) * MuModelBuilder.MirrorZ * Matrix4x4.CreateRotationY(MathF.PI);
        var pieces = Moved(hold, hold.File.Root, "SaturnVHoldArmRetract");

        writer.Write("site/lc-39a-apollo/hold-down", PartTextures, b => b.Add(hold, hold.File.Root, holdPlace, n => Off(n) || pieces.ContainsKey(n)));
        writer.Rig("site/lc-39a-apollo/hold-down", hold, hold.File.Root, "SaturnVHoldArmRetract", hold.File.Root, holdPlace, PartTextures);

        var mast = Load("SaturnLauncherTSM");
        var falls = Moved(mast, mast.File.Root, "SaturnTSM");
        var number = 0;

        foreach (var (x, y, z, turn) in new[] {

            (-4.55319f, 8.22595f, 4.72824f, new Quaternion(0, 0.78818f, 0, -0.61545f)),
            (-1.74625f, 8.22595f, -5.92822f, new Quaternion(0, 0.61545f, 0, 0.78818f)),
            (-1.88841f, 8.21453f, 4.76684f, new Quaternion(0, 0.63356f, 0, -0.7737f)),

        }) {

            var place = Stand(x, y, z, turn);

            number++;
            writer.Write($"site/lc-39a-apollo/tail-mast-{number}", PartTextures, b => b.Add(mast, mast.File.Root, place, n => Off(n) || falls.ContainsKey(n)));
            writer.Rig($"site/lc-39a-apollo/tail-mast-{number}", mast, mast.File.Root, "SaturnTSM", mast.File.Root, place, PartTextures);

        }

    }

    // About its gimbal, turned so that the side away from the vehicle's axis faces +x.
    private static void Engine(string name, string part, string gimbal, float scale, float turn, Func<MuObject, bool>? skip = null) {

        var scene = Part(part);
        var pivot = gimbal.Length > 0 ? Height(scene, gimbal) : 0;
        var exit = scene.File.Root.Descendants().Any(n => n.Name == "thrustTransform") ? Height(scene, "thrustTransform") : float.NaN;

        _writer.Write(name, HullTextures / 2, b => b.Add(scene, scene.File.Root, Matrix4x4.CreateTranslation(0, -pivot, 0) * Matrix4x4.CreateScale(scale) * MuModelBuilder.MirrorZ * Matrix4x4.CreateRotationY(turn), n => Skip(n) || skip?.Invoke(n) == true));
        Print($"{name} pivot, length", pivot, (pivot - exit) * scale);

    }

}
