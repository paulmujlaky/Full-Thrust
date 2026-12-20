using System.Numerics;
using FullThrust.Assets;
using FullThrust.Core.Vehicles;
using FullThrust.ModelGen.Ksp;

namespace FullThrust.ModelGen.Vehicles;

// Starship V3 from the Starship Expansion Project's Block 3 parts (a Kerbal Space Program mod by Kari and team; its art is
// all rights reserved, kept under external/sep for private use and not redistributed). The parts are joined at their attach
// nodes as KSP would, scaled back to full size, and split into the stage bodies and the pieces that move.
public static class SepStarship {

    // Where the mod's Assets/BL3 folder is; set before Build.
    public static string Assets = "";

    // KSP parts are 0.625 of full size.
    private const float Scale = 1.6f;

    // Longest side of any converted texture. The sources are 4096 square.
    private const int HullTextures = 2048;
    private const int PartTextures = 1024;

    // Unity's x and z swapped: mirrors into a right-handed frame and turns the ship's windward side to azimuth 0 in one step.
    private static readonly Matrix4x4 Swap = new(0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 1);

    // Variants a part switch would hide, effects volumes, and engines (placed by the vehicle definition instead).
    private static readonly string[] Hidden = ["atmofx_envelope", "TestTiles", "Ablative 39", "Plume Magic", "RB3", "RC3_3", "RM3_2", "RM3_8"];

    private static bool Skip(MuObject node) => Hidden.Contains(node.Name) || node.Name is "6" or "6_SF";

    public static Dictionary<string, ModelData> Build(VehicleDefinition vehicle) {

        MuScene Part(string name) => new(Path.Combine(Assets, $"SEP_26_{name}.mu"));

        var core = Part("BOOSTER_CORE");
        var cluster = Part("BOOSTER_CLUSTER");
        var fin = Part("BOOSTER_GRIDFIN");
        var shipCore = Part("SHIP_CORE");
        var nose = Part("SHIP_PEZ");
        var raptor = Part("RAPTOR_3");

        // Each part's frame in the booster core's, in KSP units: stacked parts meet node to node without turning.
        var clusterAt = Matrix4x4.CreateTranslation(core.Origin(core.Find("node_bottom")) - cluster.Origin(cluster.Find("node_top_Cluster")));
        var shipAt = Matrix4x4.CreateTranslation(core.Origin(core.Find("node_top")) - shipCore.Origin(shipCore.Find("node_bottom")));
        var noseAt = Matrix4x4.CreateTranslation(shipCore.Origin(shipCore.Find("node_top")) - nose.Origin(nose.Find("node_bottom"))) * shipAt;

        // Engine mounts in the cluster; the lowest bell's lip is the vehicle's y = 0.
        var mounts = cluster.File.Root.Descendants().Where(n => n.Name.StartsWith("node_R", StringComparison.Ordinal)).ToArray();
        var engineLength = (raptor.Origin(raptor.Find("node_top_R3")).Y - raptor.Origin(raptor.Find("node_bottom_R3_SL")).Y) * Scale;
        var vacuumLength = (raptor.Origin(raptor.Find("node_top_R3")).Y - raptor.Origin(raptor.Find("node_bottom_R3_VAC")).Y) * Scale;
        var floor = mounts.Min(m => Vector3.Transform(cluster.Origin(m), clusterAt).Y) * Scale - engineLength;

        var toVehicle = Matrix4x4.CreateScale(Scale) * Swap * Matrix4x4.CreateTranslation(0, -floor, 0);
        var shipBase = Vector3.Transform(core.Origin(core.Find("node_top")), toVehicle).Y;
        var toShip = toVehicle * Matrix4x4.CreateTranslation(0, -shipBase, 0);

        var models = new Dictionary<string, ModelData>();

        Console.WriteLine($"SEP layout (metres; azimuth from +X towards -Z): engine {engineLength:F2} long, vacuum engine {vacuumLength:F2}");
        Console.WriteLine($"  booster: length {shipBase:F2}");

        foreach (var group in mounts.GroupBy(m => m.Name[..m.Name.LastIndexOf('_')])) {

            var points = group.Select(m => Vector3.Transform(Vector3.Transform(cluster.Origin(m), clusterAt), toVehicle)).ToArray();

            Console.WriteLine($"  engines {group.Key}: {points.Length} at radius {points.Average(Radius):F3}, y {points[0].Y:F3}, azimuths {string.Join(" ", points.Select(p => Azimuth(p).ToString("F1")))}");

        }

        // Booster: tanks, chines and truss, with the engine bay shielding from the cluster.
        var booster = new MuModelBuilder(HullTextures);

        booster.Add(core, core.File.Root, toVehicle, Skip);
        booster.Add(cluster, cluster.File.Root, clusterAt * toVehicle, Skip);
        models["booster.glb"] = booster.Build("booster");

        // One grid fin, as it stands at azimuth 0 about its own mount; the definition places it three times.
        var finNode = fin.Origin(fin.Find("node_gridfin"));
        var finModel = new MuModelBuilder(PartTextures);

        finModel.Add(fin, fin.Find("actuatemesh"), Matrix4x4.CreateTranslation(-finNode) * Matrix4x4.CreateScale(Scale) * MuModelBuilder.MirrorZ);
        models["gridfin.glb"] = finModel.Build("gridfin");

        foreach (var node in core.File.Root.Descendants().Where(n => n.Name.StartsWith("node_gridfin_", StringComparison.Ordinal))) {

            var at = Vector3.Transform(core.Origin(node), toVehicle);

            Console.WriteLine($"  grid fin: radius {Radius(at):F3}, azimuth {Azimuth(at):F1}, y {at.Y:F3}");

        }

        // Ship: tank section and payload nose, plus each flap's fixed hinge fairings.
        var ship = new MuModelBuilder(HullTextures);

        ship.Add(shipCore, shipCore.File.Root, shipAt * toShip, Skip);
        ship.Add(nose, nose.File.Root, noseAt * toShip, Skip);

        foreach (var (file, node, body, bodyAt) in new[] {

            ("SHIP_AFT_LEFT_FLAP", "node_fin_left", shipCore, shipAt),
            ("SHIP_AFT_RIGHT_FLAP", "node_fin_right", shipCore, shipAt),
            ("SHIP_FWD_LEFT_FLAP", "node_fin_left", nose, noseAt),
            ("SHIP_FWD_RIGHT_FLAP", "node_fin_right", nose, noseAt),

        }) {

            var flap = Part(file);
            var flapAt = Matrix4x4.CreateTranslation(Vector3.Transform(body.Origin(body.Find(node)), bodyAt) - flap.Origin(flap.Find(node))) * toShip;
            var moving = flap.File.Root.Descendants().First(n => n.Name.Equals("ActuateMesh", StringComparison.OrdinalIgnoreCase));

            ship.Add(flap, flap.File.Root, flapAt, n => n == moving || Skip(n));

            // The moving surface, about its station on the hull as if that were at azimuth 0.
            var station = Vector3.Transform(flap.Origin(flap.Find(node)), flapAt);
            var azimuth = Azimuth(station);
            var toPart = flapAt * Matrix4x4.CreateTranslation(-station) * Matrix4x4.CreateRotationY(-azimuth * MathF.PI / 180);
            var name = $"{(file.Contains("AFT") ? "aft" : "forward")}-flap-{(azimuth < 180 ? "a" : "b")}";
            var surface = new MuModelBuilder(PartTextures);

            surface.Add(flap, moving, toPart, Skip);
            models[name + ".glb"] = surface.Build(name);

            var hinge = flap.World(moving) * toPart;
            var axis = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitX, hinge));

            Console.WriteLine($"  {name}: radius {Radius(station):F3}, azimuth {azimuth:F1}, y {station.Y:F3}; hinge pivot {hinge.Translation:F3} axis {axis:F4}");

        }

        models["ship.glb"] = ship.Build("ship");

        var top = models["ship.glb"];

        top.ComputeBounds();
        Console.WriteLine($"  ship: base {shipBase:F2}, length {top.BoundsMax.Y:F2}");

        foreach (var node in shipCore.File.Root.Descendants().Where(n => n.Name.StartsWith("node_raptor_", StringComparison.Ordinal) || n.Name is "node_raptorv_1" or "node_raptorv_2" or "node_raptorv_3")) {

            var at = Vector3.Transform(Vector3.Transform(shipCore.Origin(node), shipAt), toShip);

            Console.WriteLine($"  ship engine {node.Name}: radius {Radius(at):F3}, azimuth {Azimuth(at):F1}, y {at.Y:F3}");

        }

        // Engines hang from their mount, nozzle down; the sea-level and vacuum versions share a powerhead.
        var mount = raptor.Origin(raptor.Find("node_top_R3"));
        var toEngine = Matrix4x4.CreateTranslation(-mount) * Matrix4x4.CreateScale(Scale) * MuModelBuilder.MirrorZ;
        var gimbal = raptor.Find("Gimbal");

        foreach (var (name, other) in new[] { ("raptor-3", "R3Vac_Stuff"), ("raptor-3-vac", "R3_SL_Stuff") }) {

            var engine = new MuModelBuilder(PartTextures);

            engine.Add(raptor, gimbal, toEngine, n => n.Name == other || n.Name == "LOX_Shield");
            models[name + ".glb"] = engine.Build(name);

        }

        foreach (var model in models.Values) {

            model.ComputeBounds();

        }

        return models;

    }

    private static float Radius(Vector3 p) => MathF.Sqrt(p.X * p.X + p.Z * p.Z);

    private static float Azimuth(Vector3 p) => (MathF.Atan2(-p.Z, p.X) * 180 / MathF.PI + 360) % 360;

}
