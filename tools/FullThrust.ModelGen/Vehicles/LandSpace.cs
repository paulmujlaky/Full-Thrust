using System.Numerics;
using FullThrust.Assets;
using FullThrust.ModelGen.Ksp;
using static FullThrust.ModelGen.Vehicles.PartWriter;

namespace FullThrust.ModelGen.Vehicles;

// Zhuque-3 from Middle Kingdom Aerospace (Kari and Questin, all rights reserved), and its tower, launch table and works from Jiuquan HD (Jacky, after KIU, CC BY-NC-SA).
// All kept under external/ for private use and never committed. What it prints about moving parts is what the kits in data/design name.
public sealed class LandSpace {

    // Brings the hull to 4.5 m.
    private const float Scale = 1.6f;

    private const int HullTextures = 2048;
    private const int PartTextures = 1024;

    // Where the first stage's nozzles end, in its engine section's frame.
    private const float NozzleExit = -1.262f;

    // Shapes that only cut holes, and the switches players of the mod click on.
    private static readonly HashSet<string> Hidden = ["mask", "JQC_ZQ3Outer", "JQC_ZQ3Inner", "LSMainDoorCall", "LSWorkshopDoorCall", "JQSeatZQ3", "JQRelease"];

    // Out along the mod's -x, to +x.
    private static readonly Matrix4x4 OutOfLeft = Matrix4x4.CreateScale(-1, 1, 1);

    private readonly string _external;
    private readonly PartWriter _parts;

    private LandSpace(string external, string modelsRoot) {

        _external = external;
        _parts = new PartWriter(modelsRoot, Skip);

    }

    public static void Build(string external, string modelsRoot) {

        var zhuque = new LandSpace(external, modelsRoot);

        zhuque.Booster();
        zhuque.Upper();
        zhuque.Pad();

    }

    private static bool Skip(MuObject node) => Hidden.Contains(node.Name);

    private MuScene Part(string name) => new(Path.Combine(_external, "mka", $"MKA_{name}.mu"));

    private MuScene Site(string name) => new(Path.Combine(_external, "jiuquan", name + ".mu"));

    // From heights in a part's frame to metres over its foot.
    private static Matrix4x4 From(float foot, float scale = Scale) => Matrix4x4.CreateTranslation(0, -foot, 0) * Matrix4x4.CreateScale(scale) * MuModelBuilder.MirrorZ;

    private void Booster() {

        var section = Part("ZQ3_AFT");
        var tank = Part("ZQ3_CORE");
        var interstage = Part("ZQ3_Interstage");
        var engine = Part("TQ12A");
        var top = Height(section, "node_stack_top");
        var tankAt = top - Height(tank, "node_stack_bottom");
        var interstageAt = tankAt + Height(tank, "node_stack_top") - Height(interstage, "node_stack_bottom");

        static bool Engine(MuObject node) => node.Name.StartsWith("TQ-12A", StringComparison.Ordinal);

        _parts.Write("kits/zhuque-3/engine-section", HullTextures, b => b.Add(section, section.File.Root, From(NozzleExit), n => Skip(n) || Engine(n)));
        _parts.Write("kits/zhuque-3/tank", HullTextures, b => b.Add(tank, tank.File.Root, From(Height(tank, "node_stack_bottom")), Skip));
        _parts.Write("kits/zhuque-3/interstage", HullTextures, b => b.Add(interstage, interstage.File.Root, From(Height(interstage, "node_stack_bottom")), Skip));
        _parts.Write("kits/zhuque-3/tq-12a", PartTextures, b => b.Add(engine, engine.File.Root, From(engine.Origin(engine.Find("Gimbal")).Y), Skip), after: m => Decimator.Reduce(m, 12_000));

        Print("tank's foot, interstage's foot, length", (top - NozzleExit) * Scale, (interstageAt + Height(interstage, "node_stack_bottom") - NozzleExit) * Scale, (interstageAt + Height(interstage, "node_stack_top") - NozzleExit) * Scale);
        Print("tq-12a pivot over its exit", (engine.Origin(engine.Find("Gimbal")).Y - Height(engine, "node_bottom")) * Scale);

        foreach (var node in section.File.Root.Descendants().Where(Engine)) {

            var at = section.Origin(node);

            Print($"{node.Name} radius, azimuth, height", MathF.Sqrt(at.X * at.X + at.Z * at.Z) * Scale, Azimuth(at), (at.Y - NozzleExit) * Scale);

        }

        // One leg from its seat on the hull, folding out.
        var leg = Part("ZQ3_LEG");
        var hinge = leg.Origin(leg.Find("node_leg1"));
        var carrier = leg.Find("ZQ3UNITYLEG");
        var legFrame = Matrix4x4.CreateTranslation(-hinge) * Matrix4x4.CreateScale(Scale) * OutOfLeft;
        var moved = Moved(leg, carrier, "Scene");
        var seat = section.Origin(section.Find("node_leg2"));

        _parts.Write("kits/zhuque-3/leg-mount", PartTextures, b => b.Add(leg, leg.File.Root, legFrame, n => Skip(n) || moved.ContainsKey(n)));
        _parts.Rig("kits/zhuque-3/leg", leg, carrier, "Scene", carrier, legFrame, PartTextures);
        Print("leg radius, azimuth, height", MathF.Sqrt(seat.X * seat.X + seat.Z * seat.Z) * Scale, Azimuth(seat), (seat.Y - NozzleExit) * Scale);

        var fin = Part("ZQ3_GridFin");
        var clip = fin.File.Root.Descendants().First(n => n.Clips.Count > 0);
        var folds = Moved(fin, clip, clip.Clips[0].Name);

        _parts.Rig("kits/zhuque-3/grid-fin", fin, clip, clip.Clips[0].Name, clip, Matrix4x4.CreateScale(Scale) * OutOfLeft, PartTextures);
        Print("grid fin's moving pieces", folds.Count);

        foreach (var node in interstage.File.Root.Descendants().Where(n => n.Name.StartsWith("node_fin", StringComparison.Ordinal))) {

            var at = interstage.Origin(node);

            Print($"{node.Name} radius, azimuth, height", MathF.Sqrt(at.X * at.X + at.Z * at.Z) * Scale, Azimuth(at), (at.Y + interstageAt - NozzleExit) * Scale);

        }

        var strake = Part("ZQ3_Strake");
        var root = tank.Origin(tank.Find("node_strake2"));

        _parts.Write("kits/zhuque-3/strake", PartTextures, b => b.Add(strake, strake.File.Root, Matrix4x4.CreateTranslation(-strake.Origin(strake.Find("node_strake_on"))) * From(0), Skip));
        Print("strake radius, height", root.X * Scale, (root.Y + tankAt - NozzleExit) * Scale);

    }

    private void Upper() {

        var tank = Part("ZQ3_UPPER");
        var engine = Part("ZQ3_TQ15A");
        var fairing = Part("ZQ3_FAIRING");
        var foot = Height(tank, "node_stack_bottom");
        var engineAt = Height(tank, "node_engine") - Height(engine, "node_top");
        var swings = engine.Find("TQ15AGIMBAL");
        var pivot = engine.Origin(swings).Y;

        // The frame the engine hangs in belongs to the stage; a spare part lies far off it.
        bool Frame(MuObject node) => Skip(node) || node == swings || node.Parent?.Name == "GameObject" && node.Name == "Cylinder";

        _parts.Write("kits/zhuque-3/upper-tank", HullTextures, b => {

            b.Add(tank, tank.File.Root, From(foot), Skip);
            b.Add(engine, engine.File.Root, From(foot - engineAt), Frame);

        });

        _parts.Write("kits/zhuque-3/tq-15a", PartTextures, b => b.Add(engine, swings, From(pivot), Skip));
        Print("upper length, engine's pivot, its length", (Height(tank, "node_stack_top") - foot) * Scale, (engineAt + pivot - foot) * Scale, (pivot - Height(engine, "node_bottom")) * Scale);

        // Halves part along x here, so they are turned to bulge towards +x.
        var half = fairing.Find("FairingHalf");
        var turned = Matrix4x4.CreateScale(Scale) * new Matrix4x4(0, 0, -1, 0, 0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 0, 1);

        _parts.Write("kits/zhuque-3/fairing", HullTextures, b => b.Add(fairing, half, turned, Skip));
        _parts.Write("kits/zhuque-3/payload-adapter", PartTextures, b => b.Add(fairing, fairing.Find("FairingAdapter"), From(0), Skip));
        Print("payload adapter", Height(fairing, "node_stack_top") * Scale);

    }

    private void Pad() {

        var tower = Site("JQK_ZQ3Tower");
        var table = Site("JQVABZQ3");
        var works = Site("JQC_LandSpace");

        // Beside the trench rather than across it.
        var place = MuModelBuilder.MirrorZ * Matrix4x4.CreateRotationY(MathF.PI / 2);
        var outer = tower.Find("Zhuque3_Launch_Pad_Mod4");
        var inner = tower.Find("Zhuque3_Launch_Pad_Mod1");
        var swings = Moved(tower, outer, "ZQ3_Launch_Tower4").Concat(Moved(tower, inner, "ZQ3_Launch_Tower1")).Select(m => m.Key).ToHashSet();

        _parts.Write("site/lc-96b/tower", HullTextures, b => b.Add(tower, tower.File.Root, place, n => Skip(n) || swings.Contains(n)));
        _parts.Rig("site/lc-96b/gantry", tower, outer, "ZQ3_Launch_Tower4", outer, place, PartTextures);
        _parts.Rig("site/lc-96b/arm", tower, inner, "ZQ3_Launch_Tower1", inner, place, PartTextures);

        foreach (var node in swings) {

            var at = Vector3.Transform(tower.Origin(node), place);

            Print($"{node.Name} hinge", at.X, at.Y, at.Z);

        }

        _parts.Write("site/lc-96b/table", PartTextures, b => b.Add(table, table.File.Root, place, Skip));
        _parts.Write("site/lc-96b/works", HullTextures, b => b.Add(works, works.File.Root, MuModelBuilder.MirrorZ, Skip));

    }

}
