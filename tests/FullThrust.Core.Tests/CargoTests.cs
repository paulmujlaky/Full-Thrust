using FullThrust.Core.Design;

namespace FullThrust.Core.Tests;

public class CargoTests {

    // Only what is brought back down is warned of.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HeavyCargoIsWarnedOfUnlessItIsReleased(bool release) {

        var design = StageBuilder.Copy(TestData.Catalog.Vehicle("starship-v3")!);
        var mission = StageBuilder.Copy(TestData.Catalog.Mission("starship-return")!);

        design.Cargo = new CargoDesign { Payload = "satellite", Mass = 20_500 };

        if (release) {

            mission.Steps.Insert(1, new OrbitStepDesign { Do = "release" });

        }

        var plan = new MissionPlanner(TestData.EarthMoon(), TestData.Library).Plan(design, mission);

        if (release) {

            Assert.Empty(plan.Problems);

        } else {

            Assert.Equal(["Ship will not re-enter nominally with 20.5 t still aboard."], plan.Problems);

        }

    }

}
