using System.Numerics;
using Brutal.Numerics;
using FullThrust.Assets;
using FullThrust.ModelGen.Ksp;

namespace FullThrust.ModelGen.Vehicles;

// Three that Shuttles let go. +Y runs forward along the bay, +Z out of it, X across it with the wings; y = 0 is each one's aft end.
// Wings are saved a panel at a time, lying in X and Y about their middle, so that the same panel serves folded and spread.
public sealed partial class Payloads {

    // The mod's stage is made to about five eighths.
    private const float StageScale = 1.57f;
    private const float StageFoot = 0.9458f;

    private const float RelayScale = 0.956f;
    private const float RelayFoot = 1.41f;

    // Each of a wing's three panels, by the 57 ft that the wings span and the hexagon they make round the body when folded.
    private const float RelayPanelWide = 1.75f;
    private const float RelayPanelTall = 3.8f;
    private const float RelayArm = 3.45f;

    // As large as the bay lets the model be.
    private const float GammaScale = 6;
    private const float GammaFoot = 0.5103f;
    private const float GammaMiddle = 0.08f;

    private const float ChandraFoot = 1.13f;

    private static readonly Coat Silver = new(new float4(0.82f, 0.82f, 0.84f, 1), 0.75f, 0.3f, true);
    private static readonly Coat Gold = new(new float4(0.74f, 0.36f, 0.08f, 1), 0.75f, 0.32f, true);
    private static readonly Coat White = new(new float4(0.8f, 0.8f, 0.78f, 1), 0, 0.6f, true);
    private static readonly Coat Cells = new(new float4(0.02f, 0.025f, 0.06f, 1), 0.2f, 0.25f, false);

    private readonly record struct Coat(float4 Color, float Metallic, float Roughness, bool Crinkled);

    // The sources' x along the bay, their y out of it and their z across it.
    private static readonly float4x4 Lengthwise = float4x4.CreateRotationZ(MathF.PI / 2) * float4x4.CreateRotationY(MathF.PI / 2);

    private TextureData? _crinkles;

    private void Satellites() {

        Stage();
        Relay();
        Gamma();
        Chandra();
        Folded();

    }

    // Each satellite alone and folded in one piece, for rockets that only carry it.
    private void Folded() {

        var relay = new List<(string, float4x4)> {

            ("tdrs-body", float4x4.Identity),
            ("tdrs-antenna", float4x4.CreateRotationZ(-MathF.PI / 2) * Moved(-1, 2.25f, 0)),
            ("tdrs-dish-stowed", Moved(0.3f, 2.45f, 0.6f)),
            ("tdrs-dish-stowed", Moved(0.3f, 2.45f, -0.6f)),

        };

        for (var side = 0; side < 6; side++) {

            var turn = Radians(30 + side * 60);
            var reach = RelayPanelWide * MathF.Sqrt(3) / 2;

            relay.Add(("tdrs-panel", float4x4.CreateRotationY(turn) * Moved(reach * MathF.Sin(turn), 2, reach * MathF.Cos(turn))));

        }

        var gamma = new List<(string, float4x4)> { ("gro-body", float4x4.Identity), ("gro-antenna", Moved(0, 0.962f, -1.68f)) };
        var chandra = new List<(string, float4x4)> {

            ("chandra-body", float4x4.Identity),
            ("chandra-door", Moved(0, 0.08f, -0.86f)),
            ("chandra-antenna", float4x4.CreateRotationX(MathF.PI / 2) * Moved(0, 2.28f, -1.64f)),
            ("chandra-antenna", float4x4.CreateRotationX(MathF.PI / 2) * float4x4.CreateRotationY(MathF.PI) * Moved(0, 2.28f, 1.64f)),

        };

        foreach (var side in new[] { 1, -1 }) {

            for (var k = 0; k < 4; k++) {

                gamma.Add(("gro-panel", float4x4.CreateRotationY(side * MathF.PI / 2) * Moved(side * (1.42f + 0.06f * k), 3.751f, -0.4f)));

            }

            for (var k = 0; k < 3; k++) {

                chandra.Add(("chandra-panel", float4x4.CreateRotationY(side * MathF.PI / 2) * Moved(side * (1.87f + 0.05f * k), 1.13f, 0)));

            }

        }

        foreach (var (name, pieces) in new[] { ("tdrs", relay), ("gro", gamma), ("chandra", chandra) }) {

            var made = pieces.Select(p => p.Item1).Distinct().ToDictionary(p => p, p => GltfModelLoader.Load(Path.Combine(_parts.Root, "kits", "satellites", p + ".glb")));

            Save($"kits/satellites/{name}-folded", Join([.. pieces.Select(p => Placed(made[p.Item1], p.Item2))]));

        }

    }

    private void Stage() {

        void Write(string name, params (string Part, float Height)[] parts) =>
            _parts.Write(name, 1024, b => {

                foreach (var (part, height) in parts) {

                    var scene = new MuScene(Path.Combine(_bluedog, $"bluedog_IUS_{part}.mu"));

                    // The skirts are for riding on a Titan, and the glow is the plume's.
                    b.Add(scene, scene.File.Root, Matrix4x4.CreateTranslation(0, height + StageFoot, 0) * Matrix4x4.CreateScale(StageScale) * MuModelBuilder.MirrorZ, n => n.Name is "fairing" or "innerGlow");

                }

            });

        Write("kits/satellites/ius-first", ("Orbus21", 0), ("Interstage", 1.336f));
        Write("kits/satellites/ius-second", ("Orbus6", 1.6374f), ("Avionics", 1.9935f));

    }

    // The first generation of Tracking and Data Relay Satellites.
    private void Relay() {

        var scene = new Scene(Path.Combine(_nasa, "tdrs-b.glb"));
        var drawn = Gather(scene, _ => Moved(0, RelayFoot, 0) * float4x4.CreateScale(RelayScale));

        static bool Dish(float3 low, float3 high) => high.Z > 1.63f;
        static bool OtherDish(float3 low, float3 high) => low.Z < -1.63f && low.X > -1;
        static bool Antenna(float3 low, float3 high) => high.X < -0.9f && low.Y > 2.1f && low.X > -3.5f;
        static bool Boom(float3 low, float3 high) => low.X > 2 && low.Y > 1.38f && low.Z < -0.6f && high.Z < -0.6f && high.Y > 1.42f;
        static bool Wing(float3 low, float3 high) => MathF.Max(high.X, -low.X) > 1.4f && high.Y < 1.5f && low.Y > 1.25f;

        var body = Pick(drawn, (l, h) => !Dish(l, h) && !OtherDish(l, h) && !Antenna(l, h) && !Boom(l, h) && !Wing(l, h) && MathF.Max(h.X, -l.X) < 2);

        Save("kits/satellites/tdrs-body", Dress(body, ("shiny_panel", Silver), ("foil_silver", Silver)));

        // Only the outermost panel has no cut-out for the arm.
        var panel = Pick(drawn, (l, h) => l.X > 7.45f && Wing(l, h));

        Save("kits/satellites/tdrs-panel", Placed(panel, Middle(panel) * float4x4.CreateRotationX(MathF.PI / 2) * Sized(panel, RelayPanelWide, RelayPanelTall)));

        var arm = Pick(drawn, (l, h) => l.X is > 1 and < 1.5f && h.X > 2 && Wing(l, h));

        Save("kits/satellites/tdrs-array-arm", Placed(arm, Moved(-1.1f, -Middling(arm).Y, 0) * float4x4.CreateScale(new float3((RelayArm - 1.1f) / 1.156f, 1, 1))));

        var hub = Moved(0, -(1.25f + RelayFoot) * RelayScale, -4 * RelayScale);

        Save("kits/satellites/tdrs-dish", Dress(Placed(Pick(drawn, Dish), hub), ("tex_02", Gold with { Crinkled = false })));
        Save("kits/satellites/tdrs-dish-stowed", Umbrella(Placed(Pick(drawn, (l, h) => Dish(l, h) && h.X - l.X > 4.8f && h.Y - l.Y > 0.7f), hub)));
        Save("kits/satellites/tdrs-antenna", Placed(Pick(drawn, Antenna), Moved(1.05f * RelayScale, -(0.95f + RelayFoot) * RelayScale, 0.555f * RelayScale)));
        Save("kits/satellites/tdrs-boom", Placed(Pick(drawn, Boom), Moved(-2.3f * RelayScale, -(0.1f + RelayFoot) * RelayScale, 0.79f * RelayScale)));

    }

    // A dish of mesh on ribs drawn together along its axis, as it is launched.
    private ModelData Umbrella(ModelData dish) {

        const int Ribs = 16;
        const float Hub = 0.14f;
        const float Slack = 0.36f;

        var reach = Extent(dish).High.X;

        // The lattice would only tangle: the mesh alone.
        var largest = dish.Primitives.Where(p => dish.Materials[p.Material].Name.StartsWith("tex_02", StringComparison.Ordinal)).ToArray();
        var mesh = Assemble([.. dish.Vertices], largest.Select(p => (p.Material, dish.Indices[p.FirstIndex..(p.FirstIndex + p.IndexCount)].ToList())), dish.Materials, dish.Textures);

        for (var i = 0; i < mesh.Vertices.Length; i++) {

            ref var at = ref mesh.Vertices[i].Position;

            var radius = MathF.Sqrt(at.X * at.X + at.Z * at.Z);
            var turn = MathF.Atan2(at.Z, at.X);
            var along = MathF.Min(radius / reach, 1);
            var gathered = Hub + Slack * MathF.Sin(MathF.PI * (0.1f + 0.82f * along)) * (0.62f + 0.38f * MathF.Abs(MathF.Cos(turn * Ribs / 2)));

            at = new float3(MathF.Cos(turn) * gathered * MathF.Min(1, along * 12), along * reach * 1.06f, MathF.Sin(turn) * gathered * MathF.Min(1, along * 12));

        }

        Thin(mesh, int.MaxValue, 0, 0.0005f);

        var dressed = Dress(mesh, ("tex_02", Gold));

        foreach (var material in dressed.Materials) {

            material.DoubleSided = true;

        }

        return dressed;

    }

    // The Compton Gamma Ray Observatory.
    private void Gamma() {

        var scene = new Scene(Path.Combine(_nasa, "gro.glb"));
        var drawn = Gather(scene, _ => Moved(GammaFoot, -GammaMiddle, 0) * Lengthwise * float4x4.CreateScale(GammaScale));

        // Everything outside the body's sides is the wings', and all that reaches far out of its back is the antenna's.
        static bool Wing(float3 low, float3 high) => MathF.Max(high.X, -low.X) > 2.2f || low.Y > 3.6f && high.Y < 4 && MathF.Max(high.X, -low.X) > 1.4f && high.Z < -1.15f;
        static bool Antenna(float3 low, float3 high) => low.Z < -1.9f && MathF.Max(high.X, -low.X) < 1.1f;

        ModelData Dressed(ModelData model) => Dress(model, ("SolarPanelFace", Cells), ("humpySilver", Silver), ("Dome", Silver with { Roughness = 0.16f, Crinkled = false }), ("BatseSensor", Silver), ("DetailSilver", Silver), ("DockingPoint", White with { Crinkled = false }), ("DetailBlack", Cells), ("GRO", White));

        Save("kits/satellites/gro-body", Dressed(Pick(drawn, (l, h) => !Wing(l, h) && !Antenna(l, h))));

        var panel = Pick(drawn, (l, h) => l.X > 8);
        var flat = Middle(panel) * float4x4.CreateRotationX(Radians(-31.05f));

        Save("kits/satellites/gro-panel", Dressed(Placed(panel, flat)));

        var arm = Pick(drawn, (l, h) => l.X > 1 && Wing(l, h) && (h.Z - l.Z < 0.3f || h.X < 4.1f));

        Save("kits/satellites/gro-array-arm", Dressed(Placed(arm, Moved(-0.2f * GammaScale, -(0.115f + GammaFoot) * GammaScale, (0.12f + GammaMiddle) * GammaScale) * float4x4.CreateRotationX(Radians(-31.05f)))));

        // It leaves the body's back edge aft and down; saved lying along the belly as launched.
        var mast = Placed(Pick(drawn, Antenna), Moved(0, -(GammaFoot - 0.35f) * GammaScale, (0.2f + GammaMiddle) * GammaScale) * float4x4.CreateRotationX(Radians(135)));

        for (var i = 0; i < mast.Vertices.Length; i++) {

            ref var at = ref mast.Vertices[i].Position;

            at = at with { Y = MathF.Max(at.Y, 0) };

        }

        Save("kits/satellites/gro-antenna", Dressed(mast));

    }

    private void Chandra() {

        var scene = new Scene(Path.Combine(_nasa, "chandra.glb"));
        var drawn = Gather(scene, p => p.EndsWith("_root", StringComparison.Ordinal) ? null : Moved(ChandraFoot, 0, 0) * Lengthwise);

        static bool Door(float3 low, float3 high) => low.Y < -1;
        static bool Wing(float3 low, float3 high) => MathF.Min(low.X, -high.X) < -2.2f && (low.X > 1.5f || high.X < -1.5f);
        static bool Whisker(float3 low, float3 high) => MathF.Max(high.Z, -low.Z) > 2.1f;

        ModelData Dressed(ModelData model) => Dress(model, ("foil_gold", Gold), ("foil_silver", Silver), ("shiny_panel", Cells));

        Save("kits/satellites/chandra-body", Dressed(Pick(drawn, (l, h) => !Door(l, h) && !Wing(l, h) && !Whisker(l, h))));

        // The sun shade, saved shut over the mirrors.
        Save("kits/satellites/chandra-door", Dressed(Placed(Pick(drawn, Door), Moved(0, -(ChandraFoot - 1.05f), 0.86f) * float4x4.CreateRotationX(Radians(-104.5f)))));

        var panel = Pick(drawn, (l, h) => l.X > 7.5f);

        Save("kits/satellites/chandra-panel", Dressed(Placed(panel, Middle(panel) * float4x4.CreateRotationX(Radians(39.9f)))));

        var arm = Pick(drawn, (l, h) => l.X > 1.5f && h.X is > 2.2f and < 3.16f);
        var whisker = Pick(drawn, (l, h) => Whisker(l, h) && h.Z < 0 && !Door(l, h));

        Save("kits/satellites/chandra-array-arm", Dressed(Placed(arm, Moved(-1.86f, -ChandraFoot, 0.257f) * float4x4.CreateRotationX(Radians(39.9f)))));

        // One of two low gain antennas on booms, standing out.
        Save("kits/satellites/chandra-antenna", Dressed(Placed(whisker, Moved(0, -2.28f, 1.64f))));

    }

    private static float3 Middling(ModelData model) => (Extent(model).Low + Extent(model).High) * 0.5f;

    private static float4x4 Middle(ModelData model) => Inverse(Moved(Middling(model).X, Middling(model).Y, Middling(model).Z));

    private static (float3 Low, float3 High) Extent(ModelData model) => model.Indices.Aggregate((new float3(1e9f), new float3(-1e9f)), (box, i) => (float3.Min(box.Item1, model.Vertices[i].Position), float3.Max(box.Item2, model.Vertices[i].Position)));

    // Brings what lies in X and Z to a width and a height in X and Y.
    private static float4x4 Sized(ModelData model, float wide, float tall) {

        var (low, high) = Extent(model);

        return float4x4.CreateScale(new float3(wide / (high.X - low.X), tall / (high.Z - low.Z), 1));

    }

    // New surfaces for the materials whose names hold one of these, the first that fits; crinkled ones get the foil from NASA's Hubble.
    private ModelData Dress(ModelData model, params (string Name, Coat Coat)[] coats) {

        if (_crinkles is null) {

            var hubble = GltfModelLoader.Load(Path.Combine(_nasa, "hubble-c.glb"));

            _crinkles = hubble.Textures[hubble.Materials.First(m => m.Name == "foil_silver").NormalTexture];

        }

        var foil = model.Textures.Length;

        var materials = model.Materials.Select(m => {

            foreach (var (name, coat) in coats) {

                if (m.Name.Contains(name, StringComparison.Ordinal)) {

                    return new MaterialData { Name = m.Name, BaseColor = coat.Color, Metallic = coat.Metallic, Roughness = coat.Roughness, NormalTexture = coat.Crinkled ? foil : -1, DoubleSided = m.DoubleSided };

                }

            }

            return m;

        }).ToArray();

        var dressed = new ModelData { Vertices = [.. model.Vertices], Indices = [.. model.Indices], Primitives = model.Primitives, Meshes = model.Meshes, Instances = model.Instances, Materials = materials, Textures = [.. model.Textures, _crinkles] };

        Blanket(dressed, m => m.NormalTexture == foil, 1.2f);

        return dressed;

    }

}
