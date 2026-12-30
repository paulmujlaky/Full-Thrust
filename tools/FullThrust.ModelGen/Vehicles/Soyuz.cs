using System.Globalization;
using System.Numerics;
using Brutal.Numerics;
using FullThrust.Assets;
using FullThrust.Core.Bodies;
using FullThrust.Core.Terrain;
using FullThrust.ModelGen.Ksp;
using static FullThrust.ModelGen.Vehicles.PartWriter;

namespace FullThrust.ModelGen.Vehicles;

// Soyuz-2.1a and its spacecraft from DECQ's "Soyuz TMA and R7" (MIT), with that mod's launch table; the pit's structure from Kosmodrome (Divico) and the service gantry from Modular Launch Pads (AlphaMensae), both CC BY-NC-SA.
// All kept under external/ for private use and never committed. What it prints is what the kits in data/design name.
public sealed class Soyuz {

    private const int HullTextures = 2048;
    private const int PartTextures = 1024;

    // Heights over the core's own middle at which the parts stand, from the nodes they join at.
    private const float CoreFoot = -12.69f;
    private const float Truss = 15.235f;
    private const float BlockI = 20.353f;
    private const float Engine = 16.602f;
    private const float Adapter = 22.916f;
    private const float Service = 23.92f;
    private const float Ring = 25.757f;
    private const float Shield = 26.217f;
    private const float Descent = 27.114f;
    private const float Orbital = 29.183f;
    private const float Port = 30.426f;
    private const float Fairing = 23.623f;
    private const float FairingRadius = 1.5f;
    private const float Tower = 32.33f;
    private const float TowerTop = 36.642f;

    // Where each stage's own heights start.
    private const float UpperFoot = 15.724f;
    private const float ServiceFoot = 23.619f;
    private const float DescentFoot = 26.086f;
    private const float ShroudFoot = 23.626f;

    // Metres from the pit's floor to the deck, and what brings the pit's structure and the gantry to their real size.
    private const float Deck = 24;
    private const float PitScale = 1.61f;
    private const float GantryScale = 1.43f;

    // The launch table's deck in its own frame.
    private const float TableTop = 1.59f;

    // Out along the mod's -x, to +x.
    private static readonly Matrix4x4 OutOfLeft = Matrix4x4.CreateScale(-1, 1, 1);

    private readonly string _external;
    private readonly PartWriter _parts;

    private Soyuz(string external, string modelsRoot) {

        _external = external;
        _parts = new PartWriter(modelsRoot, _ => false);

    }

    public static void Build(string external, string modelsRoot, string only) {

        var soyuz = new Soyuz(external, modelsRoot);

        if (only != "pad") {

            soyuz.Launcher();
            soyuz.Spacecraft();
            soyuz.Wing();

        }

        if (only != "rocket") {

            soyuz.Pad();
            soyuz.Gantry();
            soyuz.Lining();

        }

    }

    private MuScene Rocket(string name) => new(Path.Combine(_external, "soyuz", "GameData", "DECQ_R7", name + ".mu"));

    private MuScene Craft(string name) => new(Path.Combine(_external, "soyuz", "GameData", "SOYUZ_SPACECRAFT", name + ".mu"));

    // From a part that stands at one height to metres over a stage's foot.
    private static Matrix4x4 At(float height, float foot) => MuModelBuilder.MirrorZ * Matrix4x4.CreateTranslation(0, height - foot, 0);

    private void Launcher() {

        var side = Rocket("FIRST_STAGE");
        var tip = Rocket("FIRST_STAGE_TOP");
        var core = Rocket("SECOND_STAGE");
        var truss = Rocket("DECOUPLER");
        var upper = Rocket("BLOCK_I");
        var engine = Rocket("RD_0110");
        var adapter = Rocket("ADAPTER_BLOCK_I");

        _parts.Write("kits/soyuz/side", HullTextures, b => {

            b.Add(side, side.File.Root, OutOfLeft * Matrix4x4.CreateTranslation(0, -CoreFoot, 0));
            b.Add(tip, tip.File.Root, OutOfLeft * Matrix4x4.CreateTranslation(1.59f - 2.426f, 5.522f - CoreFoot, 0));

        });

        _parts.Write("kits/soyuz/core", HullTextures, b => b.Add(core, core.File.Root, At(0, CoreFoot)));
        _parts.Write("kits/soyuz/truss", PartTextures, b => b.Add(truss, truss.File.Root, At(Truss, CoreFoot)));

        static bool Tail(MuObject node) => node.Name is "F1" or "F2" or "F3";

        _parts.Write("kits/soyuz/block-i", HullTextures, b => {

            b.Add(upper, upper.File.Root, At(BlockI, UpperFoot), Tail);
            b.Add(adapter, adapter.File.Root, At(Adapter, UpperFoot));

        });

        _parts.Write("kits/soyuz/rd-0110", PartTextures, b => b.Add(engine, engine.File.Root, At(Engine, UpperFoot)), after: m => Decimator.Reduce(m, 16_000));

        foreach (var node in upper.File.Root.Descendants().Where(Tail)) {

            var middle = Middle(upper, node);

            _parts.Write($"kits/soyuz/tail-{node.Name[1]}", PartTextures, b => b.Add(upper, node, At(BlockI, UpperFoot)));
            Print($"{node.Name} faces", Azimuth(middle));

        }

    }

    private static Vector3 Middle(MuScene scene, MuObject node) {

        var points = node.Descendants().Where(n => n.Rendered && n.Mesh is not null).SelectMany(n => n.Mesh!.Positions.Select(p => Vector3.Transform(new Vector3(p.X, p.Y, p.Z), scene.World(n) * MuModelBuilder.MirrorZ))).ToList();

        return points.Aggregate(Vector3.Zero, (sum, p) => sum + p) / points.Count;

    }

    private void Spacecraft() {

        var service = Craft("PAO");
        var ring = Craft("SEPARAT");
        var shield = Craft("HEAT");
        var descent = Craft("SA");
        var orbital = Craft("BO");
        var port = Craft("SOYUZ_DOCKPORT");
        var periscope = Craft("PEESCOPE");
        var towerFoot = Rocket("EAS");
        var towerTop = Rocket("EAS_TOP");

        // The cover of its main engine open.
        foreach (var node in service.File.Root.Descendants()) {

            foreach (var clip in node.Clips.Where(c => c.Name == "Default Take").ToList()) {

                service.Pose(node, clip.Name, 1);

            }

        }

        _parts.Write("kits/soyuz/service-module", HullTextures, b => {

            b.Add(service, service.File.Root, At(Service, ServiceFoot));
            b.Add(ring, ring.File.Root, At(Ring, ServiceFoot));

        });

        _parts.Write("kits/soyuz/descent-module", HullTextures, b => b.Add(descent, descent.File.Root, At(Descent, DescentFoot)));
        _parts.Write("kits/soyuz/heat-shield", PartTextures, b => b.Add(shield, shield.File.Root, At(Shield, DescentFoot)));

        foreach (var (name, lid) in new[] { ("main", "Parashute"), ("spare", "P_SPARE") }) {

            var cover = Craft(lid);

            _parts.Write($"kits/soyuz/{name}-chute-cover", PartTextures, b => b.Add(cover, cover.File.Root, At(Descent, DescentFoot), n => n.Name == "COMMAND_CHUTE"));

        }

        _parts.Write("kits/soyuz/periscope", PartTextures, b => b.Add(periscope, periscope.File.Root, Matrix4x4.CreateTranslation(0, 0.1248f, -0.3395f) * At(Descent, DescentFoot)));

        _parts.Write("kits/soyuz/orbital-module", HullTextures, b => {

            b.Add(orbital, orbital.File.Root, At(Orbital, DescentFoot));
            b.Add(port, port.File.Root, At(Port, DescentFoot));

        });

        // Each half stands its own radius off the axis in its file.
        foreach (var (name, half, off) in new[] { ("fairing-1", "SOYUZ_FAIRING2", -FairingRadius), ("fairing-2", "SOYUZ_FAIRING1", FairingRadius) }) {

            var scene = Rocket(half);
            var carrier = scene.File.Root.Descendants().First(n => n.Clips.Any(c => c.Name == "ANIM"));

            scene.Pose(carrier, "ANIM", 0);
            _parts.Write($"kits/soyuz/{name}", HullTextures, b => b.Add(scene, scene.File.Root, At(Fairing, ShroudFoot) * Matrix4x4.CreateTranslation(0, 0, off)));

        }

        _parts.Write("kits/soyuz/escape-tower", PartTextures, b => {

            b.Add(towerFoot, towerFoot.File.Root, At(Tower, ShroudFoot));
            b.Add(towerTop, towerTop.File.Root, At(TowerTop, ShroudFoot));

        });

        Console.WriteLine("  service module ports:");
        Ports(service, Service - ServiceFoot);
        Console.WriteLine("  descent module ports:");
        Ports(descent, Descent - DescentFoot);

    }

    // Where the model has its small thrusters, and the way each one blows.
    private static void Ports(MuScene scene, float rise) {

        static string Of(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"[{v.X:0.###}, {v.Y:0.###}, {v.Z:0.###}]");

        foreach (var node in scene.File.Root.Descendants().Where(n => n.Name.StartsWith("DPO", StringComparison.Ordinal))) {

            var world = scene.World(node) * MuModelBuilder.MirrorZ;
            var blows = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, world));

            Console.WriteLine($"          {{ \"propellant\": \"Thruster gas\", \"reserve\": true, \"diameter\": 0.0101, \"position\": {Of(world.Translation + new Vector3(0, rise, 0))}, \"direction\": {Of(blows)}, \"mirror\": false }},");

        }

    }

    // One wing, folded flat against the hull in four layers. Its clip bends every piece by itself, so the joints are laid out anew.
    private void Wing() {

        const float layer = 0.055f;
        const float middle = 0.02f;

        var wing = Craft("SOLAR_PANEL");
        var place = OutOfLeft;
        var hinges = new[] { 0.11f, 1.03f, 1.94f, 2.855f };
        var folds = new List<Matrix4x4>();
        var pivots = new List<Vector3>();
        var degrees = new[] { 90f, -180f, 180f, -180f };
        var carried = Matrix4x4.CreateTranslation(0, 0, 0.46f);

        for (var i = 0; i < hinges.Length; i++) {

            // Each hinge lies on the face that the next panel folds over.
            var pivot = new Vector3(hinges[i], 0, i == 0 ? 0 : middle + (i % 2 == 1 ? layer : -layer) / 2);
            var fold = Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateRotationY(degrees[i] * MathF.PI / 180) * Matrix4x4.CreateTranslation(pivot);

            pivots.Add(Vector3.Transform(pivot, carried));
            carried = fold * carried;
            folds.Add(carried);

        }

        for (var i = 0; i < hinges.Length; i++) {

            var panel = i;

            bool Other(MuObject node) => node.Rendered && node.Mesh is not null && Panel(node.Name) != panel;

            _parts.Write($"kits/soyuz/wing-{i + 1}", PartTextures, b => b.Add(wing, wing.File.Root, place * folds[panel], Other));

            var joints = Enumerable.Range(0, i + 1).Select(k => string.Create(CultureInfo.InvariantCulture, $"{{ \"group\": \"arrays\", \"pivot\": [{pivots[k].X:0.###}, 0, {pivots[k].Z:0.###}], \"axis\": [0, {(degrees[k] > 0 ? -1 : 1)}, 0], \"angleDeg\": {MathF.Abs(degrees[k])}{(k == 0 ? ", \"slide\": [0, 0, -0.46]" : "")}, \"seconds\": 6 }}"));

            Console.WriteLine($"    \"motions\": [ {string.Join(", ", joints)} ]");

        }

    }

    // Which of the four a piece belongs to; the arm at its root goes with the first.
    private static int Panel(string name) => name.StartsWith("Cube_", StringComparison.Ordinal) ? (int.Parse(name[5..], CultureInfo.InvariantCulture) - 52) / 4 : 0;

    private void Pad() {

        var table = new MuScene(Path.Combine(_external, "soyuz", "GameData", "DECQ_R7", "LAUNCH_PAD", "LaunchPad.mu"));
        var launch = table.Find("LAUNCH");
        var place = MuModelBuilder.MirrorZ * Matrix4x4.CreateTranslation(0, Deck - TableTop, 0);

        static bool Arm(MuObject node) => node.Name is "1" or "2" or "3" or "4";

        var arms = launch.Children.Where(Arm).ToList();

        _parts.Write("site/baikonur/launch-table", PartTextures, b => b.Add(table, table.File.Root, place, arms.Contains));

        foreach (var arm in arms) {

            var middle = Vector3.Transform(Middle(table, arm) * new Vector3(1, 1, -1), place);

            _parts.Write($"site/baikonur/arm-{arm.Name}", PartTextures, b => b.Add(table, arm, place), after: m => Decimator.Reduce(m, 12_000));
            Print($"arm {arm.Name} is over", middle.X, middle.Y, middle.Z);

        }

        var kosmodrome = new MuScene(Path.Combine(_external, "kosmodrome", "Kosmodrome 1.0.1", "GameData", "Kosmodrome", "Launchpad-G.mu"));

        // Its open side, x there, looks along z here, and its middle lies 5.9 off its own.
        var turned = Matrix4x4.CreateTranslation(0, -12.58f, -5.9f) * Matrix4x4.CreateScale(PitScale) * new Matrix4x4(0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, Deck - 0.1f, 0, 1);

        _parts.Write("site/baikonur/pit", PartTextures, b => b.Add(kosmodrome, kosmodrome.File.Root, turned, n => n.Name.StartsWith("tower", StringComparison.Ordinal) || n.Name is "KSCGravel.LP" or "LaunchTower" or "kscsteelgrey.Launchtower" or "kscyellow.LaunchTower" or "Launchpad K" or "steelgray.Rail"));

        _parts.Write("site/baikonur/lightning-tower", PartTextures, b => {

            foreach (var node in kosmodrome.File.Root.Descendants().Where(n => n.Name is "tower.base.001" or "tower.red.001" or "tower.white.001")) {

                b.Add(kosmodrome, node, MuModelBuilder.MirrorZ * Matrix4x4.CreateTranslation(-0.605f, -10.14f, -30.755f) * Matrix4x4.CreateScale(PitScale * 1.9f));

            }

        });

    }

    // Concrete over the pit's walls and ramp and round its lip, exactly to the shape that the celestial file gives.
    private void Lining() {

        const double lip = 9;
        const double skirt = 0.6;
        const double over = 0.12;
        const double buried = 0.4;
        const double step = 1;
        const float tile = 10;

        var file = Path.Combine(_external, "..", "data", "celestial", "earth-moon.json");
        var pit = CelestialSystemLoader.Parse(File.ReadAllText(file)).Bodies.SelectMany(b => b.Terrain?.Sites ?? []).Select(s => s.Pit).OfType<PitData>().First();
        var mesh = new MeshBuilder();
        var concrete = mesh.AddMaterial(TextureSets.Load(mesh, "concrete", Path.Combine(_parts.Root, "polyhaven", "concrete_pavement"), PartTextures));

        // Across one side at a distance along it: the middle, the wall's foot and top, and the lip's edge.
        float3[] Across(double z, double sunk) {

            var (foot, steep) = pit.Side(z);
            var top = foot + pit.Depth / steep;
            var end = pit.End(z);

            float3 At(double x, double y) => new((float)x, (float)(y + over - sunk), (float)z);

            return [At(0, end), At(foot + end / steep, end), At(top, pit.Depth), At(top + lip, pit.Depth), At(top + lip + skirt, pit.Depth - buried)];

        }

        var back = pit.Back - pit.Depth / pit.Wall;
        double[] breaks = [back - lip - skirt, back - lip, back, pit.Back, pit.HalfWidth, pit.HalfWidth + (pit.Foot - pit.HalfWidth) / 3, pit.Foot, pit.Top, pit.Top + lip, pit.Top + lip + skirt];

        for (var b = 1; b < breaks.Length; b++) {

            var (from, until) = (breaks[b - 1], breaks[b]);
            var pieces = (int)Math.Ceiling((until - from) / step);
            var rows = new float3[pieces + 1][];

            for (var i = 0; i <= pieces; i++) {

                rows[i] = Across(double.Lerp(from, until, (double)i / pieces), b == 1 && i == 0 || b == breaks.Length - 1 && i == pieces ? buried : 0);

            }

            for (var strip = 0; strip < rows[0].Length - 1; strip++) {

                // Behind the back wall there is no side wall left.
                if (Array.TrueForAll(rows, r => (r[strip + 1] - r[strip]).Length() < 0.01f)) {

                    continue;

                }

                foreach (var side in new[] { 1, -1 }) {

                    Strip(rows, strip, side);

                }

            }

        }

        _parts.Save("site/baikonur/lining", mesh.Build("lining"));

        void Strip(float3[][] rows, int strip, int side) {

            var mirror = new float3(side, 1, 1);
            var corners = new uint[rows.Length, 2];

            for (var i = 0; i < rows.Length; i++) {

                // One end of a wall may come to a point, which has no direction of its own.
                var near = Enumerable.Range(0, rows.Length).OrderBy(r => Math.Abs(r - i)).FirstOrDefault(r => (rows[r][strip + 1] - rows[r][strip]).Length() > 0.01f, i);
                var across = rows[near][strip + 1] - rows[near][strip];
                var down = 0f;

                for (var s = 0; s < strip; s++) {

                    down += (rows[i][s + 1] - rows[i][s]).Length();

                }

                for (var e = 0; e < 2; e++) {

                    var along = rows[Math.Min(i + 1, rows.Length - 1)][strip + e] - rows[Math.Max(i - 1, 0)][strip + e];
                    var place = rows[i][strip + e];
                    var length = e == 0 ? down : down + (place - rows[i][strip]).Length();

                    corners[i, e] = mesh.Vertex(new MeshVertex(place * mirror, float3.Normalize(float3.Cross(along, across)) * mirror, new float2(place.Z, side * length) / tile) { Tangent = new float4(0, 0, 1, side) });

                }

            }

            for (var i = 1; i < rows.Length; i++) {

                var (a, b, c, d) = (corners[i - 1, 0], corners[i, 0], corners[i, 1], corners[i - 1, 1]);

                if (side < 0) {

                    (b, d) = (d, b);

                }

                mesh.Triangle(a, b, c, concrete);
                mesh.Triangle(a, c, d, concrete);

            }

        }

    }

    // The two halves that close round the rocket, as they stand upright and with the sections that make them tall enough, and the mast its cables run up.
    private void Gantry() {

        const int sections = 3;
        const float section = 4;

        var folder = Path.Combine(_external, "launch-pads", "GameData", "ModularLaunchPads", "Soyuz_Base");
        var gantry = new MuScene(Path.Combine(folder, "SoyuzLaunchBaseGantry.mu"));
        var carrier = gantry.File.Root.Descendants().First(n => n.Clips.Any(c => c.Name == "SoyuzBaseGantryRetractAlt"));

        foreach (var node in gantry.File.Root.Descendants()) {

            var raised = node.Name is "Arm_Top" or "Gantry_Plats" ? sections : node.Name.StartsWith("Arm_Sec_", StringComparison.Ordinal) ? node.Name[^1] - '1' : 0;

            node.Position.Y += raised * section;

        }

        gantry.Pose(carrier, "SoyuzBaseGantryRetractAlt", 1);

        static bool Left(MuObject node) => node.Name == "Elevator" || node.Name.StartsWith("Arm_Sec_", StringComparison.Ordinal) && node.Name[^1] - '0' > sections;

        for (var half = 1; half <= 2; half++) {

            var arm = gantry.Find($"Gantry_Arm_{half}");
            var mount = gantry.Find($"Mount_Gantry_{half}");
            var pivot = gantry.Origin(arm) * new Vector3(1, 1, -1);
            var place = MuModelBuilder.MirrorZ * Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateScale(GantryScale) * Matrix4x4.CreateRotationY(MathF.PI / 2);

            _parts.Write($"site/baikonur/gantry-{half}", PartTextures, b => b.Add(gantry, arm, place, Left), after: m => Decimator.Reduce(m, 30_000));
            _parts.Write($"site/baikonur/gantry-mount-{half}", PartTextures, b => b.Add(gantry, mount, place));
            Print($"gantry {half} pivot", pivot.X * GantryScale, pivot.Y * GantryScale, pivot.Z * GantryScale);

        }

        var mast = new MuScene(Path.Combine(folder, "SoyuzLaunchBaseArmLG.mu"));
        var holder = mast.File.Root.Descendants().First(n => n.Clips.Any(c => c.Name == "SoyuzBaseFuelLGRetractB"));
        var turned = MuModelBuilder.MirrorZ * Matrix4x4.CreateScale(GantryScale) * Matrix4x4.CreateRotationY(-MathF.PI / 2);

        static bool Extra(MuObject node) => node.Name.StartsWith("Sec_", StringComparison.Ordinal);

        mast.Pose(holder, "SoyuzBaseFuelLGRetractB", 0);
        _parts.Write("site/baikonur/mast-mount", PartTextures, b => b.Add(mast, mast.Find("Mount_LG"), turned));
        _parts.Write("site/baikonur/mast", PartTextures, b => b.Add(mast, mast.Find("Arm"), turned, Extra));

        foreach (var (node, way) in Moved(mast, holder, "SoyuzBaseFuelLGRetractB")) {

            var up = Vector3.TransformNormal(Vector3.UnitY, way);

            Print($"{node.Name} turns to", up.X, up.Y, up.Z);

        }

    }

}
