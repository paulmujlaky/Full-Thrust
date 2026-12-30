using Brutal.Numerics;
using System.Text.Json;
using FullThrust.Assets;
using FullThrust.ModelGen;
using FullThrust.ModelGen.Vehicles;

// dotnet run --project tools/FullThrust.ModelGen -- [build [recipes-scatter.json [output name fragment]]] | vehicles [id] | pad-b [model prefix] | profile <model.glb> [rx ry rz [upx upy upz]] | axis <model.glb> [mesh] | preview <model.glb> <out.png> [rx ry rz [upx upy upz]]| inspect <model.glb>
var repository = FindRepository();
var modelsRoot = Path.Combine(repository, "data", "models");

if (args.Length >= 2 && args[0] == "mu-info") {

    // Prints a KSP part model's object tree: mesh sizes, materials and textures, to `depth` levels (default all).
    FullThrust.ModelGen.Ksp.MuReport.Print(args[1], args.Length >= 3 ? int.Parse(args[2]) : int.MaxValue);

    return;

}

if (args.Length >= 3 && args[0] == "mu-convert") {

    // Converts a whole KSP part model to a .glb as it stands, for looking at: mu-convert <part.mu> <out.glb> [max texture size].
    var scene = new FullThrust.ModelGen.Ksp.MuScene(args[1]);
    var builder = new FullThrust.ModelGen.Ksp.MuModelBuilder(args.Length >= 4 ? int.Parse(args[3]) : 1024);

    builder.Add(scene, scene.File.Root, FullThrust.ModelGen.Ksp.MuModelBuilder.MirrorZ);

    var converted = builder.Build(Path.GetFileNameWithoutExtension(args[2]));

    converted.ComputeBounds();
    FullThrust.Assets.GltfModelWriter.WriteGlb(converted, args[2]);
    Console.WriteLine($"{args[2]}: {converted.TriangleCount} triangles, bounds {converted.BoundsMin} .. {converted.BoundsMax}");

    return;

}

if (args.Length >= 2 && args[0] == "mu-nodes") {

    // Lists a KSP part model's empty objects (attach nodes, thrust and pivot transforms) in the part's frame: position, then its y and z axes.
    var scene = new FullThrust.ModelGen.Ksp.MuScene(args[1]);

    foreach (var node in scene.File.Root.Descendants()) {

        if (node.HasCollider || node.Descendants().Any(n => n.Rendered) || (args.Length >= 3 && !node.Name.Contains(args[2], StringComparison.OrdinalIgnoreCase))) {

            continue;

        }

        var world = scene.World(node);
        var up = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.TransformNormal(System.Numerics.Vector3.UnitY, world));
        var forward = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.TransformNormal(System.Numerics.Vector3.UnitZ, world));

        Console.WriteLine($"{node.Name,-34} at {world.Translation:F3}  y {up:F2}  z {forward:F2}  parent {node.Parent?.Name}");

    }

    return;

}

if (args.Length >= 2 && args[0] == "mu-bounds") {

    // Lists a KSP part model's objects that are drawn, to `depth` levels (default 2): the box they fill in the part's frame with z mirrored, triangles and materials.
    var scene = new FullThrust.ModelGen.Ksp.MuScene(args[1]);

    void List(FullThrust.ModelGen.Ksp.MuObject node, int level, int depth) {

        var drawn = node.Descendants().Where(n => n.Rendered && n.Mesh is not null).ToList();
        var points = drawn.SelectMany(n => n.Mesh!.Positions.Select(p => System.Numerics.Vector3.Transform(new System.Numerics.Vector3(p.X, p.Y, p.Z), scene.World(n) * FullThrust.ModelGen.Ksp.MuModelBuilder.MirrorZ))).ToList();

        if (points.Count == 0) {

            return;

        }

        Console.WriteLine($"{new string(' ', level * 2)}{node.Name}: {points.Aggregate(System.Numerics.Vector3.Min):F2} .. {points.Aggregate(System.Numerics.Vector3.Max):F2}, {drawn.Sum(n => n.Mesh!.Submeshes.Sum(s => s.Length / 3))}t, materials {string.Join(",", drawn.SelectMany(n => n.Materials).Distinct())}");

        foreach (var child in level < depth ? node.Children : []) {

            List(child, level + 1, depth);

        }

    }

    List(scene.File.Root, 0, args.Length >= 3 ? int.Parse(args[2]) : 2);

    return;

}

if (args.Length >= 1 && args[0] == "vehicles") {

    VehicleModels.Build(Path.Combine(repository, "data"), modelsRoot, args.Length >= 2 ? args[1] : null);

    return;

}

if (args.Length >= 1 && args[0] == "pad-b") {

    // Converts Pad B from the mod unpacked in external/f3s-gse (https://github.com/f346-KSP/F3s-GSE).
    PadB.Build(Path.Combine(repository, "external", "f3s-gse", "F3s-GSE", "Game Data"), modelsRoot, args.Length >= 2 ? args[1] : "");

    return;

}

if (args.Length >= 1 && args[0] == "falcon") {

    // Converts the Falcon kit from Tundra Exploration unpacked in external/tundra (https://spacedock.info/mod/223).
    TundraFalcon.Build(Path.Combine(repository, "external", "tundra", "GameData", "TundraExploration", "Parts", "Ghidorah9"), modelsRoot);

    return;

}

if (args.Length >= 1 && args[0] == "saturn") {

    // Converts Saturn V, Apollo and their launcher from the mods unpacked in external/bdb and external/launch-pads; see Apollo.
    Apollo.Build(Path.Combine(repository, "external"), modelsRoot);

    return;

}

if (args.Length >= 1 && args[0] == "shuttle") {

    // Converts the Space Shuttle from what is unpacked under external/; see Shuttle for which.
    Shuttle.Build(Path.Combine(repository, "external"), modelsRoot);

    return;

}

if (args.Length >= 1 && args[0] == "payloads") {

    // Converts the space station, Hubble and satellites from what is unpacked under external/: payloads [iss | hubble | satellites]; see Payloads.
    Payloads.Build(Path.Combine(repository, "external"), modelsRoot, args.Length >= 2 ? args[1] : "");

    return;

}

if (args.Length >= 1 && args[0] == "artemis") {

    // Converts SLS, Orion and Launch Complex 39B from what is unpacked under external/; see Artemis for which.
    Artemis.Build(Path.Combine(repository, "external"), modelsRoot);

    return;

}

if (args.Length >= 1 && args[0] == "shuttle-pad") {

    // Converts the Shuttle's launch pad from the mods unpacked under external/; see ShuttlePad for which.
    ShuttlePad.Build(Path.Combine(repository, "external"), modelsRoot);

    return;

}

if (args.Length >= 1 && args[0] == "runways") {

    // Draws every runway that the celestial file lists, from Poly Haven textures; see Runways.
    Runways.Build(repository, modelsRoot);

    return;

}

if (args.Length >= 1 && args[0] == "grounds") {

    // Lays roads and lawns and puts up the buildings round the launch sites, from the maps under external/osm; see GroundBuilder.
    FullThrust.ModelGen.Grounds.GroundBuilder.Build(repository);

    return;

}

if (args.Length >= 1 && args[0] == "blue-origin") {

    // Converts New Glenn, New Shepard, their pads and ship from the mods unpacked under external/; see BlueOrigin for which.
    BlueOrigin.Build(Path.Combine(repository, "external"), modelsRoot);

    return;

}

if (args.Length >= 1 && args[0] == "vulcan") {

    // Converts Vulcan and its launch table from the mods unpacked under external/; see Vulcan for which.
    Vulcan.Build(Path.Combine(repository, "external"), modelsRoot);

    return;

}

if (args.Length >= 1 && args[0] == "starbase") {

    // Converts Starbase's first pad, its bays and test stands from the mods unpacked under external/; see Starbase.
    Starbase.Build(Path.Combine(repository, "external"), modelsRoot);

    return;

}

if (args.Length >= 1 && args[0] == "landspace") {

    // Converts Zhuque-3 and its launch pad from the mods unpacked under external/; see LandSpace for which.
    LandSpace.Build(Path.Combine(repository, "external"), modelsRoot);

    return;

}

if (args.Length >= 1 && args[0] == "soyuz") {

    // Converts Soyuz, its spacecraft and its launch pad from the mods unpacked under external/: soyuz [rocket | pad]; see Soyuz for which.
    Soyuz.Build(Path.Combine(repository, "external"), modelsRoot, args.Length >= 2 ? args[1] : "");

    return;

}

if (args.Length >= 1 && args[0] == "recovery") {

    // Converts legs and grid fins from Kerbal Reusability Expansion unpacked in external/kre (https://github.com/EmbersArc/KerbalReusabilityExpansion).
    RecoveryGear.Build(Path.Combine(repository, "external", "kre", "KerbalReusabilityExpansion"), modelsRoot);

    return;

}

if (args.Length >= 1 && args[0] == "falcon-pads") {

    // Falcon's launch stands, drone ship and landing zones, each from its own mod under external/; those not there are left out.
    var parts = Path.Combine(repository, "external");

    foreach (var (folder, convert) in new (string, Action<string, string>)[] {

        (Path.Combine(parts, "tundra", "GameData", "TundraExploration", "Parts", "FALCON_CLAMP"), FalconPads.Stands),
        (Path.Combine(parts, "kk", "GameData", "Launchers Pack", "Rockets", "SpaceX_ASDS"), FalconPads.DroneShip),
        (parts, FalconPads.Grounds),
        (Path.Combine(parts, "landing-zones", "GameData", "Fossil Industries", "SpaceX Landing Pads"), FalconPads.LandingZones),

    }) {

        if (Directory.Exists(folder)) {

            convert(folder, modelsRoot);

        } else {

            Console.WriteLine($"{folder} is missing.");

        }

    }

    return;

}

if (args.Length >= 2 && args[0] == "inspect") {

    Inspect(args[1]);

    return;

}

if (args.Length >= 3 && args[0] == "preview") {

    var numbers = args.Skip(3).Select(double.Parse).ToArray();

    Preview.Render(args[1], args[2], SourceModel.Rotation(numbers.Length >= 6 ? numbers[3..6] : null, numbers.Length >= 3 ? numbers[..3] : [0, 0, 0]));

    return;

}

if (args.Length >= 2 && args[0] == "axis") {

    Axis(args[1], args.Length >= 3 ? args[2] : "");

    return;

}

if (args.Length >= 2 && args[0] == "profile") {

    var numbers = args.Skip(2).Select(double.Parse).ToArray();

    Profile(args[1], numbers.Length >= 3 ? numbers[..3] : [0, 0, 0], numbers.Length >= 6 ? numbers[3..6] : null);

    return;

}

var recipesPath = args.Length >= 2 && args[0] == "build" ? args[1] : Path.Combine(modelsRoot, "recipes-scatter.json");

var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
var recipes = JsonSerializer.Deserialize<RecipeFile>(File.ReadAllText(recipesPath), options) ?? throw new InvalidDataException("Recipe file is empty.");

var wanted = args.Length >= 3 && args[0] == "build" ? args[2] : "";

foreach (var recipe in recipes.Models.Where(r => r.Output.Contains(wanted, StringComparison.OrdinalIgnoreCase))) {

    // Reducing its own output again would wear the model down a little more each time.
    if (recipe.StandIn == recipe.Output && !File.Exists(Path.Combine(modelsRoot, recipe.Source!)) && !Path.GetFileNameWithoutExtension(recipe.Output).Equals(Path.GetFileNameWithoutExtension(wanted), StringComparison.OrdinalIgnoreCase)) {

        Console.WriteLine($"{recipe.Output}: skipped, it would be made from itself; name it in full to rebuild it.");

        continue;

    }

    var model = Generators.Build(recipe, modelsRoot);
    var output = Path.Combine(modelsRoot, recipe.Output);

    GltfModelWriter.WriteGlb(model, output, "FullThrust.ModelGen");

    Console.WriteLine($"{recipe.Output}: {model.TriangleCount} triangles, {model.Textures.Length} textures, {new FileInfo(output).Length / 1024} KiB, bounds {model.BoundsMin} .. {model.BoundsMax}");

}

static void Inspect(string path) {

    var model = GltfModelLoader.Load(path);

    Console.WriteLine($"{model.Name}: {model.TriangleCount} triangles, bounds {model.BoundsMin} .. {model.BoundsMax}");

    for (var i = 0; i < model.Instances.Length; i++) {

        var instance = model.Instances[i];
        var mesh = model.Meshes[instance.Mesh];
        var single = new ModelData { Vertices = model.Vertices, Indices = model.Indices, Primitives = model.Primitives, Meshes = model.Meshes, Instances = [instance] };

        single.ComputeBounds();

        var materials = string.Join(",", Enumerable.Range(mesh.FirstPrimitive, mesh.PrimitiveCount).Select(p => model.Materials[model.Primitives[p].Material].Name));

        var triangles = Enumerable.Range(mesh.FirstPrimitive, mesh.PrimitiveCount).Sum(p => model.Primitives[p].IndexCount / 3);
        var centroid = float3.Zero;
        var area = 0f;

        for (var p = mesh.FirstPrimitive; p < mesh.FirstPrimitive + mesh.PrimitiveCount; p++) {

            var primitive = model.Primitives[p];

            for (var t = primitive.FirstIndex; t + 2 < primitive.FirstIndex + primitive.IndexCount; t += 3) {

                var a = float3.Transform(model.Vertices[model.Indices[t]].Position, instance.Transform);
                var b = float3.Transform(model.Vertices[model.Indices[t + 1]].Position, instance.Transform);
                var c = float3.Transform(model.Vertices[model.Indices[t + 2]].Position, instance.Transform);
                var weight = float3.Cross(b - a, c - a).Length();

                centroid += (a + b + c) / 3 * weight;
                area += weight;

            }

        }

        centroid /= MathF.Max(area, 1e-12f);

        Console.WriteLine($"  [{i}] {mesh.Name} {triangles} tris centroid {centroid} {single.BoundsMin} .. {single.BoundsMax} {materials}");

    }

}

// Silhouette by height: how far the surface reaches from the vertical axis and which material dominates, to choose crop heights.
static void Profile(string path, double[] degrees, double[]? up) {

    var model = GltfModelLoader.Load(path);
    var rotation = SourceModel.Rotation(up, degrees);
    var points = new List<(float3 Position, int Material)>();

    foreach (var instance in model.Instances) {

        var mesh = model.Meshes[instance.Mesh];

        for (var p = mesh.FirstPrimitive; p < mesh.FirstPrimitive + mesh.PrimitiveCount; p++) {

            var primitive = model.Primitives[p];

            for (var i = primitive.FirstIndex; i < primitive.FirstIndex + primitive.IndexCount; i++) {

                points.Add((float3.Transform(model.Vertices[model.Indices[i]].Position, instance.Transform * rotation), primitive.Material));

            }

        }

    }

    var min = points.Aggregate(new float3(float.MaxValue), (m, p) => float3.Min(m, p.Position));
    var max = points.Aggregate(new float3(float.MinValue), (m, p) => float3.Max(m, p.Position));
    var center = (min + max) * 0.5f;
    const int Slices = 60;

    Console.WriteLine($"bounds {min} .. {max}, axis at x {center.X} z {center.Z}");

    for (var s = Slices - 1; s >= 0; s--) {

        var y0 = min.Y + (max.Y - min.Y) * s / Slices;
        var y1 = min.Y + (max.Y - min.Y) * (s + 1) / Slices;
        var slice = points.Where(p => p.Position.Y >= y0 && p.Position.Y < y1).ToList();

        if (slice.Count == 0) {

            Console.WriteLine($"{y0,10:F3}  -");

            continue;

        }

        var radii = slice.Select(p => MathF.Sqrt((p.Position.X - center.X) * (p.Position.X - center.X) + (p.Position.Z - center.Z) * (p.Position.Z - center.Z))).Order().ToArray();
        var reach = radii[^1];
        var median = radii[radii.Length / 2];
        var material = slice.GroupBy(p => p.Material).OrderByDescending(g => g.Count()).First().Key;

        Console.WriteLine($"{y0,10:F3}  r {reach,8:F3}  median {median,8:F3}  {new string('#', (int)(40 * reach / MathF.Max(max.X - center.X, max.Z - center.Z)))}  {model.Materials[material].Name}");

    }

}

// Principal axes of the surface; a body of revolution has its symmetry axis as the eigenvector with the odd eigenvalue out.
static void Axis(string path, string filter) {

    var model = GltfModelLoader.Load(path);
    var sum = 0.0;
    var mean = new double[3];
    var triangles = new List<(double[] Center, double Weight)>();

    foreach (var instance in model.Instances) {

        var mesh = model.Meshes[instance.Mesh];

        if (!mesh.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) {

            continue;

        }

        for (var p = mesh.FirstPrimitive; p < mesh.FirstPrimitive + mesh.PrimitiveCount; p++) {

            var primitive = model.Primitives[p];

            for (var t = primitive.FirstIndex; t + 2 < primitive.FirstIndex + primitive.IndexCount; t += 3) {

                var a = float3.Transform(model.Vertices[model.Indices[t]].Position, instance.Transform);
                var b = float3.Transform(model.Vertices[model.Indices[t + 1]].Position, instance.Transform);
                var c = float3.Transform(model.Vertices[model.Indices[t + 2]].Position, instance.Transform);
                var center = (a + b + c) / 3;
                var weight = float3.Cross(b - a, c - a).Length();

                triangles.Add(([center.X, center.Y, center.Z], weight));
                sum += weight;

                for (var k = 0; k < 3; k++) {

                    mean[k] += center[k] * weight;

                }

            }

        }

    }

    var covariance = new double[3, 3];

    for (var k = 0; k < 3; k++) {

        mean[k] /= sum;

    }

    foreach (var (center, weight) in triangles) {

        for (var i = 0; i < 3; i++) {

            for (var j = 0; j < 3; j++) {

                covariance[i, j] += (center[i] - mean[i]) * (center[j] - mean[j]) * weight / sum;

            }

        }

    }

    var vectors = new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };

    for (var sweep = 0; sweep < 50; sweep++) {

        for (var p = 0; p < 2; p++) {

            for (var q = p + 1; q < 3; q++) {

                if (Math.Abs(covariance[p, q]) < 1e-15) {

                    continue;

                }

                var theta = 0.5 * Math.Atan2(2 * covariance[p, q], covariance[q, q] - covariance[p, p]);
                var (s, c) = Math.SinCos(theta);

                for (var k = 0; k < 3; k++) {

                    var kp = covariance[k, p];
                    var kq = covariance[k, q];

                    covariance[k, p] = c * kp - s * kq;
                    covariance[k, q] = s * kp + c * kq;

                }

                for (var k = 0; k < 3; k++) {

                    var pk = covariance[p, k];
                    var qk = covariance[q, k];

                    covariance[p, k] = c * pk - s * qk;
                    covariance[q, k] = s * pk + c * qk;

                }

                for (var k = 0; k < 3; k++) {

                    var kp = vectors[k, p];
                    var kq = vectors[k, q];

                    vectors[k, p] = c * kp - s * kq;
                    vectors[k, q] = s * kp + c * kq;

                }

            }

        }

    }

    Console.WriteLine($"centroid {mean[0]:F4} {mean[1]:F4} {mean[2]:F4}");

    for (var k = 0; k < 3; k++) {

        Console.WriteLine($"eigenvalue {covariance[k, k]:F4}  axis {vectors[0, k]:F5} {vectors[1, k]:F5} {vectors[2, k]:F5}");

    }

}

static string FindRepository() {

    for (var directory = new DirectoryInfo(Directory.GetCurrentDirectory()); directory is not null; directory = directory.Parent) {

        if (File.Exists(Path.Combine(directory.FullName, "FullThrust.slnx"))) {

            return directory.FullName;

        }

    }

    throw new InvalidOperationException("Run ModelGen from inside the Full-Thrust repository.");

}
