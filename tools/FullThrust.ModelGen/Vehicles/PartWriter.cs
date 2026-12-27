using System.Globalization;
using System.Numerics;
using FullThrust.Assets;
using FullThrust.ModelGen.Ksp;

namespace FullThrust.ModelGen.Vehicles;

// Writes parts taken from KSP models, whole or taken apart into what a clip moves, and prints the numbers a kit names them by.
public sealed class PartWriter(string root, Func<MuObject, bool> hidden, Func<string, MaterialData?>? colors = null, Action<ModelData>? finish = null) {

    public string Root => root;

    public bool Hides(MuObject node) => hidden(node);

    // Shares of a moving part's way that count as standing still.
    private const float Still = 0.02f;

    private readonly record struct Move(Vector3 Pivot, Vector3 Axis, float Degrees, Vector3 Slide, float From, float Until);

    // What a clip moves by itself, beyond being carried along: how far from its first key to its last, about the part's own frame.
    public static Dictionary<MuObject, Matrix4x4> Moved(MuScene scene, MuObject carrier, string clip) {

        scene.Pose(carrier, clip, 1);

        var end = scene.File.Root.Descendants().ToDictionary(n => n, scene.World);

        scene.Pose(carrier, clip, 0);

        var moved = new Dictionary<MuObject, Matrix4x4>();

        foreach (var node in carrier.Descendants().Where(n => n.Parent is not null)) {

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
    public void Rig(string name, MuScene scene, MuObject carrier, string clip, MuObject root, Matrix4x4 place, int textures) {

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

            Write($"{name}-{piece}", textures, b => b.Add(scene, node, place, n => hidden(n) || n != node && moved.ContainsKey(n)), colors);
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

    private IEnumerable<MuObject> Pieces(MuObject node, Dictionary<MuObject, Matrix4x4> moved) {

        if (hidden(node)) {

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

    private bool Drawn(MuObject node, Dictionary<MuObject, Matrix4x4> moved) => Pieces(node, moved).Any();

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

    public static float Height(MuScene scene, string node) => scene.Origin(scene.Find(node)).Y;

    public static float Azimuth(Vector3 p) => (MathF.Atan2(p.Z, p.X) * 180 / MathF.PI + 360) % 360;

    public static void Print(string what, params float[] numbers) => Console.WriteLine($"  {what}: {string.Join(", ", numbers.Select(n => n.ToString("F3", CultureInfo.InvariantCulture)))}");

    public void Write(string name, int textures, Action<MuModelBuilder> add, Func<string, MaterialData?>? paint = null, Action<ModelData>? after = null) {

        var builder = new MuModelBuilder(textures) { Paint = paint };

        add(builder);

        var model = builder.Build(Path.GetFileName(name));

        finish?.Invoke(model);
        after?.Invoke(model);
        Save(name, model);

    }

    public void Save(string name, ModelData model) {

        var output = Path.Combine(root, name + ".glb");

        model.ComputeBounds();
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        GltfModelWriter.WriteGlb(model, output, "FullThrust.ModelGen");

        Console.WriteLine($"{name}.glb: {model.TriangleCount} triangles, bounds {model.BoundsMin} .. {model.BoundsMax}");

    }

}
