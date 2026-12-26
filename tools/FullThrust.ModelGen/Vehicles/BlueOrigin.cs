using System.Globalization;
using System.Numerics;
using FullThrust.Assets;
using FullThrust.ModelGen.Ksp;

namespace FullThrust.ModelGen.Vehicles;

// New Glenn from BERD (NoLifeJordan and Dylan Semrau, MIT), New Shepard by Matheo G (GPL-2.0), the ship Jacklyn from GravityIssue (sixwhite, MIT),
// LC-36's buildings from New-Glenn-Standalone (CC BY 3.0 US), and parachutes from Kartoffelkuchen's Dragon (all rights reserved). All kept under
// external/ for private use and never committed. What it prints about moving parts is what the kits in data/design name.
public sealed class BlueOrigin {

    // Bring the hulls to 7 m, and New Shepard to the 19 m it stands with its capsule.
    private const float GlennScale = 1.6f;
    private const float ShepardScale = 1.18f;

    // The ship is 115.9 m long.
    private const float ShipScale = 1.55f;

    // Tundra's launch sites are drawn as small as its rockets.
    private const float SiteScale = 1.464f;

    // The Falcon 1 stand's table brought under New Shepard's legs.
    private const float TableScale = 1.3f;

    private const int HullTextures = 2048;
    private const int PartTextures = 1024;

    // Shares of a moving part's way that count as standing still.
    private const float Still = 0.02f;

    // Paint schemes the parts come with beside the one flown, and shapes that only cut holes.
    private static readonly string[] Hidden = ["Black", "White", "depthMask", "ArmatureVulcan"];

    // Out along the mods' -z or +z, to +x.
    private static readonly Matrix4x4 OutOfFront = new(0, 0, -1, 0, 0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 0, 1);
    private static readonly Matrix4x4 OutOfBack = new(0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 1);

    private static string _root = "";

    private readonly record struct Move(Vector3 Pivot, Vector3 Axis, float Degrees, Vector3 Slide, float From, float Until);

    private static bool Skip(MuObject node) => Hidden.Contains(node.Name);

    public static void Build(string external, string modelsRoot) {

        _root = modelsRoot;

        Glenn(Path.Combine(external, "berd", "Blue-Exploration-Rocketry-Division-1.0", "BERD", "Parts", "NewGlenn"));
        Shepard(Path.Combine(external, "new-shepard", "Without Real Fuel", "GameData", "NewShepard"));
        Parachutes(Path.Combine(external, "kk", "GameData", "Kartoffelkuchen", "KK_SpXCD"));
        Ship(new MuScene(Path.Combine(external, "gravity-issue", "GameData", "GravityIssue", "KKStatics", "JacklynLPV", "jacklynlpv.mu")));
        Sites(external);

    }

    private static void Glenn(string source) {

        MuScene Part(string name) => new(Path.Combine(source, name + ".mu"));

        var toMetres = Matrix4x4.CreateScale(GlennScale) * MuModelBuilder.MirrorZ;
        var skirt = Part("GS1EngineSkirt");
        var interstage = Part("GS1Interstage");
        var tank = Part("GS1Tank");
        var upper = Part("GS2Tank");
        var mount = Part("GS2EngineMount");
        var floor = Height(skirt, "node_stack_bottom");
        var ends = 12.5f;
        var upperEnds = 5.85f;

        Write("kits/new-glenn/engine-section", HullTextures, b => b.Add(skirt, skirt.File.Root, Matrix4x4.CreateTranslation(0, -floor, 0) * toMetres, Skip));
        Write("kits/new-glenn/tank", HullTextures, b => b.Add(tank, tank.File.Root, Matrix4x4.CreateTranslation(0, ends, 0) * toMetres, Skip));
        Write("kits/new-glenn/interstage", HullTextures, b => b.Add(interstage, interstage.File.Root, Matrix4x4.CreateTranslation(0, -Height(interstage, "node_stack_bottom"), 0) * toMetres, Skip));

        Print("section, tank and interstage", (Height(skirt, "node_stack_top") - floor) * GlennScale, ends * 2 * GlennScale, (Height(interstage, "node_stack_top") - Height(interstage, "node_stack_bottom")) * GlennScale);

        // Its engine mount hangs under the tank, inside the interstage.
        var under = -upperEnds - Height(mount, "node_stack_top");

        Write("kits/new-glenn/upper-tank", HullTextures, b => {

            b.Add(upper, upper.File.Root, Matrix4x4.CreateTranslation(0, upperEnds, 0) * toMetres, Skip);
            b.Add(mount, mount.File.Root, Matrix4x4.CreateTranslation(0, under + upperEnds, 0) * toMetres, Skip);

        });

        Print("upper tank", upperEnds * 2 * GlennScale);

        var be4 = Part("BE4");
        var be3 = Part("BE3U");

        Engine("kits/new-glenn/be-4", be4, 0, Height(be4, "thrustTransform"), GlennScale);
        Engine("kits/new-glenn/be-3u", be3, Height(be3, "fixed"), Height(be3, "thrustTransform"), GlennScale);

        foreach (var node in skirt.File.Root.Descendants().Where(n => n.Name.StartsWith("node_engine_", StringComparison.Ordinal))) {

            var at = skirt.Origin(node);

            Print($"be-4 radius, azimuth, pivot", MathF.Sqrt(at.X * at.X + at.Z * at.Z) * GlennScale, Azimuth(at), (at.Y - Height(be4, "node_stack_top") - floor) * GlennScale);

        }

        var engine = mount.Origin(mount.Find("node_engine_1"));

        Print("be-3u radius, azimuth, pivot", MathF.Sqrt(engine.X * engine.X + engine.Z * engine.Z) * GlennScale, Azimuth(engine), (engine.Y - Height(be3, "node_stack_top") + Height(be3, "fixed") + under + upperEnds) * GlennScale);

        // One leg hinged at its foot, folding out through the panel over it.
        var leg = Part("GlennLeg");
        var shield = leg.Find("Shield");
        var legFrame = Matrix4x4.CreateScale(GlennScale) * OutOfFront;
        var folds = Moved(leg, shield, "DeployLeg");

        Write("kits/new-glenn/leg-bay", PartTextures, b => b.Add(leg, leg.File.Root, legFrame, n => Skip(n) || folds.ContainsKey(n)));
        Rig("kits/new-glenn/leg", leg, shield, "DeployLeg", shield, legFrame, PartTextures);

        var strake = Part("GlennStrake");
        var fin = Part("GlennCanard");

        Write("kits/new-glenn/strake", PartTextures, b => b.Add(strake, strake.File.Root, Matrix4x4.CreateTranslation(-strake.Origin(strake.Find("node_strake"))) * toMetres, Skip));
        Write("kits/new-glenn/fin", PartTextures, b => b.Add(fin, fin.File.Root, toMetres, Skip));

        // The ring stays on the stage when the halves leave.
        var fairing = Part("GlennFairing");
        var adapter = Part("GlennPayloadAdapter");
        var foot = Height(fairing, "node_stack_bottom");
        var seat = Height(fairing, "node_stack_top") - foot;

        Write("kits/new-glenn/payload-adapter", PartTextures, b => {

            b.Add(fairing, fairing.Find("Ring"), Matrix4x4.CreateTranslation(0, -foot, 0) * toMetres, Skip);
            b.Add(adapter, adapter.File.Root, Matrix4x4.CreateTranslation(0, seat - Height(adapter, "node_stack_bottom"), 0) * toMetres, n => Skip(n) || n.Name == "Wide");

        });

        Print("payload adapter", (seat + Height(adapter, "node_stack_top") - Height(adapter, "node_stack_bottom")) * GlennScale);

        // The mod stretches it by one more segment of wall for a full-length one.
        const float Segment = 6.168f;

        Write("kits/new-glenn/fairing", HullTextures, b => {

            var place = Matrix4x4.CreateTranslation(0, -foot, 0) * toMetres;

            b.Add(fairing, fairing.Find("Base"), place, Skip);
            b.Add(fairing, fairing.Find("Wall"), place, Skip);
            b.Add(fairing, fairing.Find("Cone"), Matrix4x4.CreateTranslation(0, Segment, 0) * place, Skip);

        });

    }

    private static void Shepard(string source) {

        var core = new MuScene(Path.Combine(source, "Core", "NewShepardCore.mu"));
        var pod = new MuScene(Path.Combine(source, "Pod", "New_Shepard_Ext.mu"));
        var body = core.Find("New, shepard");
        var nozzle = core.Find("engine");
        var toMetres = Matrix4x4.CreateScale(ShepardScale) * MuModelBuilder.MirrorZ;
        var legs = Moved(core, body, "legs2");
        var brakes = Moved(core, body, "brake2");

        const float Lip = -6.714f;
        const float Mount = -6.18f;
        const float Top = 6.5f;
        const float CapsuleFoot = -1.2f;

        core.Pose(body, "legs2", 0);
        core.Pose(body, "brake2", 0);

        Write("kits/new-shepard/booster", HullTextures, b => b.Add(core, body, Matrix4x4.CreateTranslation(0, -Lip, 0) * toMetres, n => n == nozzle || legs.ContainsKey(n) || brakes.ContainsKey(n)), Paint);
        Print("booster", (Top - Lip) * ShepardScale);

        Write("kits/new-shepard/be-3pm", PartTextures, b => b.Add(core, nozzle, Matrix4x4.CreateTranslation(0, -Mount, 0) * toMetres), Paint);
        Print("be-3pm pivot, length", (Mount - Lip) * ShepardScale, (Mount - Lip) * ShepardScale);

        // Measured from the booster's foot, on its axis.
        Rig("kits/new-shepard/leg", core, body, "legs2", core.Find("pieds1"), Matrix4x4.CreateTranslation(0, -Lip, 0) * Matrix4x4.CreateScale(ShepardScale) * OutOfBack, PartTextures);
        Rig("kits/new-shepard/brake", core, body, "brake2", core.Find("frein2"), Matrix4x4.CreateTranslation(0, -Lip, 0) * toMetres, PartTextures);

        Write("kits/new-shepard/capsule", HullTextures, b => b.Add(pod, pod.Find("New_shepard_Pod_Ext"), Matrix4x4.CreateTranslation(0, -CapsuleFoot, 0) * toMetres), Paint);

    }

    // Canopies on their lines, a metre across and tall whatever size they fly at, and the riser each hangs on, a metre long.
    private static void Parachutes(string source) {

        foreach (var (file, prefix, name) in new[] { ("KK_SpXCD_drogueChutes", "drogueChute", "drogue"), ("KK_SpXCD_mainChutes", "mainChute", "main") }) {

            var scene = new MuScene(Path.Combine(source, file + ".mu"));

            foreach (var part in new[] { "canopy", "mainline" }) {

                var node = scene.Find($"{prefix}_{part}");
                var points = node.Mesh!.Positions;
                var low = new Vector3(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z));
                var high = new Vector3(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z));
                var wide = MathF.Max(high.X - low.X, high.Y - low.Y);

                Print($"{name} {part} low, high", low.X, low.Y, low.Z, high.X, high.Y, high.Z);

                // Stored lying along z and shrunk to nothing, so it is taken from the mesh itself.
                var up = new Matrix4x4(1, 0, 0, 0, 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 1);
                var size = Matrix4x4.CreateTranslation(0, 0, -low.Z) * Matrix4x4.CreateScale(part == "canopy" ? 1 / wide : 1, part == "canopy" ? 1 / wide : 1, 1 / (high.Z - low.Z));

                Write($"kits/parachutes/{name}-{(part == "canopy" ? part : "riser")}", PartTextures, b => b.AddRaw(scene, node, size * up));

            }

        }

    }

    // Lies as the drone ship does, bow to the north, with its deck at y = 0.
    private static void Ship(MuScene scene) {

        var place = Matrix4x4.CreateScale(ShipScale) * MuModelBuilder.MirrorZ * Matrix4x4.CreateRotationY(MathF.PI / 2);
        var deck = FalconPads.Surface(scene, place, 0, 0);

        Print("deck over the keel", deck);
        Write("site/jacklyn/jacklyn", HullTextures, b => b.Add(scene, scene.File.Root, place * Matrix4x4.CreateTranslation(0, -deck, 0)));

    }

    private static void Sites(string external) {

        var tundra = Path.Combine(external, "tundra-space-center", "TundrasSpaceCenterV2.0.2", "GameData", "TundraSpaceCenter", "Pads");
        var glenn = new MuScene(Path.Combine(Directory.GetDirectories(Path.Combine(external, "new-glenn-standalone"))[0], "GameData", "EDBMods", "Parts", "LC-36", "LC-36.mu"));
        var towers = new MuScene(Path.Combine(tundra, "TSC_36", "TLC_36.mu"));
        var gantry = new MuScene(Path.Combine(tundra, "TSC_05", "TLC_05.mu"));
        var table = new MuScene(Path.Combine(external, "launch-towers", "Gamedata", "Science818", "Parts", "Launcher Towers", "SpaceX", "Omelek", "F1Pad.mu"));

        // The hangars and tanks stand where they do round the pad, which the model marks at this point; its aerial photograph of the ground is left out.
        var pad = new Vector3(-179, 0, 26);

        Write("site/lc-36/buildings", PartTextures, b => b.Add(glenn, glenn.File.Root, MuModelBuilder.MirrorZ * Matrix4x4.CreateTranslation(-pad), n => n.Name is "Plane" or "Cube" or "Cube.001"), Paint);

        // The tower of the old Atlas pad, on its own foot.
        var foot = new Vector3(-15.9f, 5.2f, 19.8f);

        Write("site/lc-36/umbilical-tower", PartTextures, b => {

            var place = Matrix4x4.CreateScale(1, 1, -1) * Matrix4x4.CreateTranslation(-foot) * Matrix4x4.CreateScale(SiteScale);

            b.Within = ((new Vector3(-9, 0, -9)) * SiteScale, new Vector3(9, 90, 9) * SiteScale);
            b.Add(towers, towers.File.Root, place, n => n.Name is "TLC_36_BASE" or "SLC_TOWERS" or "WATER" or "TLC_36_ASSETS");

        }, Paint);

        // A Redstone gantry, about as tall as New Shepard.
        var stand = new Vector3(0, 0.25f, 28.6f);

        Write("site/launch-site-one/gantry", PartTextures, b => {

            var place = MuModelBuilder.MirrorZ * Matrix4x4.CreateTranslation(-stand);

            b.Within = (new Vector3(-4, -1, -3), new Vector3(4, 30, 8));
            b.Add(gantry, gantry.Find("TLC_05_ASSETS"), place, n => n.Name.StartsWith("Blast", StringComparison.Ordinal));

        }, Gantry);

        Write("site/launch-site-one/table", PartTextures, b => b.Add(table, table.All("F1_Strongback_-_F1_Pad_base-1-1").First(), Matrix4x4.CreateTranslation(0, -0.13f, 0) * Matrix4x4.CreateScale(TableScale, 1, TableScale) * MuModelBuilder.MirrorZ), Gantry);

        // A round slab of concrete, for the launch pad and the landing pad alike, with SpaceX's mark and the scorches round it painted over.
        var zone = new MuScene(Path.Combine(external, "landing-zones", "GameData", "Fossil Industries", "SpaceX Landing Pads", "LZ4", "LZ4.mu"));
        var top = FalconPads.Surface(zone, MuModelBuilder.MirrorZ, 3, 3);

        Write("site/launch-site-one/pad", HullTextures, b => b.Add(zone, zone.File.Root, MuModelBuilder.MirrorZ * Matrix4x4.CreateTranslation(0, -top, 0)), after: Repaint);

    }

    // The picture seen from above, with one half laid over the other, and plain slabs from beside it over its middle.
    private static void Repaint(ModelData model) {

        const float Mark = 0.16f;
        const float Edge = 0.03f;

        foreach (var picture in model.Textures) {

            var (wide, high) = (picture.Width, picture.Height);
            var old = (byte[])picture.Pixels.Clone();

            for (var i = 0; i < wide * high; i++) {

                var x = i % wide;
                var y = i / wide;
                var side = Math.Min(x, wide - 1 - x);
                var reach = new Vector2(x / (float)wide - 0.5f, y / (float)high - 0.5f).Length();
                var cover = Math.Clamp((Mark - reach) / Edge, 0, 1);
                var other = (Math.Min(y + (int)(high * 0.24f), high - 1) * wide + side) * 4;

                for (var c = 0; c < 3; c++) {

                    picture.Pixels[i * 4 + c] = (byte)(old[(y * wide + side) * 4 + c] * (1 - cover) + old[other + c] * cover);

                }

            }

        }

    }

    // Colours of materials that name none, or that lean on textures the mod comes without.
    private static MaterialData? Paint(string material) => material.Split('-')[0] switch {

        "blanc" or "New Material" => Of(material, 0.86f, 0.86f, 0.85f, 0.45f),
        "Mat.7" or "New Material 2" => Of(material, 0.02f, 0.05f, 0.09f, 0.1f),
        "No Name" or "LC" => Of(material, 0.74f, 0.75f, 0.75f, 0.55f),
        "model_airport_metal_01" => Of(material, 0.46f, 0.48f, 0.5f, 0.5f),
        "ksp_pad_pipes_diff" => Of(material, 0.48f, 0.49f, 0.49f, 0.55f),
        "model_vab_exterior_details_01" => Of(material, 0.3f, 0.32f, 0.34f, 0.6f),
        var name when name.StartsWith("model_vab_exterior", StringComparison.Ordinal) => Of(material, 0.7f, 0.71f, 0.72f, 0.5f),
        _ => null,

    };

    private static MaterialData? Gantry(string material) => material switch {

        "model_airport_metal_01" => Of(material, 0.42f, 0.44f, 0.46f, 0.5f),
        "Pad-blue" => Of(material, 0.36f, 0.37f, 0.38f, 0.6f),
        _ => Of(material, 0.68f, 0.68f, 0.66f, 0.6f),

    };

    private static MaterialData Of(string name, float red, float green, float blue, float roughness) => new() { Name = name, BaseColor = new Brutal.Numerics.float4(red, green, blue, 1), Metallic = 0, Roughness = roughness };

    private static void Engine(string name, MuScene scene, float pivot, float exit, float scale) {

        Write(name, PartTextures, b => b.Add(scene, scene.File.Root, Matrix4x4.CreateTranslation(0, -pivot, 0) * Matrix4x4.CreateScale(scale) * MuModelBuilder.MirrorZ, Skip));
        Print($"{name} length", (pivot - exit) * scale);

    }

    // What a clip moves by itself, beyond being carried along: how far from its first key to its last, about the part's own frame.
    private static Dictionary<MuObject, Matrix4x4> Moved(MuScene scene, MuObject carrier, string clip) {

        scene.Pose(carrier, clip, 1);

        var end = scene.File.Root.Descendants().ToDictionary(n => n, scene.World);

        scene.Pose(carrier, clip, 0);

        var moved = new Dictionary<MuObject, Matrix4x4>();

        foreach (var node in carrier.Descendants().Where(n => n != carrier && n.Parent is not null)) {

            Matrix4x4.Invert(end[node.Parent!], out var toParent);
            Matrix4x4.Invert(scene.World(node), out var home);

            var own = home * (end[node] * toParent) * scene.World(node.Parent!);
            var turn = Quaternion.CreateFromRotationMatrix(Bare(own));
            var origin = scene.Origin(node);

            if (MathF.Abs(turn.W) < 0.99999f || Vector3.Distance(Vector3.Transform(origin, own), origin) > 0.002f) {

                moved[node] = own;

            }

        }

        return moved;

    }

    // Each piece that a clip moves as a model of its own in the frame `place` gives, with what moves it, from the outermost joint in.
    private static void Rig(string name, MuScene scene, MuObject carrier, string clip, MuObject root, Matrix4x4 place, int textures) {

        var moved = Moved(scene, carrier, clip);

        Matrix4x4.Invert(place, out var back);

        var low = new Vector3(0, float.MaxValue, 0);
        var lowPiece = "";
        var counts = new Dictionary<string, int>();

        foreach (var node in root.Descendants().Where(moved.ContainsKey)) {

            var joints = new List<Move>();
            var whole = Matrix4x4.Identity;

            for (var at = node; at is not null; at = at.Parent) {

                if (!moved.TryGetValue(at, out var own)) {

                    continue;

                }

                var there = back * own * place;
                var turn = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(Bare(there)));
                var pivot = Vector3.Transform(scene.Origin(at), place);
                var (from, until) = scene.Span(carrier, clip, at, Still);

                turn = turn.W < 0 ? -turn : turn;
                joints.Insert(0, new Move(pivot, turn.W > 0.99999f ? Vector3.UnitZ : Vector3.Normalize(new Vector3(turn.X, turn.Y, turn.Z)), 2 * MathF.Acos(MathF.Min(turn.W, 1)) * 180 / MathF.PI, Vector3.Transform(pivot, there) - pivot, from, until));
                whole *= there;

            }

            if (!Drawn(node, moved)) {

                continue;

            }

            var plain = new string([.. node.Name.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == '_')]).Replace('_', '-');
            var piece = counts.TryGetValue(plain, out var seen) ? $"{plain}-{seen + 1}" : plain;

            counts[plain] = seen + 1;

            Write($"{name}-{piece}", textures, b => b.Add(scene, node, place, n => Skip(n) || n != node && moved.ContainsKey(n)), Paint);
            Console.WriteLine($"    \"motions\": [ {string.Join(", ", joints.Select(Json))} ]");

            foreach (var part in Pieces(node, moved)) {

                foreach (var p in part.Mesh!.Positions) {

                    var rest = Vector3.Transform(Vector3.Transform(new Vector3(p.X, p.Y, p.Z), scene.World(part)), place);
                    var there = Vector3.Transform(rest, whole);

                    if (there.Y < low.Y - 0.001f) {

                        low = there;
                        lowPiece = string.Create(CultureInfo.InvariantCulture, $"{piece}, {rest.X:F3} {rest.Y:F3} {rest.Z:F3} at rest");

                    }

                }

            }

        }

        Console.WriteLine($"  lowest at the end: {low:F3} of {lowPiece}");

    }

    private static IEnumerable<MuObject> Pieces(MuObject node, Dictionary<MuObject, Matrix4x4> moved) {

        if (Skip(node)) {

            yield break;

        }

        if (node.Rendered && node.Mesh is not null) {

            yield return node;

        }

        foreach (var child in node.Children.Where(c => !moved.ContainsKey(c))) {

            foreach (var below in Pieces(child, moved)) {

                yield return below;

            }

        }

    }

    private static bool Drawn(MuObject node, Dictionary<MuObject, Matrix4x4> moved) => Pieces(node, moved).Any();

    private static string Json(Move move) {

        static string Of(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"[{v.X:0.###}, {v.Y:0.###}, {v.Z:0.###}]");

        return string.Create(CultureInfo.InvariantCulture, $"{{ \"pivot\": {Of(move.Pivot)}, \"axis\": {Of(move.Axis)}, \"angleDeg\": {move.Degrees:0.##}, \"slide\": {Of(move.Slide)}, \"from\": {move.From:0.##}, \"until\": {move.Until:0.##} }}");

    }

    // A matrix's rotation without its scale or a mirror.
    private static Matrix4x4 Bare(Matrix4x4 m) {

        var x = Vector3.Normalize(new Vector3(m.M11, m.M12, m.M13));
        var y = Vector3.Normalize(new Vector3(m.M21, m.M22, m.M23));
        var z = Vector3.Normalize(new Vector3(m.M31, m.M32, m.M33));

        return new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);

    }

    private static float Height(MuScene scene, string node) => scene.Origin(scene.Find(node)).Y;

    private static float Azimuth(Vector3 p) => (MathF.Atan2(p.Z, p.X) * 180 / MathF.PI + 360) % 360;

    private static void Print(string what, params float[] numbers) => Console.WriteLine($"  {what}: {string.Join(", ", numbers.Select(n => n.ToString("F3", CultureInfo.InvariantCulture)))}");

    private static void Write(string name, int textures, Action<MuModelBuilder> add, Func<string, MaterialData?>? paint = null, Action<ModelData>? after = null) {

        var builder = new MuModelBuilder(textures) { Paint = paint };

        add(builder);

        var model = builder.Build(Path.GetFileName(name));
        after?.Invoke(model);
        var output = Path.Combine(_root, name + ".glb");

        model.ComputeBounds();
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        GltfModelWriter.WriteGlb(model, output, "FullThrust.ModelGen");

        Console.WriteLine($"{name}.glb: {model.TriangleCount} triangles, bounds {model.BoundsMin} .. {model.BoundsMax}");

    }

}
