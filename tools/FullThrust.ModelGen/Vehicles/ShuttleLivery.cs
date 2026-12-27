using System.Numerics;
using FullThrust.ModelGen.Ksp;

namespace FullThrust.ModelGen.Vehicles;

// Paints the scan of Discovery, worn from its last flight and marked as it retired, into the orbiters as they flew: Columbia in April 1981, Discovery in April 1990 and Atlantis in July 2011.
public sealed class ShuttleLivery {

    // A rectangle on the skin, seen along `Out`: its middle, which way its text runs and stands, and its size.
    private readonly record struct Place(Vector3 Middle, Vector3 Across, Vector3 Up, float Width, float Height) {

        public Vector3 Out => Vector3.Cross(Across, Up);

        public bool Holds(Vector3 p, Vector3 normal, out Vector2 at) {

            at = new Vector2(Vector3.Dot(p - Middle, Across) / Width, Vector3.Dot(p - Middle, Up) / Height);

            return MathF.Abs(at.X) < 0.5f && MathF.Abs(at.Y) < 0.5f && Vector3.Dot(normal, Out) > 0.25f && MathF.Abs(Vector3.Dot(p - Middle, Out)) < 1.2f;

        }

    }

    // A stretch of skin whose markings are painted over with what lies `Shift` away.
    private readonly record struct Patch(Place Place, Vector3 Shift);

    // A marking from the kit's sheet, by its corners in texels, and the colour it is drawn in when not its own.
    private readonly record struct Mark(Place Place, float Left, float Top, float Right, float Bottom, Vector3? Ink);

    private static readonly Vector3 Black = new(42, 42, 44);
    private static readonly Vector3 Worm = new(120, 121, 124);

    // Clean and new, the tiles' two colours in sRGB steps.
    private static readonly Vector3 White = new(226, 225, 220);
    private static readonly Vector3 Tile = new(52, 52, 55);

    private readonly SurfaceBaker _baker;
    private readonly DdsImage _sheet;

    private readonly List<(Patch Patch, Vector3 Gain)> _patches = [];
    private readonly List<Mark> _marks = [];

    private readonly bool _solidBand;
    private readonly bool _blackChines;

    private readonly float _clean;
    private readonly float _even;

    public string Ship { get; }

    public ShuttleLivery(string ship, string sheet, SurfaceBaker baker) {

        Ship = ship;
        _baker = baker;
        _sheet = DdsImage.Load(sheet, 4096);

        (_clean, _even) = ship switch { "columbia" => (0.5f, 0.75f), "discovery" => (0.45f, 0.45f), _ => (0.15f, 0.25f) };

        _solidBand = ship != "atlantis";
        _blackChines = ship == "columbia";

        // The wings' tops, port and starboard, with the nose up.
        static Place Wing(float z, float y, float width, float height) => new(new Vector3(2.2f, y, z), Vector3.UnitZ, Vector3.UnitY, width, height);

        // The fuselage's sides, `side` -1 to port, which read from nose to tail there and the other way to starboard.
        static Place Flank(int side, float y, float x, float width, float height) => new(new Vector3(x, y, side * 2.7f), Vector3.UnitY * side, -Vector3.UnitX, width, height);

        if (ship == "atlantis") {

            Hide(Wing(5.78f, 7.1f, 3.95f, 0.98f), 2.4f, 0);
            Add(Wing(5.4f, 7.18f, 3.0f, 0.64f), 1654, 334, 1916, 390, Black);

            foreach (var side in new[] { -1, 1 }) {

                Hide(Flank(side, 27.7f, -0.65f, 2.3f, 0.62f), 0, 0.5f);
                Add(Flank(side, side < 0 ? 27.85f : 27.5f, -0.69f, 1.6f, 0.34f), 1654, 334, 1916, 390, Black);

            }

            return;

        }

        foreach (var side in new[] { -1, 1 }) {

            Hide(Flank(side, 7.42f, 0.84f, 1.14f, 0.92f), 0, -0.86f);
            Add(Flank(side, 9.45f, -1.2f, 1.95f, 0.5f), 650, 724, 1128, 846, Worm);

        }

        Hide(Wing(-5.65f, 7.9f, 2.9f, 2.4f), 2.45f, 0);

        if (ship == "columbia") {

            Hide(Wing(5.78f, 7.1f, 3.95f, 1.04f), 2.4f, 0);
            Hide(Wing(5.0f, 8.33f, 2.4f, 1.42f), 2.2f, 0);
            Add(Wing(6.0f, 8.1f, 3.7f, 1.16f), 97, 1364, 537, 1502, Black);

            foreach (var side in new[] { -1, 1 }) {

                Hide(Flank(side, 27.7f, -0.65f, 2.3f, 0.62f), 0, 0.5f);
                Add(Flank(side, 25.2f, -1.12f, 1.9f, 0.32f), 1621, 37, 1948, 92, Black);

            }

            return;

        }

        Hide(Wing(5.0f, 8.33f, 2.4f, 1.42f), 2.2f, 0);
        Add(Wing(5.4f, 8.12f, 3.0f, 0.77f), 650, 724, 1128, 846, Worm);
        Add(Wing(-5.0f, 8.95f, 2.3f, 0.72f), 97, 1364, 537, 1502, Black);

    }

    // The outermost colour next to a point, never that of a wheel well under it.
    private Vector3? Skin(Vector3 p, Vector3 towards) => _baker.Color(p + towards * 0.4f, towards, 1);

    private void Add(Place place, float left, float top, float right, float bottom, Vector3? ink) => _marks.Add(new Mark(place, left, top, right, bottom, ink));

    private void Hide(Place place, float ahead, float down) {

        const int Steps = 40;

        var shift = new Vector3(down, ahead, 0);

        var (here, there) = (Vector3.Zero, Vector3.Zero);

        // Both places rarely lie in the same light, so what is brought over is matched along the patch's edge.
        for (var i = 0; i < Steps; i++) {

            var along = (i + 0.5f) / Steps - 0.5f;

            foreach (var (x, y) in new[] { (along, -0.5f), (along, 0.5f), (-0.5f, along), (0.5f, along) }) {

                var p = place.Middle + place.Across * x * place.Width + place.Up * y * place.Height;

                if (Skin(p, place.Out) is { } a && Skin(p + shift, place.Out) is { } b && a.Y > 140 && b.Y > 140) {

                    here += a;
                    there += b;

                }

            }

        }

        _patches.Add((new Patch(place, shift), there.Y > 0 ? here / there : Vector3.One));

    }

    // The flag that Discovery and Columbia bore on the port wing, taken from where the scan has it on the starboard one.
    private Vector3? Flag(Vector3 p, Vector3 normal) {

        var at = Ship == "columbia" ? new Vector2(-5.0f, 8.25f) : new Vector2(-5.0f, 7.75f);
        var from = new Vector2(p.Z - at.X + 4.965f, p.Y - at.Y + 8.325f);

        if (Ship == "atlantis" || normal.X > -0.3f || p.X > 3.5f || from.X is < 3.895f or > 6.035f || from.Y is < 7.765f or > 8.885f || p.Z > -3) {

            return null;

        }

        return Skin(new Vector3(p.X, from.Y, from.X), -Vector3.UnitX);

    }

    public Coat Paint(Vector3 p, Vector3 normal, Vector3 color) {

        if (ShuttleGlass.Is(p) || p.Z < -2 && new Vector2(p.Y - 28.07f, p.X - 0.775f).Length() < 0.135f) {

            return new Coat(new Vector3(14, 16, 19), 0.05f, 0);

        }

        // Where the open gear doors hid the belly, or their bright legs showed instead.
        if (normal.X > 0.8f && p.X > 2.2f && (color == SurfaceBaker.Hidden || color.Y > 120 && MathF.Abs(p.Z) > 2 && p.Y is > 9.5f and < 15)) {

            return new Coat(Tiles(p), 0.55f, 0);

        }

        foreach (var (patch, gain) in _patches) {

            if (patch.Place.Holds(p, normal, out var at)) {

                var edge = MathF.Min((0.5f - MathF.Abs(at.X)) * patch.Place.Width, (0.5f - MathF.Abs(at.Y)) * patch.Place.Height);

                color = Vector3.Lerp(color, (Skin(p + patch.Shift, patch.Place.Out) ?? White) * gain, Smooth(0, MathF.Min(0.25f, 0.1f * patch.Place.Height), edge));

                break;

            }

        }

        var bright = Vector3.Dot(color, new Vector3(0.3f, 0.6f, 0.1f));
        var high = MathF.Max(color.X, MathF.Max(color.Y, color.Z));
        var pure = high > 0 ? (high - MathF.Min(color.X, MathF.Min(color.Y, color.Z))) / high : 0;
        var belly = normal.X > 0.3f && p.X > 1.7f;
        var tiled = belly ? 1 : 1 - Smooth(92, 140, bright);

        if (_solidBand && normal.X < -0.3f && p.X < 3.3f && MathF.Abs(p.Z) is > 3 and < 11.78f && p.Y is > 5.3f and < 6.28f && p.X > 1.6f) {

            (color, tiled) = (Tiles(p), 1);

        }

        if (_blackChines && normal.X < -0.25f && MathF.Abs(p.Z) > 2.72f && p.Y is > 14.4f and < 26 && p.X > 1.2f) {

            (color, tiled) = (Tiles(p), 1);

        }

        // The wings' tops show the most of the wear and of what was painted over.
        var clean = Ship != "atlantis" && normal.X < -0.3f && MathF.Abs(p.Z) > 2.72f && p.X > 0 ? 0.8f * Smooth(85, 150, bright) : _clean * Smooth(120, 190, bright);
        // Worn white goes back to clean, but not what is painted on it.
        var white = Vector3.Lerp(color, White, clean * (1 - Smooth(0.2f, 0.35f, pure)));
        var black = Vector3.Lerp(color * (belly ? 0.62f : 0.8f), Tile, belly ? _even : _even * 0.4f);

        color = pure > 0.4f && !belly ? color : Vector3.Lerp(white, black, tiled);

        var rough = float.Lerp(0.82f, 0.55f, tiled);

        foreach (var mark in _marks) {

            if (mark.Place.Holds(p, normal, out var at)) {

                var ink = Ink(mark, at);

                color = Vector3.Lerp(color, mark.Ink ?? new Vector3(ink.X, ink.Y, ink.Z), ink.W);

            }

        }

        return new Coat(Flag(p, normal) ?? color, rough, 0);

    }

    // Bare black tiles, each a shade of its own, for skin that the scan has in white.
    private static Vector3 Tiles(Vector3 p) {

        const float Size = 0.2f;

        var (row, column) = (MathF.Floor(p.Y / Size), MathF.Floor(p.Z / Size + 0.5f * (MathF.Floor(p.Y / Size) % 2)));
        var (y, z) = (p.Y / Size - row, p.Z / Size + 0.5f * (row % 2) - column);
        var seam = MathF.Min(MathF.Min(y, 1 - y), MathF.Min(z, 1 - z)) * Size < 0.004f;
        var shade = MathF.Abs(MathF.Sin(row * 12.9898f + column * 78.233f) * 43758.547f) % 1;

        return Tile * (seam ? 1.45f : 0.86f + 0.28f * shade);

    }

    private static float Smooth(float from, float to, float value) {

        var share = Math.Clamp((value - from) / (to - from), 0, 1);

        return share * share * (3 - 2 * share);

    }

    // Colour in sRGB steps and cover from the sheet, whose rows run upwards, with the edge drawn tighter than its texels.
    private Vector4 Ink(Mark mark, Vector2 at) {

        var x = float.Lerp(mark.Left, mark.Right, at.X + 0.5f) - 0.5f;
        var y = _sheet.Height - 1 - (float.Lerp(mark.Bottom, mark.Top, at.Y + 0.5f) - 0.5f);
        var (left, top) = ((int)MathF.Floor(x), (int)MathF.Floor(y));

        Vector4 Texel(int column, int row) {

            var i = (Math.Clamp(row, 0, _sheet.Height - 1) * _sheet.Width + Math.Clamp(column, 0, _sheet.Width - 1)) * 4;

            return new Vector4(_sheet.Pixels[i], _sheet.Pixels[i + 1], _sheet.Pixels[i + 2], _sheet.Pixels[i + 3] / 255f);

        }

        var mixed = Vector4.Lerp(Vector4.Lerp(Texel(left, top), Texel(left + 1, top), x - left), Vector4.Lerp(Texel(left, top + 1), Texel(left + 1, top + 1), x - left), y - top);

        return mixed with { W = Smooth(0.3f, 0.7f, mixed.W) };

    }

}
