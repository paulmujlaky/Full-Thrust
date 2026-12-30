using System.Globalization;

namespace FullThrust.Core.Design;

public enum MissionPart {

    Site,
    Climb,
    Ending,
    Step,
    Rule,

}

// One line of a mission as it is read: what happens, how, and which part of the design says so. `Stage` belongs to endings and `Index` to steps and rules.
public sealed record OutlineLine(MissionPart Part, string Title, string Detail, string Stage = "", int Index = -1);

// A mission in the order it is flown.
public static class MissionOutline {

    public static List<OutlineLine> Read(VehicleDesign vehicle, MissionDesign mission, DesignLibrary library) {

        var lines = new List<OutlineLine> {

            new(MissionPart.Site, "Launch from", library.Site(mission.Site).Name),
            new(MissionPart.Climb, "Ascent", mission.Climb.Style == "normal" ? "" : MissionChoices.Styles.First(s => s.Id == mission.Climb.Style).Name),

        };

        if (vehicle.Side is { Count: > 0 }) {

            lines.Add(new OutlineLine(MissionPart.Ending, "Side boosters", MissionChoices.Name(mission.Ending("side").Do, false), "side"));

        }

        foreach (var stage in vehicle.Stages.SkipLast(1).Where(s => !MissionChoices.IsCraft(s, library))) {

            lines.Add(new OutlineLine(MissionPart.Ending, stage.Name, MissionChoices.Name(mission.Ending(stage.Id).Do, false, library.Kit(stage.Kit)), stage.Id));

        }

        for (var i = 0; i < mission.Steps.Count; i++) {

            var step = mission.Steps[i];

            if (step.Do is "return" or "dispose" or "splashdown" or "descend" or "runway") {

                continue;

            }

            lines.Add(new OutlineLine(MissionPart.Step, MissionChoices.Name(step), step.Do switch {

                "reach" or "change" or "capture" or "distant" => Orbit(step),
                "moon" or "home" or "land" => $"{step.Hours:0.#} h",
                "correct" => $"{step.Hours:0.#} h before arrival",
                "flyby" => string.Create(CultureInfo.InvariantCulture, $"{step.Perigee / 1000:N0} km"),
                "coast" => step.Minutes < 1 ? $"{step.Minutes * 60:F0} s" : string.Create(CultureInfo.InvariantCulture, $"{step.Minutes:0.#} min"),
                "deploy" when mission.Cargo.Length > 0 => library.Payload(mission.Cargo).Name,
                "dock" => $"{step.Hours:0.#} h",
                "release" or "deploy" => vehicle.Cargo is { Payload.Length: > 0 } cargo ? library.Payload(cargo.Payload).Name : "",
                _ => "",

            }, Index: i));

        }

        var last = vehicle.Stages[^1];

        lines.Add(new OutlineLine(MissionPart.Ending, last.Name, MissionChoices.Name(MissionChoices.Finish(mission, last.Id), true, library.Kit(last.Kit)), last.Id));

        for (var i = 0; i < mission.Rules.Count; i++) {

            var rule = mission.Rules[i];

            lines.Add(new OutlineLine(MissionPart.Rule, When(rule), Then(rule), rule.Stage, i));

        }

        return lines;

    }

    public static string Orbit(OrbitStepDesign step) {

        var (low, high) = (Math.Min(step.Perigee, step.Apogee) / 1000, Math.Max(step.Perigee, step.Apogee) / 1000);

        return high - low < 1 || step.Upright ? string.Create(CultureInfo.InvariantCulture, $"{high:N0} km") : string.Create(CultureInfo.InvariantCulture, $"{low:N0} × {high:N0} km");

    }

    public static string When(RuleDesign rule) {

        var of = MissionChoices.Conditions.First(c => c.Id == rule.When);

        return $"{of.Name} {(rule.Above ? ">" : "<")} {Say(rule.Value / of.Scale, of)}";

    }

    public static string Then(RuleDesign rule) {

        var order = MissionChoices.Orders.First(o => o.Id == rule.Then);

        return order.Most > 0 ? $"{order.Name} {Say(rule.Amount, order)}" : order.Name;

    }

    private static string Say(double value, RuleChoice of) => string.Create(CultureInfo.InvariantCulture, $"{value:#,0.##}{(of.Unit is "%" or "" ? "" : " ")}{of.Unit}");

}
