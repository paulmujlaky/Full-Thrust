using System.Numerics;
using FullThrust.Assets;
using FullThrust.ModelGen.Ksp;
using static FullThrust.ModelGen.Vehicles.PartWriter;

namespace FullThrust.ModelGen.Vehicles;

// Vulcan and its boosters from KODS (NoLifeJordan), its RL10 from Bluedog Design Bureau (CC BY-NC-SA) and Space Launch Complex 41 from Real Launch Sites.
// All kept under external/ for private use and never committed. What it prints is what the kits in data/design name.
public sealed class Vulcan {

    // Brings the hull to 5.4 m, and the RL10's nozzle to 1.57 m.
    private const float Scale = 5.4f / 3.5f;
    private const float UpperEngineScale = 1.707f;

    private const int HullTextures = 2048;
    private const int PartTextures = 1024;

    // Heights in the parts' own frames that the craft's nodes do not give.
    private const float NozzleExit = -2.0544f;
    private const float Segment = 3.4f;

    // Other sizes and paints that share the parts' files, and shapes that only cut holes or glow.
    private static readonly HashSet<string> Hidden = [
        "Boattail", "Classic", "Single", "ShieldMesh", "ShieldWall", "depthMask", "DomeShort", "DomeTall", "TankShort", "TankTall", "RacewayShort", "RacewayTall",
        "BlueBase", "BlueWall", "BlueCone", "Black", "GEM63", "GEM63XLogive", "innerGlow", "RL10_1", "RL10_A5", "RL10_A42N", "RL10_C1", "RL10C3Nozzle",
    ];

    private readonly string _external;
    private readonly PartWriter _parts;

    private Vulcan(string external, string modelsRoot) {

        _external = external;
        _parts = new PartWriter(modelsRoot, Skip);

    }

    public static void Build(string external, string modelsRoot) {

        var vulcan = new Vulcan(external, modelsRoot);

        vulcan.Booster();
        vulcan.Centaur();
        vulcan.Pad();

    }

    private static bool Skip(MuObject node) => Hidden.Contains(node.Name);

    private MuScene Part(string name) => new(Path.Combine(_external, "kods", name + ".mu"));

    // From heights in a part's frame to metres over its foot.
    private static Matrix4x4 From(float foot, float scale = Scale) => Matrix4x4.CreateTranslation(0, -foot, 0) * Matrix4x4.CreateScale(scale) * MuModelBuilder.MirrorZ;

    private void Booster() {

        var tank = Part("VulcanCoreTank");
        var mount = Part("VulcanEngineMount");
        var engine = Part("BE4");
        var interstage = Part("VulcanInterstage");

        // Everything is measured from the tank's middle, and the stage's foot is where its nozzles end.
        var mountAt = Height(tank, "node_stack_bottom") - Height(mount, "node_stack_top");
        var engineAt = mountAt + Height(mount, "node_engine_1") - Height(engine, "node_stack_top");
        var foot = engineAt + NozzleExit;
        var top = Height(tank, "node_stack_top");

        _parts.Write("kits/vulcan/engine-section", HullTextures, b => b.Add(mount, mount.File.Root, From(foot - mountAt), Skip));
        _parts.Write("kits/vulcan/tank", HullTextures, b => b.Add(tank, tank.File.Root, From(foot), Skip));
        _parts.Write("kits/vulcan/interstage", HullTextures, b => b.Add(interstage, interstage.File.Root, From(Height(interstage, "node_stack_bottom")), Skip));
        _parts.Write("kits/vulcan/be-4", PartTextures, b => b.Add(engine, engine.File.Root, From(0), Skip));

        Print("skirt's foot, tank's foot and top, length", (mountAt + Height(mount, "node_stack_bottom") - foot) * Scale, (Height(tank, "node_stack_bottom") - foot) * Scale, (top - foot) * Scale, (top - foot + Height(interstage, "node_stack_top") - Height(interstage, "node_stack_bottom")) * Scale);
        Print("be-4 radius, pivot, length", mount.Origin(mount.Find("node_engine_2")).X * Scale, (engineAt - foot) * Scale, -NozzleExit * Scale);

        // Its side with the struts faces the core, which is -x here.
        var motor = Part("bluedog_AtlasV_GEM63");
        var strut = Part("bluedog_AtlasV_SRMDecoupler");
        var seat = tank.Origin(tank.Find("node_booster5"));
        var node = motor.Origin(motor.Find("GEMnode"));
        var held = strut.Origin(strut.Find("motorNode")) - strut.Origin(strut.Find("srm_decoupler_node"));
        var nozzle = motor.Find("GEM63XL").Descendants().First(n => n.Name == "thrustTransform");
        var turned = Matrix4x4.CreateScale(Scale) * new Matrix4x4(0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 1);
        var low = seat.Y + held.Y - node.Y;

        _parts.Write("kits/vulcan/gem-63xl", HullTextures, b => b.Add(motor, motor.File.Root, Matrix4x4.CreateTranslation(0, low - foot, 0) * turned, Skip));
        Print("gem 63xl ring, nozzle's height, exit", (seat.X + held.Z - node.Z) * Scale, (motor.Origin(nozzle).Y + low - foot) * Scale, (low - 6.53f - foot) * Scale);

    }

    private void Centaur() {

        var tank = Part("CentaurVTank");
        var mount = Part("CentaurVMount");
        var engine = new MuScene(Path.Combine(_external, "bdb-rl10", "bluedog_CentaurD_RL10.mu"));
        var nozzles = new MuScene(Path.Combine(_external, "bdb-rl10", "RL10ExtraNozzles.mu"));
        var foot = Height(tank, "node_stack_bottom");
        var mountAt = foot - Height(mount, "node_stack_top");
        var pivot = Height(engine, "gimbalJoint");

        _parts.Write("kits/vulcan/centaur", HullTextures, b => {

            b.Add(tank, tank.File.Root, From(foot), Skip);
            b.Add(mount, mount.File.Root, From(foot - mountAt), Skip);

        });

        _parts.Write("kits/vulcan/rl10c", PartTextures, b => {

            b.Add(engine, engine.File.Root, From(pivot, UpperEngineScale), Skip);
            b.Add(nozzles, nozzles.Find("RL10C11Nozzle"), From(pivot, UpperEngineScale), Skip);

        });

        Print("centaur length", (Height(tank, "node_stack_top") - foot) * Scale);
        Print("rl10 radius, pivot, length", mount.Origin(mount.Find("node_engine_2")).X * Scale, (mountAt + Height(mount, "node_engine_1") - foot) * Scale - (Height(engine, "baseJoint") - pivot) * UpperEngineScale, (pivot + 0.972f) * UpperEngineScale);

        // The ring and the adapter stay on the stage when the halves leave.
        var fairing = Part("VulcanFairing");
        var adapter = Part("VulcanPayloadAdapter");
        var ring = Height(fairing, "node_stack_bottom");
        var seat = Height(fairing, "node_stack_top");

        _parts.Write("kits/vulcan/payload-adapter", PartTextures, b => {

            b.Add(fairing, fairing.File.Root, From(ring), n => Skip(n) || n.Name is "Base" or "Wall" or "Cone");
            b.Add(adapter, adapter.File.Root, From(ring - seat + Height(adapter, "node_stack_bottom")), Skip);

        });

        Print("payload adapter", (seat - ring + Height(adapter, "node_stack_top") - Height(adapter, "node_stack_bottom")) * Scale);

        foreach (var (name, walls) in new[] { ("fairing", 1), ("fairing-long", 2) }) {

            _parts.Write($"kits/vulcan/{name}", HullTextures, b => {

                b.Add(fairing, fairing.Find("Base"), From(ring), Skip);

                for (var i = 0; i < walls; i++) {

                    b.Add(fairing, fairing.Find("Wall"), From(ring - Segment * i), Skip);

                }

                b.Add(fairing, fairing.Find("Cone"), From(ring - Segment * walls), Skip);

            });

        }

    }

    private void Pad() {

        var site = new MuScene(Path.Combine(_external, "real-launch-sites", "TWRLS", "SLC41.mu"));

        // The mobile platform and its mast alone, squared up and grown until the boosters clear its deck.
        const float grown = 1.22f;

        var square = MuModelBuilder.MirrorZ * Matrix4x4.CreateRotationY(MathF.PI / 18);

        static bool Ground(MuObject node) => Skip(node) || node.Name is "asphaultlight" or "concretebare" or "corrugated" or "grass" or "roof";

        _parts.Write("site/slc-41/launch-table", PartTextures, b => {

            b.Within = (new Vector3(-14, 4.5f, -14) * grown, new Vector3(14, 70, 14) * grown);
            b.Add(site, site.File.Root, square * Matrix4x4.CreateScale(grown), Ground);

        });

        _parts.Write("site/slc-41/lightning-tower", PartTextures, b => {

            b.Within = (new Vector3(-9, -1, -9), new Vector3(9, 110, 9));
            b.Add(site, site.File.Root, square * Matrix4x4.CreateTranslation(-40, -1.4f, -51.7f), Ground);

        });

    }

}
