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

    // For a spacecraft: the same out of orbit, down on dry land.
    public const string Land = "land";

    // Glides to a runway.
    public const string Runway = "runway";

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

    // Seconds after liftoff at which a craft under its tank rolls over to see the sky; 0 for never.
    public double HeadsUp { get; set; }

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

    // Straight up and down again, which has no low point worth a word.
    public bool Upright => Math.Min(Perigee, Apogee) <= 0;

    // open: open the hold. deploy: lift the load out of it. dock, undock: at the mission's station. runway: glide down to the mission's runway.
    // reach: burn to the orbit below. coast: wait. change: burn to the orbit below. release: let the payload go. dispose: brake to burn up. return: brake to land.
    // moon: off to the Moon. extract: turn round and pull the lander out. correct: trim the way. capture: into orbit there. land: down to a place there and back up. home: back to the planet. flyby: past the Moon at the lowest point below. high: an orbit of so many hours to leave from. distant: a stay in a wide orbit about the Moon. depart: out of it. splashdown: into the air and down on the sea. descend: out of orbit and down on the country round the place below.
    public string Do { get; set; } = "reach";

    // Lowest and highest point over the ground, in metres.
    public double Perigee { get; set; } = 200_000;

    public double Apogee { get; set; } = 200_000;

    // coast: how long; change: where the burn happens: now, perigee, apogee, equator.
    public double Minutes { get; set; } = 1;

    public string At { get; set; } = "now";

    // moon, land and home: how long the way or the stay takes. correct: how long before arriving.
    public double Hours { get; set; }

    // land and descend: the place, in degrees. home: the longitude of the sea to come down on.
    public double Latitude { get; set; }

    public double Longitude { get; set; }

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

    // What it carries, if not what the vehicle comes with, and which of a kit's craft flies it.
    public string Cargo { get; set; } = "";

    public string Craft { get; set; } = "";

    // Parts that were left at home, by their id or how it begins.
    public List<string> Without { get; set; } = [];

    // The kit of the station it goes to, and its orbit as it lifts off.
    public string Station { get; set; } = "";

    public Vehicles.StationData? Orbit { get; set; }

    // Which of that kit's ports it docks at, if not the usual one.
    public string Port { get; set; } = "";

    // Name of the strip it comes home to, and of the one across the ocean it could reach.
    public string Runway { get; set; } = "";

    public string Refuge { get; set; } = "";

    // Universal time it lifted off at, for one that flew; 0 for any.
    public double Date { get; set; }

    public List<EndingDesign> Endings { get; set; } = [];

    public List<OrbitStepDesign> Steps { get; set; } = [];

    public List<RuleDesign> Rules { get; set; } = [];

    // Leaves for the Moon.
    [JsonIgnore]
    public bool Lunar => Steps.Exists(s => s.Do == "moon");

    // Up and straight back down, with no orbit in between.
    [JsonIgnore]
    public bool Suborbital => Steps is [{ Do: "reach", Suborbital: true }, { Do: "return" }];

    public EndingDesign Ending(string stage) => Endings.Find(e => e.Stage == stage) ?? new EndingDesign { Stage = stage };

}
