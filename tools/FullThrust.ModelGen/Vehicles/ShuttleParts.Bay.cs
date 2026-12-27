using System.Numerics;
using FullThrust.Assets;
using FullThrust.ModelGen.Ksp;

namespace FullThrust.ModelGen.Vehicles;

// What stands in the payload bay: the robot arm by HabTech, the docking system and the antenna, and the orbital engines' bells.
public sealed partial class ShuttleParts {

    // The arm's joints as NASA gives them, lying along the port sill and leant in over the bay.
    public static readonly Vector3 RollOut = new(-0.311f, 23.724f, -2.451f);
    public static readonly Vector3 Shoulder = new(-1.1683f, 23.724f, -2.2705f);

    private const float UpperArm = 6.377f;
    private const float LowerArm = 7.060f;
    private const float WristPitch = 0.457f;
    private const float WristYaw = 0.706f;
    private const float Tip = 0.729f;

    // The way up from the sill to the shoulder.
    private static readonly float Lean = MathF.Atan2(0.206f, 0.9785f);

    // Brings the arm's tube to 0.38 m.
    private const float Tube = 2.034f;
    private const float Wrist = 1.72f;

    // Halves of the kit's joint, its tube, its roll joint and its hand, along the arm.
    private const float JointIn = 0.18711f;
    private const float JointOut = 0.17506f;
    private const float Boom = 3.28889f;
    private const float Roll = 0.07678f;
    private const float Hand = 0.58755f;

    // The docking system's middle, and how far its tube, its ring and its tunnel are drawn out from the kit's.
    private const float DockAt = 24.5f;
    private const float DockSize = 1.7f;

    private MuScene Robot(string name) => new(Path.Combine(_kit, "htRobotics", "Parts", $"ht_C1_{name}.mu"));

    // Frames of an arm's piece: its length down the arm, up from it, or down the arm with its hinge upright.
    private static readonly Matrix4x4 Down = Basis(Vector3.UnitZ, -Vector3.UnitY, -Vector3.UnitX);
    private static readonly Matrix4x4 Up = Basis(Vector3.UnitZ, -Vector3.UnitX, Vector3.UnitY);
    private static readonly Matrix4x4 Side = Basis(-Vector3.UnitX, -Vector3.UnitY, -Vector3.UnitZ);

    private static Matrix4x4 Basis(Vector3 x, Vector3 y, Vector3 z) => new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);

    public IEnumerable<(string Name, Vector3 Pivot, ModelData Model)> Arm() {

        var (boom, joint, rotator, hand) = (Robot("boom"), Robot("pitchJoint"), Robot("rotator"), Robot("LEE"));
        var outer = joint.Find("armPitchJoint_top");
        var lean = Matrix4x4.CreateRotationY(Lean);

        ModelData Piece(string name, Action<MuModelBuilder> add) => Moved(Model(name, add), lean);

        // A part from `from` to `to` along its frame, `low` being its lower end in the kit's.
        static Matrix4x4 Span(float low, float length, float from, float to, float wide, Matrix4x4 frame) => Matrix4x4.CreateTranslation(0, -low, 0) * Matrix4x4.CreateScale(wide, (to - from) / length, wide) * Matrix4x4.CreateTranslation(0, from, 0) * frame;

        void Outer(MuModelBuilder b, float wide, float reach, Matrix4x4 frame) => b.Add(joint, outer, Matrix4x4.CreateScale(wide, reach / JointOut, wide) * frame);

        void Inner(MuModelBuilder b, float wide, float reach, float at, Matrix4x4 frame) => b.Add(joint, joint.File.Root, Matrix4x4.CreateScale(wide, reach / JointIn, wide) * Matrix4x4.CreateTranslation(0, at, 0) * frame, n => n == outer);

        void Pole(MuModelBuilder b, float from, float to, float wide) => b.Add(boom, boom.File.Root, Span(-Boom / 2, Boom, from, to, wide, Down));

        const float Half = 0.37f;

        var stand = Vector3.Distance(RollOut, Shoulder) - Half;

        yield return ("arm-pedestal", RollOut, Piece("arm-pedestal", b => {

            b.Add(boom, boom.File.Root, Span(-Boom / 2, Boom, -0.12f, stand - 0.14f, 1.5f, Up));
            b.Add(rotator, rotator.File.Root, Span(-0.0559f, Roll, stand - 0.15f, stand, Tube, Up));

        }));

        yield return ("arm-shoulder", Shoulder, Piece("arm-shoulder", b => Inner(b, Tube, Half, 0, Up)));

        foreach (var (name, pivot, length) in new[] { ("arm-upper", Shoulder, UpperArm), ("arm-lower", Shoulder - Vector3.UnitY * UpperArm, LowerArm) }) {

            yield return (name, pivot, Piece(name, b => {

                Outer(b, Tube, Half, Down);
                Pole(b, Half, length - Half, Tube);
                Inner(b, Tube, Half, length, Down);

            }));

        }

        var wrist = Shoulder - Vector3.UnitY * (UpperArm + LowerArm);

        yield return ("arm-wrist", wrist, Piece("arm-wrist", b => {

            Outer(b, Wrist, WristPitch / 2, Down);
            Inner(b, Wrist, WristPitch / 2, WristPitch, Side);

        }));

        yield return ("arm-wrist-yaw", wrist - Vector3.UnitY * WristPitch, Piece("arm-wrist-yaw", b => {

            Outer(b, Wrist, WristPitch / 2, Side);
            Pole(b, WristPitch / 2, WristYaw - 0.13f, Wrist);
            b.Add(rotator, rotator.File.Root, Span(-0.0559f, Roll, WristYaw - 0.13f, WristYaw, Wrist, Down));

        }));

        yield return ("arm-hand", wrist - Vector3.UnitY * (WristPitch + WristYaw), Piece("arm-hand", b => b.Add(hand, hand.File.Root, Span(-0.27076f, Hand, 0, Tip, 1.9f, Down))));

    }

    // The external airlock with the Russian docking ring on it, in the orbiter's own frame.
    public ModelData Dock() {

        // Places in the kit against the orbiter's: the tube is drawn out below its flange to bring the ring over the sill, and the tunnel to reach the cabin.
        const float Sill = 0.42f;
        const float Lift = 0.42f;

        var dock = Orbiter("OV_ODS");
        var ring = Shared("APAS/B10_APASv2");
        var frame = Frame(new Vector3(DockSize), new Vector3(Sill, DockAt, 0));
        var over = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(new Quaternion(0.7071f, 0, 0, -0.7071f))) * Matrix4x4.CreateTranslation(0, 19.00227f - 19.0813f, -3.34449f + 2.22632f) * frame;

        var airlock = Model("airlock", b => {

            b.Add(dock, dock.Find("OV_ODS"), frame);
            b.Add(ring, ring.File.Root, over);

        });

        for (var i = 0; i < airlock.Vertices.Length; i++) {

            ref var v = ref airlock.Vertices[i];

            if (v.Position.X < Sill - 0.85f * DockSize) {

                v.Position.X -= Lift;

            }

            if (v.Position.Y > DockAt + 1.0f) {

                v.Position.Y = DockAt + 1.0f + (v.Position.Y - DockAt - 1.0f) * 2.6f;

            }

        }

        Decimator.Reduce(airlock, 17_000);

        return airlock;

    }

    // The Ku-band antenna on its arm over the starboard sill, each joint a piece of its own.
    public void Antenna(PartWriter parts) {

        var antenna = Orbiter("OV_kuBand");
        var carrier = antenna.Find("OV_kuBand");

        // The craft hangs it on its sill block, next to the doors' forward end.
        var place = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(new Quaternion(-0.7071f, 0, 0, 0.7071f))) * Matrix4x4.CreateTranslation(1.27997f, 0, -2.76623f + 2.46178f) * Frame(new Vector3(1.786f), new Vector3(ShuttleScan.Sill + KitSill * Deep, 25.4f, 0));

        parts.Rig("kits/shuttle/ku-antenna", antenna, carrier, "OV_kuBandDeploy", antenna.File.Root, place, 512);
        parts.Write("kits/shuttle/ku-antenna-mount", 512, b => b.Add(antenna, antenna.File.Root, place, n => n.Name.StartsWith("KUarm", StringComparison.Ordinal)));

    }

    // The bell of an orbital engine, drawn from Orion's own spare to the length and width the scan shows.
    public ModelData OrbitalEngine() {

        const float Wide = 1.62f * 1.04f;
        const float Long = 1.62f * 1.13f;

        var engine = new MuScene(Path.Combine(external, "artemis", "Benjee10_Orion_v1.4.0", "GameData", "Benjee10_sharedAssets", "Parts", "Engines", "AJ10_v2.mu"));
        var gimbal = PartWriter.Height(engine, "gimbal");

        return Model("oms", b => b.Add(engine, engine.File.Root, Matrix4x4.CreateTranslation(0, -gimbal, 0) * Matrix4x4.CreateScale(Wide, Long, Wide) * MuModelBuilder.MirrorZ, n => n.Name is "AJ10_shield" or "1875attach" or "25attach" or "sts-mount"));

    }

    private static ModelData Moved(ModelData model, Matrix4x4 move) => Shuttle.Moved(model, move);

}
