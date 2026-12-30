using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// A tank to build a rocket from, from data/design/tanks.json: one off a rocket there is, or a plain one that is made to any size.
public sealed class TankChoice {

    // Share of an engine that a plain tank's skirt covers, and metres that is long at least.
    private const double Hidden = 0.35;
    private const double LeastSkirt = 0.8;

    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    // The rocket it comes off; empty for a plain one.
    public string From { get; set; } = "";

    // The kit it is as a first stage, and further up; a plain one is built after these.
    public string Booster { get; set; } = "";

    public string Upper { get; set; } = "";

    // What its skin may look like, the usual one first.
    public List<string> Finishes { get; set; } = [];

    // Times the weight of the kit's own structure, and kelvins its skin stands.
    public double Weight { get; set; } = 1;

    public double Heat { get; set; }

    public HazardData? Hazard { get; set; }

    public bool Plain => From.Length == 0;

    // Ids of the kits this is flown as.
    public string BoosterKit => Plain ? $"{Id}-booster" : Booster;

    public string UpperKit => Plain ? $"{Id}-upper" : Upper;

    // The kits a plain one adds to the library.
    public IEnumerable<KitData> Build(DesignLibrary library) {

        yield return Build(library.Kit(Booster), BoosterKit, library);
        yield return Build(library.Kit(Upper), UpperKit, library);

    }

    private KitData Build(KitData like, string id, DesignLibrary library) {

        var kit = StageBuilder.Copy(like);
        var stage = kit.Stage;
        var main = kit.MainTanks;
        var (bottom, top) = (Math.Max(main.Min(t => t.Bottom), 0), main.Max(t => t.Top));
        var fixedMass = stage.Engines.Sum(m => m.Count * library.Engine(m.Engine).Data.Mass) + kit.Options.Sum(o => o.Mass);

        kit.Id = id;
        kit.Name = Name;
        kit.Finish = Finishes[0];
        kit.Beside = null;
        kit.Plain = true;

        HullPieceData Piece(string shape, double from, double to) => new() { Shape = shape, Finish = Finishes[0], Y = from, Foot = stage.Diameter, Head = stage.Diameter, Length = to - from };

        // Its skirt ends over the nozzles, so that they are seen.
        var skirt = Math.Clamp(stage.Engines.Max(m => m.Y - library.Engine(m.Engine).Data.Length * Hidden), 0, Math.Max(bottom - LeastSkirt, 0));

        stage.Model = null;
        stage.Hull = bottom > 0 ? [Piece("ring", skirt, bottom), Piece("tank", bottom, top), Piece("ring", top, stage.Length)] : [Piece("tank", 0, stage.Length)];
        stage.DryMass = (stage.DryMass - fixedMass) * Weight + fixedMass;
        stage.Hazard = StageBuilder.Copy(Hazard!);
        stage.Hazard.From = like.Stage.Hazard?.From ?? stage.Hazard.From;
        stage.Hazard.Until = like.Stage.Hazard?.Until ?? stage.Hazard.Until;

        foreach (var wall in (ReadOnlySpan<WallData>)[stage.Thermal.Skin, stage.Thermal.Nose]) {

            wall.Limit = Heat;

        }

        return kit;

    }

}
