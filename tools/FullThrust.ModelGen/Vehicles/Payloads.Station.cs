using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen.Vehicles;

// The space station as Atlantis left it in July 2011, from the model NASA's Integrated Graphics, Operations and Analysis Laboratory keeps of today's.
// It is drawn mirrored, in tens of metres, with -x ahead and +y up. Here +Y is ahead, +X towards the Earth and +Z to starboard, from the face of the Shuttle's docking port.
public sealed partial class Payloads {

    private const float StationScale = 10;

    // Where today's adapter for commercial craft sits on the port.
    private static readonly float3 DockingFace = new(-1.571f, -0.565f, 0);

    // The joints the outer trusses turn on lie on this axis, at either of these.
    private const float AlphaJoint = 1.807f;

    // Brought up or changed after July 2011.
    private static readonly string[] Later = [
        "BEAM", "Bishop_Airlock", "MLM", "Russian_RSNode_DockingModule", "IDA2", "IDA3", "ColKa", "Columbus_BARTOLOMEO", "Payload_ASIM", "Payload_STP_H7",
        "Payload_AWE", "Payload_EMIT", "Payload_MISSE_FF", "Payload_NICER", "Payload_TSIS", "Payload_MUSES", "SAGE_NVP", "Payload_FHRC_001", "Payload_CTC2", "Payload_UTA_001",
        "JEM_EF_CALET", "JEM_EF_ECOSTRESS", "JEM_EF_EFU_Adapter2_iSEEP2", "JEM_EF_EFU_Adapter_iSEEP", "JEM_EF_GEDI", "JEM_EF_HISUI", "JEM_EF_NREP", "JEM_EF_OCO3", "STP-H8_Body", "STP-H9",
        "SM_Details_Ikarus", "SM_Details_RS35_Workstation", "SM_Details_AFAR_Antenna", "Node2_Details_EHDC_5", "FGB_Details_Strella_Crane",
    ];

    // Its two cranes stood on Pirs until 2012.
    private const string Crane = "MRM2_Details_StrelaCrane";

    private static float4x4 ToStation => Moved(-DockingFace.X, -DockingFace.Y, -DockingFace.Z) * float4x4.CreateRotationZ(MathF.PI / 2) * float4x4.CreateScale(new float3(StationScale, -StationScale, StationScale));

    private static bool Within(string path, string node) => path.Contains($"/{node}/", StringComparison.Ordinal) || path.EndsWith($"/{node}", StringComparison.Ordinal);

    private static bool Current(string path) => !Array.Exists(Later, n => Within(path, n) || path.Contains($"/{n}_Details", StringComparison.Ordinal)) && !path.Contains("IROSA", StringComparison.OrdinalIgnoreCase);

    // Harmony's upper port, Tranquility's end and Unity's underside, in the source's frame.
    private static readonly float3 HarmonyTop = new(-1.114f, -0.289f, 0);
    private static readonly float3 TranquilityEnd = new(0.452f, -0.493f, -0.879f);
    private static readonly float3 Unity = new(0.452f, -0.493f, 0);
    private static readonly float3 Tranquility = new(0.452f, -0.493f, -0.675f);

    // The middle of Zvezda's forward ball, between Poisk above and Pirs below.
    private const float Ball = -0.421f;

    private void Station() {

        var scene = new Scene(Path.Combine(_nasa, "iss.glb"));

        Whiten(scene);

        var place = ToStation;

        // Pressurised Mating Adapter 3 was on Tranquility's end until 2017, and Leonardo under Unity until 2015.
        var adapter = Moved(-HarmonyTop.X, -HarmonyTop.Y, -HarmonyTop.Z) * float4x4.CreateRotationX(-MathF.PI / 2) * Moved(TranquilityEnd.X, TranquilityEnd.Y, TranquilityEnd.Z) * place;
        var leonardo = Moved(-Tranquility.X, -Tranquility.Y, -Tranquility.Z) * float4x4.CreateRotationZ(MathF.PI / 2) * Moved(Unity.X, Unity.Y, Unity.Z) * place;
        var pirs = Moved(0, -Ball, 0) * float4x4.CreateRotationX(MathF.PI) * Moved(0, Ball, 0) * place;

        float4x4? Inner(string path) {

            if (!Current(path) || path.Contains("ALPHA_ROT") || path.Contains("GAMMA_ROT") || Within(path, Crane)) {

                return null;

            }

            return Within(path, "PMA3") ? adapter : Within(path, "PMM") ? leonardo : place;

        }

        static bool Cabin(string path) => !path.Contains("Truss_") && !path.Contains("ELC_") && !path.Contains("ESP") && !path.Contains("/MT") && !path.Contains("/AMS");

        var port = Gather(scene, p => Within(p, "PMA2") ? Inner(p) : null);
        var cabins = Join(Gather(scene, p => Cabin(p) && !Within(p, "PMA2") ? Inner(p) : null), Gather(scene, p => Within(p, "MRM2") ? pirs : null));
        var truss = Gather(scene, p => Cabin(p) ? null : Inner(p));

        Console.WriteLine($"  as drawn: port {port.TriangleCount}, cabins {cabins.TriangleCount}, truss {truss.TriangleCount}");

        // The port is what a pilot has before their eyes for hours.
        Thin(port, 6_000, 0.02f, 0.001f, 0.002f);
        Thin(cabins, 90_000, 0.08f);
        Thin(truss, 70_000, 0.10f);

        var station = Join(port, cabins, truss);
        var whole = new List<ModelData> { station };

        Finish("kits/iss/station", station);

        foreach (var (name, node, side) in new[] { ("port", "PORT_ALPHA_ROT", -1), ("starboard", "STBD_ALPHA_ROT", 1) }) {

            var joint = At(0, 0, side * AlphaJoint);
            var outer = Gather(scene, p => Within(p, node) && !p.Contains("BETA_ROT") && Current(p) ? place * Inverse(joint) : null);

            Thin(outer, 26_000, 0.12f);
            whole.Add(Placed(outer, joint));
            Finish($"kits/iss/truss-{name}", outer);
            Place($"alpha joint, {name}", joint);

            var beam = At(RadiatorBeam, 0, side * RadiatorJoint);
            var radiator = Gather(scene, p => p.Contains($"{(side < 0 ? "PORT" : "STBD")}_TRRJ") ? place * Inverse(beam) : null);

            Thin(radiator, 5_000, 0.12f);
            whole.Add(Placed(radiator, beam));
            Finish($"kits/iss/radiator-{name}", radiator);
            Place($"radiator joint, {name}", beam);

        }

        // One wing serves all eight, turned about the axes that carry it from each place to the next.
        var wing = Gather(scene, p => p.Contains("BETA_ROT_3B") && Current(p) ? place * Inverse(At(-WingRoot, WingLevel, WingOuter)) : null);

        Thin(wing, 10_000, 0.1f, 0.003f, 0.01f);
        Finish("kits/iss/array-wing", wing);

        // Turned about its own length and about the station's, and with its cells, which look along its -Z, up.
        foreach (var (name, over, about, up) in new[] { ("1A", 0, 0, 90), ("3B", 0, 0, 90), ("3A", 0, 180, -90), ("1B", 0, 180, -90), ("4A", 180, 0, -90), ("2B", 180, 0, -90), ("2A", 180, 180, 90), ("4B", 180, 180, 90) }) {

            var root = At(scene, $"BETA_ROT_{name}");

            Place($"wing {name}", root);
            whole.Add(Placed(wing, float4x4.CreateRotationY(Radians(over + up)) * float4x4.CreateRotationZ(Radians(about)) * root));

        }

        var far = Join([.. whole]);

        Thin(far, 15_000, 1.2f, 0.04f, 0.2f);
        Finish("kits/iss/station-far", far, 256);

    }

    // Where the first piece under a joint has its own origin.
    private static float4x4 At(Scene scene, string joint) {

        var root = Array.FindIndex(scene.Paths, p => p.Contains(joint));

        return float4x4.CreateTranslation(float3.Transform(float3.Zero, scene.Model.Instances[root].Transform * ToStation));

    }

    // The radiators' beams, and the wings' roots, from the truss's middle.
    private const float RadiatorBeam = 0.075f;
    private const float RadiatorJoint = 1.492f;
    private const float WingRoot = 0.149f;
    private const float WingLevel = 0.067f;
    private const float WingOuter = 4.924f;

    // A point of the source's frame as a place in the station's.
    private static float4x4 At(float x, float y, float z) => float4x4.CreateTranslation(float3.Transform(new float3(x, y, z), ToStation));

    private static void Place(string what, float4x4 at) => Console.WriteLine($"  {what}: {float3.Transform(float3.Zero, at):F3}");

    private static float4x4 Inverse(float4x4 matrix) {

        float4x4.Invert(matrix, out var inverse);

        return inverse;

    }

    private void Finish(string name, ModelData model, int pictures = 1024) {

        Blanket(model, m => m.BaseColorTexture < 0, 1.5f);
        Save(name, Solid(model), pictures);

    }

    // The big radiators' panels are drawn with the solar cells' picture; on the station they are painted white.
    private static void Whiten(Scene scene) {

        const float Cells = 0.225f;

        var white = new float2(0.93f, 0.2f);

        for (var i = 0; i < scene.Paths.Length; i++) {

            if (!scene.Paths[i].EndsWith("1_Radiator", StringComparison.Ordinal)) {

                continue;

            }

            var mesh = scene.Model.Meshes[scene.Model.Instances[i].Mesh];

            for (var p = mesh.FirstPrimitive; p < mesh.FirstPrimitive + mesh.PrimitiveCount; p++) {

                var primitive = scene.Model.Primitives[p];

                foreach (var index in scene.Model.Indices.AsSpan(primitive.FirstIndex, primitive.IndexCount)) {

                    ref var uv = ref scene.Model.Vertices[index].Uv;

                    if (uv.X < Cells || MathF.Abs(uv.X - 0.804f) < 0.002f) {

                        uv = white;

                    }

                }

            }

        }

    }

}
