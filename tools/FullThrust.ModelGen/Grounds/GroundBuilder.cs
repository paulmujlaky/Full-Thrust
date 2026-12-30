using System.Text.Json;
using Brutal.Numerics;
using FullThrust.Assets;
using FullThrust.Core.Bodies;
using FullThrust.Core.Space;
using FullThrust.Core.Terrain;
using FullThrust.ModelGen.Ksp;
using FullThrust.ModelGen.Vehicles;

namespace FullThrust.ModelGen.Grounds;

// Turns the maps under external/osm into data/terrain/earth.paving, which the ground is painted from, and one model of buildings, tanks and masts per region.
public static class GroundBuilder {

    // Metres across the pieces a region is cut into, so that those out of sight are not drawn.
    private const float Tile = 900;

    // Square metres past which a building is given the look of a large one.
    private const float Large = 2600;

    // Metres of a tank's radius past which it is a ball, as those of the pads are.
    private const float Sphere = 7.5f;

    // What the map calls tanks that it has down as buildings.
    private static readonly string[] Tanks = [" tank", "Liquid hydrogen", "Liquid oxygen"];

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    // In the names of places where things are made or kept, which have doors rather than windows.
    private static readonly string[] Works = ["Hangar", "Processing", "Integration", "Facility", "Assembly", "Factory", "Warehouse", "Storage", "Shop", "Plant", "Terminal", "Parking", "Building A", "Barn", "Logistics", "Fab"];

    private static readonly float3[] Metals = [new(0.46f, 0.455f, 0.43f), new(0.53f, 0.53f, 0.51f), new(0.38f, 0.38f, 0.355f), new(0.42f, 0.37f, 0.29f), new(0.28f, 0.33f, 0.37f), new(0.34f, 0.31f, 0.25f)];
    private static readonly float3[] Plasters = [new(0.48f, 0.44f, 0.36f), new(0.53f, 0.51f, 0.46f), new(0.41f, 0.345f, 0.26f), new(0.44f, 0.41f, 0.36f), new(0.36f, 0.29f, 0.22f)];
    private static readonly float3[] Concretes = [new(0.36f, 0.35f, 0.31f), new(0.43f, 0.42f, 0.38f), new(0.30f, 0.29f, 0.26f)];

    public static void Build(string repository) {

        var data = Path.Combine(repository, "data");
        var plan = JsonSerializer.Deserialize<GroundPlan>(File.ReadAllText(Path.Combine(data, "models", "recipes-grounds.json")), Options)!;
        var earth = CelestialSystemLoader.Parse(File.ReadAllText(Path.Combine(data, "celestial", "earth-moon.json"))).Bodies.Single(b => b.Name == "Earth");

        foreach (var work in plan.Works) {

            var model = PadWorks.Build(work, earth.Terrain!.Sites.Single(s => s.Name == work.Site), Path.Combine(data, "models", "polyhaven"));
            var path = Path.Combine(data, "models", work.Model);

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            GltfModelWriter.WriteGlb(model, path, "FullThrust.ModelGen");
            Console.WriteLine($"{work.Model}: {model.TriangleCount} triangles, bounds {model.BoundsMin} .. {model.BoundsMax}");

        }

        if (!File.Exists(Path.Combine(data, "terrain", earth.Terrain!.Relief + ".relief"))) {

            Console.WriteLine("The ground is not there yet; tools/fetch-terrain.sh draws what stands on it when it is done.");

            return;

        }

        earth.Terrain.Paving = "";

        var terrain = TerrainFactory.Default.Create(earth.Terrain, earth.Radius);
        var laid = new TerrainPaving.Region[plan.Regions.Count];

        Directory.CreateDirectory(Path.Combine(data, "models", "site", "grounds"));

        for (var i = 0; i < laid.Length; i++) {

            laid[i] = Region(plan.Regions[i], repository, terrain, earth);

        }

        TerrainPaving.Save(Path.Combine(data, "terrain", "earth.paving"), laid);

    }

    private static TerrainPaving.Region Region(GroundRegion region, string repository, ITerrain terrain, CelestialBodyData earth) {

        var plane = new MapPlane(region.LatitudeDeg, region.LongitudeDeg, earth.Radius);
        var facility = new FacilityMesh(plane, repository);
        var shapes = new List<TerrainPaving.Shape>();
        var (south, west, north, east) = (region.Bounds[0], region.Bounds[1], region.Bounds[2], region.Bounds[3]);
        var (low, high) = (plane.Place(north, west), plane.Place(south, east));

        var clearings = region.Clearings.Select(c => (Middle: At(c.Site, new float2((float)c.At[0], (float)c.At[1])), c.Buildings, c.Roads)).ToArray();
        var features = region.Map.Length > 0 ? MapReader.Read(Path.Combine(repository, "external", "osm", region.Map + ".json"), plane).Where(f => !region.Skip.Contains(f.Id)).ToArray() : [];
        var count = 0;

        foreach (var feature in features) {

            var middle = Middle(feature);

            if (feature["highway"].Length == 0 && feature["railway"].Length == 0 && (middle.X < low.X || middle.Y < low.Y || middle.X > high.X || middle.Y > high.Y)) {

                continue;

            }

            var house = feature["building"].Length > 0 || feature["building:part"].Length > 0 || feature["man_made"].Length > 0;

            if (!house) {

                if (PavingReader.Read(feature, region.Lawns, Near(feature)) is { } shape) {

                    shapes.AddRange(shape.Kind == PavingKind.Lawn ? [shape] : Outside(shape, clearings.Select(c => (c.Middle, (float)c.Roads))));

                }

                continue;

            }

            if (clearings.Any(c => (c.Middle - middle).Length() < c.Buildings)) {

                continue;

            }

            if (Stand(feature, region, facility, Ground(terrain, plane, feature, middle))) {

                count++;

                if (feature.Closed) {

                    shapes.Add(PavingReader.Area(feature, PavingKind.Building));

                }

            }

        }

        if (region.Streets is not null) {

            facility.Streets([.. features.Where(f => f["highway"] == "secondary" || Near(f))], p => terrain.Height(plane.Direction(p)));

        }

        var lawns = shapes.Where(s => s.Kind == PavingKind.Lawn).SelectMany(s => s.Rings).ToArray();

        foreach (var patch in region.Patches) {

            shapes.Add(Patch(patch));

        }

        if (region.AssemblyBuilding is { } assembly) {

            Assembly(assembly);

        }

        if (count == 0) {

            return new TerrainPaving.Region(region.LatitudeDeg, region.LongitudeDeg, shapes);

        }

        var model = Cut(facility.Mesh.Build(region.Name), Tile);
        var path = Path.Combine(repository, "data", "models", "site", "grounds", region.Name + ".glb");

        GltfModelWriter.WriteGlb(model, path, "FullThrust.ModelGen");
        Console.WriteLine($"{region.Name}: {count} buildings, {model.TriangleCount} triangles, {model.Meshes.Length} pieces, {new FileInfo(path).Length / 1024} KiB, {shapes.Count} outlines");

        return new TerrainPaving.Region(region.LatitudeDeg, region.LongitudeDeg, shapes);

        // Whether all of it lies where streets are drawn in full.
        bool Near(MapFeature feature) {

            if (region.Streets is not { } streets) {

                return false;

            }

            var middle = At(streets.Site, new float2((float)streets.At[0], (float)streets.At[1]));

            return feature.Outline.All(p => (p - middle).Length() < streets.Radius);

        }

        // A place in a site's own axes, on the region's plane.
        float2 At(string name, float2 off) {

            var site = terrain.Sites.Single(s => s.Name == name);

            return plane.Place(double3.Normalize(site.Direction * earth.Radius + site.Frame * new double3(off.X, 0, off.Y)));

        }

        TerrainPaving.Shape Patch(GroundPatch patch) {

            var kind = Enum.Parse<PavingKind>(patch.Kind, true);
            var points = patch.Points.Select(p => At(patch.Site, new float2((float)p[0], (float)p[1]))).ToArray();

            if (patch.Width > 0) {

                return new(kind, (float)patch.Width / 2, [points]);

            }

            return points.Length > 1 ? new(kind, 0, [points, .. patch.Lawns ? lawns.Where(l => l.All(p => FacilityMesh.Inside(points, p))) : []]) : new(kind, 0, [[.. Enumerable.Range(0, 64).Select(i => points[0] + new float2(MathF.Cos(i * MathF.Tau / 64), MathF.Sin(i * MathF.Tau / 64)) * (float)patch.Radius)]]);

        }

        // The Vehicle Assembly Building, which has a model of its own; turned as it stands on the map.
        void Assembly(GroundAssembly assembly) {

            var scene = new MuScene(Path.Combine(repository, "external", "vab", "VAB1.mu"));
            var builder = new MuModelBuilder(4096);
            var foot = plane.Point(plane.Place(assembly.LatitudeDeg, assembly.LongitudeDeg), terrain.Height(TerrainSites.Direction(assembly.LatitudeDeg * Math.PI / 180, assembly.LongitudeDeg * Math.PI / 180)));

            builder.Add(scene, scene.File.Root, MuModelBuilder.MirrorZ, n => n.Name == "interior");
            facility.Mesh.Append(builder.Build("vehicle-assembly-building"), float4x4.CreateRotationY((float)(assembly.YawDeg * Math.PI / 180)) * float4x4.CreateTranslation(foot));

        }

    }

    // Where a building's foot is: the lowest of its corners for a large one, so nothing floats.
    private static double Ground(ITerrain terrain, MapPlane plane, MapFeature feature, float2 middle) {

        var height = terrain.Height(plane.Direction(middle));

        if (!feature.Closed) {

            return height;

        }

        var corners = feature.Outline.Average(p => terrain.Height(plane.Direction(p)));

        return (height + corners) / 2;

    }

    private static float2 Middle(MapFeature feature) => feature.Closed ? (feature.Outline.Aggregate(float2.Min) + feature.Outline.Aggregate(float2.Max)) / 2 : feature.Outline[feature.Outline.Length / 2];

    private static bool Stand(MapFeature feature, GroundRegion region, FacilityMesh facility, double ground) {

        var known = region.Buildings.GetValueOrDefault(feature.Id.ToString());
        var building = feature["building"];
        var made = feature["man_made"];
        var middle = Middle(feature);
        var height = (float?)known?.Height ?? feature.Number("height") ?? (feature.Number("building:levels") is { } levels && levels > 0 ? levels * 3.6f : null);

        if (feature["location"] is "underground" or "underwater" || height is <= 0.5f) {

            return false;

        }

        if (known?.Style == "Hopper") {

            facility.Hopper(middle, ground);

            return true;

        }

        switch (made) {

            case "storage_tank" or "silo":

                facility.Tank(feature, ground, height, known?.Style == "Sphere" || known is null && height is null && feature.Closed && Radius(feature) > Sphere);

                return true;

            case "water_tower":

                facility.WaterTower(middle, ground, height ?? 38, feature.Closed ? Math.Clamp(Radius(feature), 5, 9) : 7);

                return true;

            case "lighthouse":

                facility.Lighthouse(middle, ground);

                return true;

            case "tower" or "mast" or "chimney" when !feature.Closed || Radius(feature) < 6 || known?.Style == "Mast":

                var lamp = feature["tower:type"] == "lighting";

                facility.Mast(middle, ground, height ?? (lamp ? 16 : made == "mast" ? 18 : 42), lamp, height > 60);

                return true;

        }

        if (building is "" or "no" or "bridge" || !feature.Closed || feature["building:part"].Length > 0) {

            return false;

        }

        if (building == "storage_tank" || Tanks.Any(t => feature["name"].Contains(t, StringComparison.OrdinalIgnoreCase))) {

            facility.Tank(feature, ground, height, known?.Style == "Sphere" || known is null && height is null && Radius(feature) > Sphere);

            return true;

        }

        var random = new Random((int)(feature.Id % int.MaxValue));
        var area = MathF.Abs(FacilityMesh.Area(PavingReader.Open(feature.Outline)));
        var (box, _) = FacilityMesh.Box(FacilityMesh.Turned(PavingReader.Open(feature.Outline)));
        var narrow = box.Length == 4 ? MathF.Min((box[1] - box[0]).Length(), (box[2] - box[1]).Length()) : 5;
        var name = feature["name"];

        float3 Pick(float3[] colors) => colors[random.Next(colors.Length)];

        var (style, tall) = building switch {

            "roof" or "carport" => (new BuildingStyle(WallStyle.Open, RoofStyle.Flat, false, 3.6f, Pick(Metals)), 4.6f),
            "house" or "detached" or "residential" or "bungalow" or "semidetached_house" or "terrace" => (new BuildingStyle(WallStyle.Plaster, RoofStyle.House, false, 3, Pick(Plasters)), random.Next(5) == 0 ? 5.6f : 3),
            "static_caravan" => (new BuildingStyle(WallStyle.Metal, RoofStyle.House, false, 3, random.Next(3) == 0 ? new float3(0.05f, 0.052f, 0.055f) : Pick(Plasters)), 2.7f),
            "apartments" or "hotel" => (new BuildingStyle(WallStyle.Plaster, RoofStyle.Flat, true, 3.1f, Pick(Plasters)), region.Storeys * 3.1f),
            "bunker" => (new BuildingStyle(WallStyle.Concrete, RoofStyle.Flat, false, 3.6f, Concretes[0]), 4),
            "hangar" => Hall(),
            "industrial" or "warehouse" or "storage" => area > 700 && narrow > 18 ? Hall() : (new BuildingStyle(WallStyle.Metal, RoofStyle.Flat, false, 4, Pick(Metals)), 6.5f),
            "service" or "shed" or "garage" or "garages" or "toilets" or "hut" => (new BuildingStyle(random.Next(2) == 0 ? WallStyle.Concrete : WallStyle.Metal, RoofStyle.Flat, false, 3, Pick(Concretes)), 3.1f),
            "office" or "commercial" or "public" or "government" or "school" or "hospital" => Offices(),
            _ => Unknown(),

        };

        if (known?.Style is { } look) {

            style = style with { Wall = Enum.Parse<WallStyle>(look, true) };

        }

        if (known?.Roof is { } roof) {

            style = style with { Roof = Enum.Parse<RoofStyle>(roof, true) };

        }

        if (known?.Color is [var red, var green, var blue]) {

            style = style with { Color = new float3((float)red, (float)green, (float)blue) };

        }

        if (known?.Set is { } set) {

            style = style with { Set = set };

        }

        if (known?.Windows is { } windows) {

            style = style with { Windows = windows };

        }

        facility.Building(feature.Id, PavingReader.Open(feature.Outline), ground, height ?? tall, style, (float?)known?.From ?? feature.Number("min_height") ?? 0, known);

        return true;

        (BuildingStyle, float) Hall() => (new(WallStyle.Metal, narrow < 60 ? RoofStyle.Gable : RoofStyle.Flat, false, 4, Pick(Metals)), Math.Clamp(5 + narrow * 0.32f, 7, 27));

        (BuildingStyle, float) Offices() => (new(random.Next(3) == 0 ? WallStyle.Concrete : WallStyle.Plaster, RoofStyle.Flat, true, 3.7f, random.Next(3) == 0 ? Pick(Concretes) : Pick(Plasters)), (area > Large ? 2 + random.Next(2) : 1 + random.Next(2)) * 3.7f);

        (BuildingStyle, float) Unknown() {

            if (area < 45 || narrow < 4) {

                return (new(random.Next(3) == 0 ? WallStyle.Metal : WallStyle.Concrete, RoofStyle.Flat, false, 3, random.Next(2) == 0 ? Pick(Concretes) : Metals[1]), 2.9f);

            }

            if (region.Homes && area < 420) {

                return (new(WallStyle.Plaster, RoofStyle.House, false, 3, Pick(Plasters)), 3);

            }

            if (area > 380 && Works.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase))) {

                return Hall();

            }

            if (area > 380 && !Works.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase)) && random.Next(100) < (name.Length > 0 ? 100 : region.Offices / 2)) {

                return Offices();

            }

            return area > 900 && narrow > 20 ? Hall() : (new(random.Next(3) == 0 ? WallStyle.Concrete : WallStyle.Metal, random.Next(3) == 0 ? RoofStyle.Gable : RoofStyle.Flat, false, 4, Pick(Metals)), area > 380 ? 6.2f : 4.3f);

        }

    }

    private static float Radius(MapFeature feature) {

        var size = feature.Outline.Aggregate(float2.Max) - feature.Outline.Aggregate(float2.Min);

        return MathF.Min(size.X, size.Y) / 2;

    }

    // What of a road runs outside every one of these circles; areas go whole once their middle is inside one.
    private static IEnumerable<TerrainPaving.Shape> Outside(TerrainPaving.Shape shape, IEnumerable<(float2 Middle, float Radius)> circles) {

        var near = circles.Where(c => c.Radius > 0).ToArray();
        var line = shape.Rings[0];

        if (shape.HalfWidth <= 0) {

            var middle = (line.Aggregate(float2.Min) + line.Aggregate(float2.Max)) / 2;

            return near.Any(c => (c.Middle - middle).Length() < c.Radius) ? [] : [shape];

        }

        if (!near.Any(c => line.Zip(line.Skip(1)).Any(e => Gap(c.Middle, e.First, e.Second) < c.Radius))) {

            return [shape];

        }

        var made = new List<TerrainPaving.Shape>();
        var run = new List<float2>();

        for (var i = 0; i + 1 < line.Length; i++) {

            var steps = Math.Max((int)((line[i + 1] - line[i]).Length() / 3), 1);

            for (var s = 0; s <= steps; s++) {

                var p = float2.Lerp(line[i], line[i + 1], (float)s / steps);

                if (near.Any(c => (c.Middle - p).Length() < c.Radius)) {

                    End();

                } else if (s == 0 || s == steps || run.Count == 0) {

                    run.Add(p);

                }

            }

        }

        End();

        return made;

        void End() {

            if (run.Count > 1) {

                made.Add(shape with { Rings = [[.. run]] });

            }

            run.Clear();

        }

    }

    private static float Gap(float2 p, float2 a, float2 b) {

        var along = b - a;

        return (p - a - along * Math.Clamp(float2.Dot(p - a, along) / MathF.Max(float2.Dot(along, along), 1e-9f), 0, 1)).Length();

    }

    // Sorts a model's triangles into square pieces, each drawn by itself.
    private static ModelData Cut(ModelData model, float size) {

        var pieces = new SortedDictionary<(int, int), SortedDictionary<int, List<uint>>>();

        foreach (var instance in model.Instances) {

            var mesh = model.Meshes[instance.Mesh];

            // What was put in whole has a transform, which its vertices take on here.
            if (instance.Transform != float4x4.Identity) {

                var first = model.Primitives[mesh.FirstPrimitive].FirstIndex;
                var last = model.Primitives[mesh.FirstPrimitive + mesh.PrimitiveCount - 1];

                foreach (var index in model.Indices[first..(last.FirstIndex + last.IndexCount)].Distinct()) {

                    ref var vertex = ref model.Vertices[index];
                    var tangent = float3.TransformNormal(new float3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z), instance.Transform);

                    vertex.Position = float3.Transform(vertex.Position, instance.Transform);
                    vertex.Normal = float3.TransformNormal(vertex.Normal, instance.Transform);
                    vertex.Tangent = new float4(tangent, vertex.Tangent.W);

                }

            }

            for (var p = mesh.FirstPrimitive; p < mesh.FirstPrimitive + mesh.PrimitiveCount; p++) {

                var primitive = model.Primitives[p];

                for (var i = primitive.FirstIndex; i < primitive.FirstIndex + primitive.IndexCount; i += 3) {

                    var at = model.Vertices[model.Indices[i]].Position;
                    var key = ((int)MathF.Floor(at.X / size), (int)MathF.Floor(at.Z / size));

                    if (!pieces.TryGetValue(key, out var piece)) {

                        pieces[key] = piece = [];

                    }

                    if (!piece.TryGetValue(primitive.Material, out var list)) {

                        piece[primitive.Material] = list = [];

                    }

                    list.AddRange([model.Indices[i], model.Indices[i + 1], model.Indices[i + 2]]);

                }

            }

        }

        var indices = new List<uint>();
        var primitives = new List<PrimitiveData>();
        var meshes = new List<MeshRange>();

        foreach (var ((x, z), piece) in pieces) {

            meshes.Add(new MeshRange(primitives.Count, piece.Count, $"{model.Name}-{x}-{z}"));

            foreach (var (material, list) in piece) {

                primitives.Add(new PrimitiveData(indices.Count, list.Count, material));
                indices.AddRange(list);

            }

        }

        var cut = new ModelData {

            Name = model.Name,
            Vertices = model.Vertices,
            Indices = [.. indices],
            Primitives = [.. primitives],
            Meshes = [.. meshes],
            Instances = [.. meshes.Select((_, i) => new MeshInstance(i, float4x4.Identity))],
            Materials = model.Materials,
            Textures = model.Textures,

        };

        cut.ComputeBounds();

        return cut;

    }

}
