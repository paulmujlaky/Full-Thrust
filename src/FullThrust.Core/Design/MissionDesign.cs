using System.Text.Json.Serialization;

namespace FullThrust.Core.Design;

// What becomes of a stage once it is spent.
public static class Endings {

    // Left to fall.
    public const string Expend = "expend";

    // Lands softly on open water, and is lost there.
    public const string Sea = "sea";

    // On a drone ship out along the track, or back on a pad near the launch site.
    public const string Ship = "ship";
    public const string Pad = "pad";

    // Into the arms of the tower it left from.
    public const string Tower = "tower";

    // Back to the ground under its parachutes.
    public const string Parachute = "parachute";

    // For the last stage: left in its orbit.
    public const string Stay = "stay";

}

// How one stage ends.
public sealed class EndingDesign {

    // The stage's id, or "side" for all the boosters at the side.
    public string Stage { get; set; } = "";

    public string Do { get; set; } = Endings.Expend;

    // Who decides that it goes for the landing: ask, checks, always.
    public string Decide { get; set; } = "ask";

}

// How the launcher climbs.
public sealed class ClimbDesign {

    // steep keeps out of the thick air for longer, shallow picks up speed sooner.
    public string Style { get; set; } = "normal";

    // Gravities the engines are held to.
    public double MaxLoad { get; set; } = 3.5;

    // Pascals of air pressure past which the engines ease off; 0 lets it build.
    public double MaxPressure { get; set; }

    // Metres at which the fairing opens.
    public double FairingAltitude { get; set; } = 110_000;

}

// One thing the last stage does, in order, from its first burn on.
public sealed class OrbitStepDesign {

    // Metres its low point must stay over to get round at all.
    public const double Atmosphere = 100_000;

    // Goes up only to come down again.
    [JsonIgnore]
    public bool Suborbital => Math.Min(Perigee, Apogee) < Atmosphere;

    // reach: burn to the orbit below. coast: wait. change: burn to the orbit below. release: let the payload go. dispose: brake to burn up. return: brake to land.
    public string Do { get; set; } = "reach";

    // Lowest and highest point over the ground, in metres.
    public double Perigee { get; set; } = 200_000;

    public double Apogee { get; set; } = 200_000;

    // coast: how long; change: where the burn happens: now, perigee, apogee, equator.
    public double Minutes { get; set; } = 1;

    public string At { get; set; } = "now";

}

// Something the pilot wants done when it comes true: when this passes that, do so.
public sealed class RuleDesign {

    public string Stage { get; set; } = "";

    // altitude, speed, time, propellant (percent), pressure, load, engines.
    public string When { get; set; } = "altitude";

    public double Value { get; set; }

    public bool Above { get; set; } = true;

    // throttle, engines, fairing, payload, legs, fins, separate, next, manual.
    public string Then { get; set; } = "throttle";

    public double Amount { get; set; }

}

// A flight as its planner sees it: a row of choices from the pad to wherever each stage ends.
public sealed class MissionDesign {

    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    public string Description { get; set; } = "";

    // One of the library's launch sites.
    public string Site { get; set; } = "";

    public ClimbDesign Climb { get; set; } = new();

    // Degrees the orbit leans from the equator; less than the site's latitude means due east. Over 90 flies against the planet's turn.
    public double Inclination { get; set; }

    // Kilograms it is usually flown with; 0 for what the vehicle comes with.
    public double Payload { get; set; }

    public List<EndingDesign> Endings { get; set; } = [];

    public List<OrbitStepDesign> Steps { get; set; } = [];

    public List<RuleDesign> Rules { get; set; } = [];

    // Up and straight back down, with no orbit in between.
    [JsonIgnore]
    public bool Suborbital => Steps is [{ Do: "reach", Suborbital: true }, { Do: "return" }];

    public EndingDesign Ending(string stage) => Endings.Find(e => e.Stage == stage) ?? new EndingDesign { Stage = stage };

}
