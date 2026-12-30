using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// A place to launch from, from data/design/sites.json.
public sealed class SiteChoice {

    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    // The site in the celestial file.
    public string Site { get; set; } = "";

    // How far the vehicle is turned on its mount.
    public double YawDeg { get; set; }

    // Kits of first stages whose feet its mount is made for.
    public List<string> Fits { get; set; } = [];

    // Metres across the first stage of a rocket the player has built that it takes at most, and across that with boosters at its sides; 0 for none.
    public double Widest { get; set; }

    public double Broadest { get; set; }

    // Where that is, and what sets it apart, for a choice between several.
    public string Place { get; set; } = "";

    public string About { get; set; } = "";

    // Whether its mount also holds boosters strapped to the first stage's sides.
    public bool Sides { get; set; } = true;

    // Whether it only flies over the poles, with people living under every other way.
    public bool Polar { get; set; }

    // Whether its tower catches.
    public bool Tower { get; set; }

    // Sites with landing pads within reach of a stage that flies back, nearest first.
    public List<string> Pads { get; set; } = [];

    // Whether those lie out along the way, so that a stage need not come all the way back.
    public bool Downrange { get; set; }

    // Whether every orbit that leans is flown southwards, for one with empty land on that side only.
    public bool South { get; set; }

    // Universal time it is flown from at, for one where it is night as the game begins; 0 for any.
    public double Start { get; set; }

    // Another whose countdown it shares.
    public string CountdownOf { get; set; } = "";

    // What happens on the pad up to liftoff.
    public List<SequenceStepData> Countdown { get; set; } = [];

    // Whether its mount holds a vehicle.
    public bool Takes(VehicleDesign vehicle, DesignLibrary library) {

        var (first, side) = (vehicle.Stages[0], vehicle.Side is { Count: > 0 } sides ? sides.Stage : null);

        if (!vehicle.Own) {

            return Fits.Contains(first.Kit) && (Sides || side is null);

        }

        return first.Diameter <= Widest && (side is null || VehicleCompiler.Ring(library.Kit(side), first.Diameter, side.Diameter) * 2 + side.Diameter <= Broadest);

    }

}

// Something to carry, from data/design/payloads.json.
public sealed class PayloadChoice {

    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    public string? Model { get; set; }

    // Metres, and kilograms unless the designer says otherwise.
    public double Height { get; set; } = 3;

    public double Width { get; set; } = 2;

    public double Mass { get; set; } = 1000;

    // Its middle of mass over its foot; half its height for 0.
    public double Middle { get; set; }

    // Everything on it that moves by itself, placed in its own frame.
    public List<Vehicles.PartData> Parts { get; set; } = [];

    // Where an arm takes hold of it and the way that faces, for one that is not sprung out of a hold.
    public double[] Grapple { get; set; } = [];

    public double[] Facing { get; set; } = [];

    // Metres its foot lies over the bottom of a hold, and degrees it is turned about its length there.
    public double Seat { get; set; } = 0.5;

    public double YawDeg { get; set; }

    // Degrees its cradle tips it up out of a hold before springs push it off, and how high over its foot that turns.
    public double Tilt { get; set; }

    public double Hinge { get; set; }

    // What unfolds once it is out of a hold, in order: the group and what that is called.
    public List<Vehicles.SequenceStepData> Unfold { get; set; } = [];

    // Whether it only fits a hold.
    public bool Bay { get; set; }

}
