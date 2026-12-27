using System.Numerics;

namespace FullThrust.ModelGen.Vehicles;

// The cockpit's eight panes, read off the scan's frames.
public static class ShuttleGlass {

    public sealed class Pane {

        public Vector3[] Corners { get; }

        public Vector3 Middle { get; }
        public Vector3 Normal { get; }

        // Whether the corners run clockwise as seen from outside.
        public bool Turned { get; }

        public Pane(Vector3[] corners, Vector3 normal) {

            Normal = Vector3.Normalize(normal);
            Middle = corners.Aggregate(Vector3.Zero, (s, c) => s + c) / corners.Length;
            Corners = [.. corners.Select(c => c - Normal * Vector3.Dot(c - Middle, Normal))];
            Turned = Vector3.Dot(Vector3.Cross(corners[0] - Middle, corners[1] - Middle), Normal) < 0;

        }

        public float Height(Vector3 p) => Vector3.Dot(p - Middle, Normal);

        // How far inside its edge a point lies, looking straight at the pane.
        public float Inside(Vector3 p) {

            var least = float.MaxValue;

            for (var i = 0; i < Corners.Length; i++) {

                var (a, b) = (Corners[i], Corners[(i + 1) % Corners.Length]);
                var inward = Vector3.Normalize(Vector3.Cross(Normal, b - a)) * (Turned ? -1 : 1);

                least = MathF.Min(least, Vector3.Dot(p - a, inward));

            }

            return least;

        }

    }

    private static readonly (Vector3 Normal, Vector3[] Corners)[] Port = [
        (new(-0.667f, 0.7f, -0.254f), [
            new(-1.960f, 29.227f, -0.369f), new(-1.979f, 29.184f, -0.438f), new(-1.969f, 29.131f, -0.612f), new(-1.943f, 29.116f, -0.721f), new(-1.892f, 29.140f, -0.788f), new(-1.835f, 29.185f, -0.813f),
            new(-1.534f, 29.457f, -0.854f), new(-1.474f, 29.517f, -0.845f), new(-1.436f, 29.569f, -0.804f), new(-1.411f, 29.632f, -0.696f), new(-1.369f, 29.765f, -0.440f), new(-1.378f, 29.786f, -0.356f),
            new(-1.421f, 29.770f, -0.287f), new(-1.476f, 29.733f, -0.245f), new(-1.524f, 29.693f, -0.230f), new(-1.903f, 29.296f, -0.331f),
        ]),
        (new(-0.597f, 0.553f, -0.581f), [
            new(-1.886f, 29.008f, -0.964f), new(-1.910f, 28.953f, -0.992f), new(-1.907f, 28.780f, -1.159f), new(-1.877f, 28.736f, -1.231f), new(-1.827f, 28.730f, -1.289f), new(-1.284f, 28.947f, -1.641f),
            new(-1.218f, 28.999f, -1.659f), new(-1.170f, 29.072f, -1.639f), new(-1.162f, 29.132f, -1.590f), new(-1.181f, 29.184f, -1.521f), new(-1.346f, 29.392f, -1.154f), new(-1.399f, 29.408f, -1.083f),
            new(-1.458f, 29.395f, -1.036f), new(-1.520f, 29.360f, -1.005f), new(-1.821f, 29.087f, -0.956f),
        ]),
        (new(-0.597f, 0.271f, -0.755f), [
            new(-1.892f, 28.519f, -1.352f), new(-1.910f, 28.456f, -1.359f), new(-1.911f, 28.248f, -1.434f), new(-1.884f, 28.175f, -1.481f), new(-1.837f, 28.140f, -1.530f), new(-1.505f, 28.069f, -1.820f),
            new(-1.443f, 28.084f, -1.863f), new(-1.387f, 28.135f, -1.889f), new(-1.354f, 28.210f, -1.888f), new(-1.171f, 28.648f, -1.876f), new(-1.161f, 28.746f, -1.849f), new(-1.204f, 28.812f, -1.791f),
            new(-1.272f, 28.830f, -1.731f), new(-1.344f, 28.812f, -1.680f), new(-1.764f, 28.635f, -1.411f), new(-1.838f, 28.595f, -1.367f),
        ]),
        (new(-0.993f, 0.003f, -0.12f), [
            new(-2.532f, 27.203f, -0.578f), new(-2.567f, 27.203f, -0.293f), new(-2.577f, 27.165f, -0.206f), new(-2.583f, 27.090f, -0.159f), new(-2.584f, 26.765f, -0.159f), new(-2.579f, 26.678f, -0.206f),
            new(-2.568f, 26.646f, -0.293f), new(-2.537f, 26.646f, -0.554f), new(-2.528f, 26.690f, -0.628f), new(-2.523f, 26.765f, -0.663f), new(-2.522f, 27.090f, -0.663f), new(-2.526f, 27.165f, -0.634f),
        ]),
    ];

    public static readonly Pane[] Panes = [.. Port.Select(p => new Pane(p.Corners, p.Normal)), .. Port.Select(p => new Pane([.. p.Corners.Select(Across)], Across(p.Normal)))];

    private static Vector3 Across(Vector3 p) => p with { Z = -p.Z };

    public static bool Is(Vector3 p) => p.Y is > 26 and < 30.5f && p.X < -1 && Panes.Any(a => MathF.Abs(a.Height(p) + 0.015f) < (a.Inside(p) > 0.006f ? 0.06f : 0.004f) && a.Inside(p) > -0.02f);

}
