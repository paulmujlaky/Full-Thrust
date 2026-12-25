namespace FullThrust.Assets.Tests;

public class FontTests {

    // What the interface's letters are drawn for: ASCII, minus, times and degree.
    private static readonly string Written = string.Concat(Enumerable.Range('!', '~' - '!' + 1).Select(c => (char)c)) + "−×°";

    [Theory]
    [InlineData("FullThrust.ttf")]
    [InlineData("JetBrainsMono-SemiBold.ttf")]
    public void EveryCharacterIsInTheFont(string file) {

        var font = new TrueTypeFont(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "data", "fonts", file)));
        var glyphs = new Dictionary<int, char>();

        foreach (var character in Written) {

            var glyph = font.Glyph(character);

            Assert.True(glyph > 0, $"{file} has no {character}.");
            Assert.True(glyphs.TryAdd(glyph, character), $"{file} draws {character} like {glyphs[glyph]}.");
            Assert.True(font.Advance(glyph) > 0, $"{character} has no width.");
            Assert.True(font.Fill(glyph, 17.0 / font.UnitsPerEm, 0).Max() > 0.5f, $"{character} is empty.");

        }

        Assert.True(font.Advance(font.Glyph(' ')) > 0);

    }

}
