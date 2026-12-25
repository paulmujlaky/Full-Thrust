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

    // Whether its tower catches.
    public bool Tower { get; set; }

    // Sites with landing pads within reach of a stage that flies back, nearest first.
    public List<string> Pads { get; set; } = [];

    // What happens on the pad up to liftoff.
    public List<SequenceStepData> Countdown { get; set; } = [];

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

}
