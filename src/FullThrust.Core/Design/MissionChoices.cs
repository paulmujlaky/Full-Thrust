using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// An orbit people ask for by name: metres over the ground, and degrees from the equator, or null for due east of the site.
public sealed record OrbitChoice(string Name, double Perigee, double Apogee, double? Inclination);

// What a rule looks at or changes: the unit it is spoken of in, how many SI units that is, and the values that make sense.
public sealed record RuleChoice(string Id, string Name, string Unit = "", double Scale = 1, double Least = 0, double Most = 0, double Step = 1, double Usual = 0);

// Everything a mission can be made of, in words.
public static class MissionChoices {

    // Degrees from which on an orbit counts as one over the poles.
    private const double OverPoles = 60;

    public static IReadOnlyList<OrbitChoice> Orbits { get; } = [

        new("Low Earth orbit", 250_000, 250_000, null),
        new("Space station orbit", 210_000, 210_000, 51.6),
        new("Polar orbit", 500_000, 500_000, 90),
        new("Sun-synchronous orbit", 550_000, 550_000, 97.6),
        new("Parking orbit", 185_000, 185_000, null),
        new("Suborbital flight", 0, 180_000, null),

    ];

    // Where a stage already in orbit can take itself.
    public static IReadOnlyList<OrbitChoice> Changes { get; } = [

        new("Geostationary transfer orbit", 185_000, 35_786_000, null),
        new("Geostationary orbit", 35_786_000, 35_786_000, null),
        new("Navigation satellite orbit", 20_200_000, 20_200_000, null),
        new("Higher low Earth orbit", 600_000, 600_000, null),

    ];

    public static IReadOnlyList<RuleChoice> Conditions { get; } = [

        new("altitude", "Altitude", "km", 1000, 0, 300, 1, 60),
        new("speed", "Speed", "m/s", 1, 0, 8000, 50, 1500),
        new("time", "Flight time", "s", 1, 0, 1200, 5, 60),
        new("propellant", "Propellant", "%", 1, 0, 100, 1, 20),
        new("pressure", "Dynamic pressure", "kPa", 1000, 0, 60, 1, 30),
        new("load", "Acceleration", "g", 1, 0, 8, 0.1, 3),
        new("engines", "Failed engines", "", 1, 0, 9, 1, 1),

    ];

    public static IReadOnlyList<RuleChoice> Orders { get; } = [

        new("throttle", "Set throttle to", "%", 1, 20, 100, 5, 70),
        new("engines", "Set engines to", "", 1, 1, 33, 1, 1),
        new("separate", "Separate stage"),
        new("fairing", "Open fairing"),
        new("payload", "Release payload"),
        new("legs", "Deploy legs"),
        new("fins", "Deploy grid fins"),
        new("next", "Go to next step"),
        new("manual", "Turn autopilot off"),

    ];

    // Who has the last word on a landing.
    public static IReadOnlyList<(string Id, string Name)> Deciders { get; } = [("ask", "Ask me"), ("checks", "Land if checks pass"), ("always", "Always land")];

    public static IReadOnlyList<(string Id, string Name)> Styles { get; } = [("steep", "Steep"), ("normal", "Normal"), ("shallow", "Shallow")];

    public static IReadOnlyList<(string Id, string Name)> Places { get; } = [("now", "Immediately"), ("perigee", "At lowest point"), ("apogee", "At highest point"), ("equator", "At equator")];

    // Whether a stage belongs to the spacecraft that the launcher carries.
    public static bool IsCraft(StageDesign stage, DesignLibrary library) => library.Kit(stage.Kit).Role == "craft";

    // The stages that put everything else into orbit, from the bottom up.
    public static List<StageDesign> Launcher(VehicleDesign vehicle, DesignLibrary library) => vehicle.Stages.FindAll(s => !IsCraft(s, library));

    // What a step is called.
    public static string Name(OrbitStepDesign step) => step.Do switch {

        "reach" => step.Upright ? "Highest point" : "Reach orbit",
        "change" => "Change orbit",
        "coast" => "Coast",
        "release" => "Release payload",
        "high" => "High orbit",
        "moon" => "Leave for the Moon",
        "extract" => "Extract lander",
        "correct" => "Course correction",
        "flyby" => "Lunar flyby",
        "capture" => "Lunar orbit",
        "distant" => "Distant lunar orbit",
        "land" => "Moon landing",
        "depart" => "Leave lunar orbit",
        "home" => "Return to Earth",
        "splashdown" => "Splashdown",
        "descend" => "Landing",
        "open" => "Open payload bay",
        "deploy" => "Deploy payload",
        "dock" => "Docking",
        "undock" => "Undocking",
        "runway" => "Landing",
        _ => step.Do,

    };

    // Whether a step is part of the way to the Moon and back, whose order is fixed.
    public static bool IsFixed(OrbitStepDesign step) => step.Do is not ("reach" or "change" or "coast" or "release" or "return" or "dispose" or "runway");

    public static string Name(string ending, bool last, KitData? kit = null) => ending switch {

        Endings.Sea => "Land at sea",
        Endings.Ship => (kit?.Ship ?? new DeckData()).Name,
        Endings.Parachute => kit?.Role == "craft" ? "Splashdown" : "Parachute landing",
        Endings.Land => "Parachute landing",
        Endings.Pad => "Landing pad",
        Endings.Tower => "Tower catch",
        Endings.Runway => "Runway landing",
        Endings.Stay when last => "Stay in orbit",
        _ => last ? "Burn up" : "Expendable",

    };

    // Ways a stage can end; `stage` is its id, or "side".
    public static List<string> For(VehicleDesign vehicle, MissionDesign mission, string stage, DesignLibrary library) {

        var site = library.Site(mission.Site);
        var last = vehicle.Stages[^1].Id == stage;
        var kit = library.Kit(stage == "side" ? vehicle.Side!.Stage : vehicle.Stages.Find(s => s.Id == stage)!);

        // What becomes of a spacecraft is all in the steps.
        if (kit.Role == "craft") {

            return [last ? Finish(mission, stage) : Endings.Expend];

        }

        // One stage alone goes up and lands like a first stage.
        var orbital = last && vehicle.Stages.Count > 1;

        // Each booster takes a pad of its own.
        var pads = site.Pads.Count - (stage == "side" ? vehicle.Side!.Count - 1 : vehicle.Side is { Count: > 0 } side && mission.Ending("side").Do == Endings.Pad ? side.Count : 0);

        return [.. kit.Endings.Where(e => e switch {

            Endings.Tower => site.Tower,
            Endings.Sea => !orbital || site.Tower,
            Endings.Pad => pads > 0,
            Endings.Stay => last,
            _ => true,

        })];

    }

    // How the last stage ends: that is written into the steps, as it comes down out of orbit or does not.
    public static string Finish(MissionDesign mission, string stage) => mission.Steps.LastOrDefault()?.Do switch {

        "return" => mission.Ending(stage).Do,
        "splashdown" => Endings.Parachute,
        "descend" => Endings.Land,
        "dispose" => Endings.Expend,
        "runway" => Endings.Runway,
        _ => Endings.Stay,

    };

    public static void End(MissionDesign mission, string stage, string how, bool last) {

        if (mission.Endings.Find(e => e.Stage == stage) is { } ending) {

            ending.Do = how;

        } else {

            mission.Endings.Add(new EndingDesign { Stage = stage, Do = how });

        }

        if (!last) {

            return;

        }

        mission.Steps.RemoveAll(s => s.Do is "return" or "dispose" or "runway");

        if (how != Endings.Stay) {

            mission.Steps.Add(new OrbitStepDesign { Do = how switch { Endings.Expend => "dispose", Endings.Runway => "runway", _ => "return" } });

        }

    }

    // Where a vehicle can be launched from on at least one of these missions.
    public static List<SiteChoice> Sites(VehicleDesign vehicle, IReadOnlyList<MissionDesign> missions, DesignLibrary library) => library.Sites.FindAll(s => s.Takes(vehicle, library) && missions.Any(m => From(s, vehicle, m, library) is not null));

    // Whether orbits that lean so far are flown from a site.
    public static bool Flies(SiteChoice site, double inclination) => inclination > OverPoles == site.Polar;

    // The same mission from another site, or null if that cannot be flown from there.
    public static MissionDesign? From(SiteChoice site, VehicleDesign vehicle, MissionDesign mission, DesignLibrary library) {

        if (mission.Site == site.Id) {

            return mission;

        }

        var moved = StageBuilder.Copy(mission);

        moved.Site = site.Id;

        return Flies(site, mission.Inclination) && moved.Endings.TrueForAll(e => For(vehicle, moved, e.Stage, library).Contains(e.Do)) ? moved : null;

    }

    // Whether a mission leaves from a pad the vehicle fits, and asks nothing of it that it cannot do.
    public static bool Suits(VehicleDesign vehicle, MissionDesign mission, DesignLibrary library) => VehicleCompiler.Compile(vehicle, mission, library).Problems.Count == 0;

}
