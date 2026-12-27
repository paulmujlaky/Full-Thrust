using System.Globalization;
using System.Numerics;
using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen.Vehicles;

// The Space Shuttle: Discovery as the Smithsonian scanned it for all that shows, and Benjee10's kits for what the scan could not reach and for the tank and boosters.
public sealed class Shuttle {

    private const string Folder = "kits/shuttle";

    public static void Build(string external, string modelsRoot) {

        var parts = new PartWriter(Environment.GetEnvironmentVariable("SHUTTLE_OUT") ?? modelsRoot, _ => false);
        var scale = int.Parse(Environment.GetEnvironmentVariable("SHUTTLE_DRAFT") ?? "1", CultureInfo.InvariantCulture);
        var only = Environment.GetEnvironmentVariable("SHUTTLE_ONLY") ?? "";

        void Save(string name, ModelData model) => parts.Save($"{Folder}/{name}", ShuttleParts.Slim(model));

        if ("stack".Contains(only)) {

            new ShuttleStack(external, parts, scale).Build();

        }

        if ("chutes".Contains(only)) {

            ShuttleChutes.Build(modelsRoot, Save);

        }

        if (only is "stack" or "chutes") {

            return;

        }

        var scan = new ShuttleScan(Path.Combine(external, "discovery-scan"));
        var kit = new ShuttleParts(external, scan, 1024 / scale);

        var liveries = new[] { "columbia", "discovery", "atlantis" }.ToDictionary(s => s, s => new ShuttleLivery(s, kit.Decals, scan.Baker));

        ModelData? Bake(string name, Shell shell, Matrix4x4 rest, Vector3 pivot, int faces, int texture, ShuttleLivery livery, Func<Vector3, float>? density = null, bool skin = false) {

            if (!name.Contains(only)) {

                return null;

            }

            shell.Thin(faces);

            return Moved(scan.Baker.Bake(name, shell, texture / scale, livery.Paint, density, skin), rest * Matrix4x4.CreateTranslation(-pivot));

        }

        if ("payload-bay".Contains(only)) {

            Save("payload-bay", kit.Bay());
            Save("docking-system", kit.Dock());
            Save("oms", kit.OrbitalEngine());

            foreach (var (name, pivot, model) in kit.Arm()) {

                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {name}: pivot {pivot:F3}, axis <0, 1, 0>"));
                Save(name, model);

            }

            kit.Antenna(parts);

        }

        var hulls = liveries.Keys.ToDictionary(s => s, s => scan.HullOf(s == "atlantis"));

        foreach (var part in scan.Parts) {

            if (part.Name.StartsWith("bay-door", StringComparison.Ordinal)) {

                var radiators = Moved(kit.Radiators(part.Pivot.Z < 0 ? -1 : 1), Matrix4x4.CreateTranslation(-part.Pivot));

                foreach (var (ship, livery) in liveries) {

                    if (Bake($"{part.Name}-{ship}", part.Shell, part.Rest, part.Pivot, part.Faces, part.Texture, livery) is { } door) {

                        Save($"{part.Name}-{ship}", ShuttleParts.Join(part.Name, door, radiators));

                    }

                }

                continue;

            }

            // The rest looks alike on all three, as good as new on none.
            if (Bake(part.Name, part.Shell, part.Rest, part.Pivot, part.Faces, part.Texture, liveries[part.Name == "chute-door" ? "atlantis" : "discovery"]) is { } model) {

                if (part.Seat is { } seat) {

                    for (var i = 0; i < model.Vertices.Length; i++) {

                        ref var v = ref model.Vertices[i];
                        var p = seat(new Vector3(v.Position.X, v.Position.Y, v.Position.Z) + part.Pivot) - part.Pivot;

                        v.Position = new float3(p.X, p.Y, p.Z);

                    }

                }

                if (part.Skin is { } skin) {

                    model = ShuttleParts.Join(part.Name, Bake(part.Name, skin, Matrix4x4.Identity, part.Pivot, part.Faces, part.Texture, liveries["discovery"], null, true)!, model);

                }

                Save(part.Name, model);

            }

        }

        foreach (var (ship, hull) in hulls) {

            // The cockpit is looked at from closest.
            if (Bake($"hull-{ship}", hull, Matrix4x4.Identity, Vector3.Zero, 80_000, 4096, liveries[ship], p => p.Y > 26 ? 1.4f : p.X > 2.2f && p.Y < 26 ? 0.75f : 1, true) is { } model) {

                Save($"hull-{ship}", model);

            }

        }

    }

    public static ModelData Moved(ModelData model, Matrix4x4 move) {

        for (var i = 0; i < model.Vertices.Length; i++) {

            ref var v = ref model.Vertices[i];
            var p = Vector3.Transform(new Vector3(v.Position.X, v.Position.Y, v.Position.Z), move);
            var n = Vector3.TransformNormal(new Vector3(v.Normal.X, v.Normal.Y, v.Normal.Z), move);
            var t = Vector3.TransformNormal(new Vector3(v.Tangent.X, v.Tangent.Y, v.Tangent.Z), move);

            v.Position = new float3(p.X, p.Y, p.Z);
            v.Normal = new float3(n.X, n.Y, n.Z);
            v.Tangent = new float4(t.X, t.Y, t.Z, v.Tangent.W);

        }

        return model;

    }

}
