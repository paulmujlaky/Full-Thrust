using FullThrust.Assets;

namespace FullThrust.Game.Rendering.Ui;

// Every character at every size the interface uses, filled at the screen's own pixels and at a few shifts between them.
public sealed class GlyphAtlas {

    public readonly record struct Glyph(int X, int Y, int Width, int Height, int Left, int Top);

    // Sizes text is drawn at, in design units.
    public static readonly int[] Sizes = [13, 14, 15, 16, 17, 18, 20, 24, 30, 36, 48];

    // Shifts within a pixel, so letters keep their spacing.
    public const int Shifts = 3;

    // As wide as a digit, to keep the place of one that is not there.
    public const char Blank = '\u2007';

    // A space within a name, whose numbers are part of it.
    public const char Joint = '\u00A0';

    // What a number may be written with, in a face of its own that gives each of these the same width.
    public const string Figures = "0123456789.,:+-−/×%°\u2007";

    private const char First = ' ';
    private const char Last = '~';
    private const string Extras = "−×°";

    private const int Letters = Last - First + 1 + 3;
    private const int Gap = 1;

    private static readonly int Characters = Letters + Figures.Length;

    private readonly Glyph[] _glyphs = new Glyph[Sizes.Length * Characters * Shifts];
    private readonly float[] _advances = new float[Sizes.Length * Characters];

    public GlyphAtlas(TrueTypeFont text, TrueTypeFont numbers, double scale) {

        Scale = scale;
        Width = scale > 1.6 ? 2048 : 1024;

        var images = new List<(Glyph Place, float[] Cover)>();
        var x = Gap;
        var y = Gap;
        var row = 0;

        for (var s = 0; s < Sizes.Length; s++) {

            for (var c = 0; c < Characters; c++) {

                var font = c < Letters ? text : numbers;
                var size = Sizes[s] * scale / font.UnitsPerEm;
                var glyph = font.Glyph(c < Letters - Extras.Length ? First + c : c < Letters ? Extras[c - (Letters - Extras.Length)] : Figures[c - Letters] is Blank ? ' ' : Figures[c - Letters]);

                _advances[s * Characters + c] = (float)(font.Advance(glyph) * size);

                for (var shift = 0; shift < Shifts; shift++) {

                    var part = shift / (double)Shifts;
                    var (left, top, width, height) = font.Bounds(glyph, size, part);

                    if (width == 0) {

                        continue;

                    }

                    if (x + width + Gap > Width) {

                        x = Gap;
                        y += row + Gap;
                        row = 0;

                    }

                    var place = new Glyph(x, y, width, height, left, top);

                    _glyphs[(s * Characters + c) * Shifts + shift] = place;
                    images.Add((place, font.Fill(glyph, size, part)));
                    x += width + Gap;
                    row = Math.Max(row, height);

                }

            }

        }

        Height = y + row + Gap;
        Pixels = new byte[Width * Height * 4];
        Array.Fill(Pixels, (byte)255);

        for (var i = 3; i < Pixels.Length; i += 4) {

            Pixels[i] = 0;

        }

        foreach (var (place, cover) in images) {

            for (var i = 0; i < cover.Length; i++) {

                Pixels[((place.Y + i / place.Width) * Width + place.X + i % place.Width) * 4 + 3] = (byte)(cover[i] * 255 + 0.5f);

            }

        }

    }

    public double Scale { get; }

    public int Width { get; }

    public int Height { get; }

    // White, with the coverage as alpha.
    public byte[] Pixels { get; }

    public static int SizeIndex(int size) => Array.IndexOf(Sizes, size) is >= 0 and var i ? i : throw new ArgumentOutOfRangeException(nameof(size), size, "Text size is not in the atlas.");

    public float Advance(int size, char character, bool figure) => _advances[size * Characters + Index(character, figure)];

    public ref readonly Glyph this[int size, char character, bool figure, int shift] => ref _glyphs[(size * Characters + Index(character, figure)) * Shifts + shift];

    private static int Index(char character, bool figure) {

        if (figure) {

            return Letters + Figures.IndexOf(character);

        }

        if (character == Joint) {

            return 0;

        }

        if (character is >= First and <= Last) {

            return character - First;

        }

        var extra = Extras.IndexOf(character);

        return extra < 0 ? '?' - First : Letters - Extras.Length + extra;

    }

}
