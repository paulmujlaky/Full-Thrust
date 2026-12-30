using Brutal.Numerics;
using FullThrust.Core.Design;

namespace FullThrust.Core.Tests;

// Rockets built part by part, as a player does it.
public class RocketEditorTests {

    private static DesignLibrary Library => TestData.Library;

    private static RocketEditor Empty => new(Library, RocketEditor.Copy(null, "mine", "Mine", Library));

    private static void Place(RocketEditor editor, string part, int stage = 0) {

        var choice = Library.Parts.Find(p => p.Id == part)!;

        editor.Place(choice, editor.Places(choice).Single(p => p.Stage == stage));

    }

    private static RocketEditor TwoStages() {

        var editor = Empty;

        Place(editor, "painted-tank");
        Place(editor, "merlin-1d");
        Place(editor, "carbon-tank", 1);
        Place(editor, "merlin-vac", 1);

        return editor;

    }

    [Fact]
    public void ARocketFromNothingHasMissionsThatCompile() {

        var editor = TwoStages();

        Place(editor, "falcon-booster/legs");
        Place(editor, "falcon-booster/fins");
        Assert.Equal("", editor.Trouble().What);

        var missions = OwnMissions.For(editor.Design, Library);

        Assert.NotEmpty(missions);
        Assert.All(missions, m => Assert.Empty(VehicleCompiler.Compile(editor.Design, m, Library).Problems));

    }

    // Every part on the shelf goes onto some rocket, and leaves one that can be drawn.
    [Fact]
    public void EveryPartFitsSomewhere() {

        foreach (var part in Library.Parts) {

            var editor = TwoStages();
            var places = editor.Places(part);

            Assert.True(places.Count > 0, part.Id);

            foreach (var place in places) {

                var other = TwoStages();

                other.Place(part, place);
                Assert.True(other.Built is not null, $"{part.Id} at {place}");

            }

        }

    }

    // Pointed at on the hull, it goes there, and keeps its height and turn when their number changes.
    [Theory]
    [InlineData("falcon-booster/fins", 25)]
    [InlineData("thrusters", 10)]
    [InlineData("falcon-side", 30)]
    public void AFreePartStandsWhereItIsPointedAt(string id, double height) {

        var editor = TwoStages();
        var part = Library.Parts.Find(p => p.Id == id)!;
        var (slot, place) = editor.Spot(part, new double3(0, height, 50), new double3(0, 0, -1), 4)!.Value;

        editor.Place(part, slot, place);

        var before = editor.Standing(slot)!;

        Assert.Equal(4, before.Count);
        Assert.Equal(place.Height, before.Height, 2);

        editor.Spread(slot, 3);

        var after = editor.Standing(slot)!;

        Assert.Equal(3, after.Count);
        Assert.Equal((before.Height, before.TurnDeg), (after.Height, after.TurnDeg));

        editor.Remove(slot);
        Assert.Null(editor.Standing(slot));

    }

    // Built under another, a first stage makes that one an upper stage, and undoing gives everything back.
    [Fact]
    public void ATankUnderneathCanBeUndone() {

        var editor = TwoStages();
        var before = editor.Design.Stages.Select(s => (s.Kit, s.Propellant)).ToList();

        Place(editor, "steel-tank");
        Assert.Equal(["steel-tank-booster", "painted-tank-upper", "carbon-tank-upper"], editor.Design.Stages.Select(s => s.Kit));

        editor.Undo();
        Assert.Equal(before, editor.Design.Stages.Select(s => (s.Kit, s.Propellant)));

    }

}
