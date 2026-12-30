using Brutal.Numerics;
using FullThrust.Core.Scatter;

namespace FullThrust.Core.Terrain;

// Serialized terrain parameters for a body. Heights in metres relative to the body's radius.
public sealed class TerrainData {

    // continental or cratered.
    public string Type { get; set; } = "continental";

    // Which generator builds the surface (see TerrainFactory).
    public string Source { get; set; } = "planet";

    // Coarse landmass for the planet source, relative to a data/landmass folder.
    public string Landmass { get; set; } = "";

    // Ground measured all over, by the name of its packs in data/terrain; without it an airless body has only its landmass.
    public string Relief { get; set; } = "";

    // Roads, aprons and lawns laid over the ground, relative to data/terrain; see TerrainPaving.
    public string Paving { get; set; } = "";

    // Folder under data/textures holding the measured colour of the whole body, one image to a cube face; empty for none. Its ground is then drawn from measured heights and colour rather than materials.
    public string Albedo { get; set; } = "";

    // Finer measured heights over single places, coarse to fine.
    public List<TerrainPatchData> Patches { get; set; } = [];

    // Detail material channel for each land cover class, by name; classes left out use TerrainPalette's defaults.
    public Dictionary<string, string> CoverMaterials { get; set; } = [];

    public int Seed { get; set; } = 1;

    // Heights below zero are covered by water; ground contact treats the sea surface as solid.
    public bool Ocean { get; set; }

    public double OrbitalDetailScale { get; set; } = 1;

    public Dictionary<string, double[]> Colors { get; set; } = [];

    // Detail materials drawn over the palette colours up close, keyed by TerrainChannel name.
    public List<TerrainMaterialData> Materials { get; set; } = [];

    // Detail materials laid by land cover up close, such as forest litter; each takes a channel slot that has no material.
    public List<GroundCoverData> GroundCovers { get; set; } = [];

    // What Paving is drawn with: asphalt, then concrete.
    public List<GroundCoverData> PavingMaterials { get; set; } = [];

    // Sand the wind lays over dry level ground, filling its cracks first.
    public GroundCoverData? Drift { get; set; }

    // Buildings, tanks and masts round whole groups of sites, a model each.
    public List<GroundsData> Grounds { get; set; } = [];

    public List<SiteData> Sites { get; set; } = [];

    // Linear albedo a forest canopy averages to from afar, its shade included; empty for none.
    public double[] CanopyAlbedo { get; set; } = [];

    // Ground scatter definition relative to data/scatter; empty leaves the ground bare.
    public string Scatter { get; set; } = "";

}

// Written by ModelGen grounds with x to the east, z to the south and its origin at sea level over the place given here, as in recipes-grounds.json.
public sealed class GroundsData {

    // Relative to data/models.
    public string Model { get; set; } = "";

    public double LatitudeDeg { get; set; }

    public double LongitudeDeg { get; set; }

}

public sealed class TerrainPatchData {

    // Relative to a data/landmass folder.
    public string File { get; set; } = "";

    // Metres over which it fades into the ground round it.
    public double Blend { get; set; } = 1_000;

    // Radius in metres of the largest made craters added on top of it: larger ones it holds itself.
    public double Detail { get; set; } = 100;

}

public sealed class TerrainMaterialData {

    public string Channel { get; set; } = "";

    // Folder under data/textures/terrain holding the texture set.
    public string Texture { get; set; } = "";

    // Metres covered by one repeat of the texture.
    public double TileSize { get; set; } = 4;

    // A broader texture set, usually aerial, whose variation shows through the detail one up close and replaces it with distance; empty for none.
    public string Macro { get; set; } = "";

    public double MacroTileSize { get; set; } = 30;

    // Metres between the texture's lowest and highest points, for parallax; 0 leaves it flat.
    public double Relief { get; set; } = 0.04;

    // Roughness the texture's own map is lifted to start from, its variation kept above: some scans were taken damp.
    public double RoughnessFloor { get; set; }

    // A second material of its own colour that takes the channel's place in patches the shader picks: cracked clay among gravel, sandstone in dry country, crusted snow.
    public GroundCoverData? Variant { get; set; }

}

public sealed class GroundCoverData {

    // TerrainCover names this material lies on.
    public List<string> Covers { get; set; } = [];

    // Folder under data/textures/terrain holding the texture set.
    public string Texture { get; set; } = "";

    public double TileSize { get; set; } = 3;

    public double Relief { get; set; } = 0.03;

    public double RoughnessFloor { get; set; }

    // Linear albedo it averages to; empty takes the texture's own mean.
    public double[] Color { get; set; } = [];

    // A second floor lying among this one in patches; a variant has none of its own.
    public GroundCoverData? Variant { get; set; }

}

// A flattened area, e.g. a launch complex. Angles in degrees.
public sealed class SiteData {

    public string Name { get; set; } = "";

    public double LatitudeDeg { get; set; }

    public double LongitudeDeg { get; set; }

    // Another of the body's sites whose pit, mount, structures and clearings it shares, for pads built to one design.
    public string Like { get; set; } = "";

    // Where a stage that its tower is not to catch comes down, in its own axes, in place of the mount's.
    public double[]? Divert { get; set; }

    // Whether water within its reach is left as it is rather than filled.
    public bool Shores { get; set; }

    // Others of the body's sites on the same ground, from another time: this one takes their place while a vehicle flies from here.
    public List<string> InsteadOf { get; set; } = [];

    // Degrees clockwise from north that its -z looks along. Left out, its axes are the body's own, brought here the shortest way.
    public double? BearingDeg { get; set; }

    // Fully flat within Radius, blending back to natural terrain over Blend metres.
    public double Radius { get; set; } = 150;

    public double Blend { get; set; } = 800;

    // Latitude and longitude its flat ground stretches to from its middle; without them a site with a runway is flat all along that, and any other is round.
    public double[] Toward { get; set; } = [];

    // Metres over the body's radius it is graded to, for sites that share their ground; the natural height at its middle if left out.
    public double? Level { get; set; }

    // A hole its middle lies at the bottom of, which its heights are then measured from.
    public PitData? Pit { get; set; }

    // The pad never sits lower than this, keeping coastal sites dry.
    public double MinimumHeight { get; set; } = 5;

    // Land cover laid over the graded ground, e.g. mown grass; a TerrainCover name.
    public string Cover { get; set; } = "Grass";

    // Areas kept clear of ground scatter: the pad, its roads and service yards.
    public List<ClearingData> Clearings { get; set; } = [];

    // Models stood on the graded ground: towers, lights and service equipment.
    public List<StructureData> Structures { get; set; } = [];

    // The launch mount at the site's centre; without one a vehicle stands on the ground.
    public LaunchMountData? Mount { get; set; }

    // A pad at the site's centre for stages to land on.
    public LandingZoneData? Landing { get; set; }

    // A strip for craft with wheels, on ground that has to be graded all along it.
    public RunwayData? Runway { get; set; }

}

// The hole flames leave a pad through: steep round the mount, then widening along the frame's z to a ramp back up.
public sealed class PitData {

    public double Depth { get; set; }

    // Metres over the site's own zero that it is dug down to, where the trench standing in it is no deeper.
    public double Floor { get; set; }

    // Half its floor's width at the mount, and how far that has grown by the ramp's foot.
    public double HalfWidth { get; set; } = 10;

    public double Spread { get; set; } = 12;

    // Along z: its back wall, and the ramp's foot and top.
    public double Back { get; set; } = -10;

    public double Foot { get; set; } = 60;

    public double Top { get; set; } = 130;

    // Metres up for each metre out, at the mount and out in the open.
    public double Wall { get; set; } = 6;

    public double Bank { get; set; } = 1;

    // Metres that the ground is dug wider and deeper than its concrete lining, which hides how coarsely the ground is drawn.
    private const double Wider = 4;
    private const double Deeper = 1.2;

    // Metres of the ground over the pit's floor.
    public double Rise(double x, double z) {

        var (foot, steep) = Side(z);
        var rise = Math.Clamp(Math.Max((Math.Abs(x) - foot - Wider) * steep, End(z < 0 ? z + Wider : z - Wider)), Floor, Depth);

        return rise - Deeper * (1 - rise / Depth);

    }

    // Where the lining's side wall starts from the middle, and metres up for each metre out.
    public (double Foot, double Steep) Side(double z) {

        var open = Math.Clamp((z - HalfWidth) / (Foot - HalfWidth), 0, 1);

        return (HalfWidth + Spread * open, double.Lerp(Wall, Bank, Math.Min(open * 3, 1)));

    }

    // Metres up its back wall or its ramp.
    public double End(double z) => Math.Clamp(Math.Max((Back - z) * Wall, (z - Foot) * Depth / (Top - Foot)), 0, Depth);

}

// One strip, which can be landed on from either end.
public sealed class RunwayData {

    // What each end goes by, e.g. Kennedy 15 and Kennedy 33: first the one landed on along the heading.
    public string Name { get; set; } = "";

    public string Other { get; set; } = "";

    // The first end's threshold, and the true heading it is landed on.
    public double LatitudeDeg { get; set; }

    public double LongitudeDeg { get; set; }

    public double HeadingDeg { get; set; }

    // Metres between the thresholds and across, and of hard ground past either end and beside it.
    public double Length { get; set; } = 4572;

    public double Width { get; set; } = 91.4;

    public double Overrun { get; set; } = 305;

    public double Shoulder { get; set; } = 15;

    // Metres of its face over the graded ground.
    public double Height { get; set; }

    // concrete, asphalt or lakebed.
    public string Surface { get; set; } = "concrete";

    // Metres its edge lamps stand past its edge, and that lamps lead up to either threshold for.
    public double EdgeLamps { get; set; } = 10;

    public double ApproachLamps { get; set; }

    // Metres in its middle that have lamps set into the centreline; 0 for none.
    public double CenterLamps { get; set; }

    // Floodlights for night landings, lit at whichever end is being landed on, and placed as whoever lands there sees them: x past the threshold, y up, z to the right.
    public List<FloodlightData> Floodlights { get; set; } = [];

}

// A group of floodlights as one.
public sealed class FloodlightData {

    public double[] Position { get; set; } = [0, 0, 0];

    // What it is aimed at.
    public double[] Target { get; set; } = [0, 0, 0];

    // At the middle of its beam, and the cosine of half its beam.
    public double Candela { get; set; }

    public double Beam { get; set; } = 0.97;

    // Metres its light is softened by: nearer than this it grows little brighter, as a group is far from one point.
    public double Soften { get; set; } = 1;

}

// A round landing pad.
public sealed class LandingZoneData {

    // Of the paved part, in metres.
    public double Radius { get; set; } = 40;

    // Metres of its face over the graded ground.
    public double Height { get; set; }

    // Where a stage that stays clear of it comes down, along the site's axes.
    public double[] Divert { get; set; } = [0, 0, 0];

}

// What a vehicle launches from. Its positions share the structures' frame.
public sealed class LaunchMountData {

    // Metres over the site at which a vehicle's own y = 0 stands.
    public double Height { get; set; }

    public List<PadChannelData> Channels { get; set; } = [];

    public FlameTrenchData? Trench { get; set; }

    public List<SolidData> Solids { get; set; } = [];

    // Where cold vapour leaves the tower and its lines while a vehicle stands loaded.
    public List<PadVentData> Vents { get; set; } = [];

    public TowerCatchData? Catch { get; set; }

    public List<PadWaterData> Water { get; set; } = [];

    // Where a camera on the ground follows flights from, in the pad's axes.
    public double[]? Camera { get; set; }

    // Drawing of the tower and mount for the flight display, in data/hud.
    public string? Outline { get; set; }

}

// Arms that close round a returning stage and lower it.
public sealed class TowerCatchData {

    // Metres over the site of the rails a stage comes to rest on with the arms raised, and how far they lower.
    public double Rail { get; set; }

    public double Travel { get; set; }

    // The channels that close and lower them.
    public string Close { get; set; } = "";

    public string Lower { get; set; } = "";

    // Share they close to while they wait, and from which they can bear a stage.
    public double Waiting { get; set; } = 0.6;

    public double Bearing { get; set; } = 0.95;

    // How far out an unclosed arm can be struck.
    public double Reach { get; set; } = 14;

    // Where the arms hinge, in the pad's axes with the arms raised, and the degrees each swings through.
    public double[] Hinge { get; set; } = [0, 0, 0];

    public double SwingDeg { get; set; }

    // What a stage can touch of the arm on the south side as it stands closed, from its hinge; the other mirrors it. The first runs along the rail.
    public List<SolidData> Beams { get; set; } = [];

    // Level, from the tower towards the mount.
    public double3 Away => double3.NormalizeOrZero(new double3(-Hinge[0], 0, -Hinge[2]));

    // Where a stage that is not to be caught comes down instead.
    public double[] Divert { get; set; } = [0, 0, 0];

    // Share of the pad's water that runs under a stage coming in, and the seconds before the catch it starts.
    public double Water { get; set; }

    public double WaterLead { get; set; } = 5;

}

public sealed class PadVentData {

    public double[] Position { get; set; } = [0, 0, 0];

    // The moving part whose leaving shuts it, if any.
    public string? Channel { get; set; }

    // Times the vapour of a common vent.
    public double Rate { get; set; } = 1;

}

// Something on the pad that runs between 0 and 1: a moving part, or the water.
public sealed class PadChannelData {

    public string Name { get; set; } = "";

    // Shown on the flight panel, for the pilot to work by hand, when it has one.
    public string? Label { get; set; }

    // Seconds from one end to the other.
    public double Seconds { get; set; } = 1;

    public double Start { get; set; }

}

// A trench along the frame's z that splits the exhaust at a ridge under the mount and lets it out at both ends, or at one if it has a back wall.
public sealed class FlameTrenchData {

    // Whether there is no trench at all: the exhaust strikes a plate on the ground and runs out between the mount's legs all round. Only the deck, that plate, counts then.
    public bool Open { get; set; }

    public double HalfWidth { get; set; }

    public double HalfLength { get; set; }

    // How far the mount roofs it over to either side of the ridge.
    public double Cover { get; set; }

    // Its bed, the same to both sides: pairs of distance from the ridge and height, outwards from the ridge.
    public List<double[]> Profile { get; set; } = [];

    // Top of the trench's walls.
    public double Rim { get; set; }

    // The mount's water-fed deck: its height and half-sizes.
    public double Deck { get; set; }

    public double[] DeckHalf { get; set; } = [0, 0];

    // For one that only lets it out along z: where the wall behind the ridge stands.
    public double? Back { get; set; }

    public double Ridge => Profile[0][1];

    public double HeightAt(double z) {

        if (z < Back) {

            return Rim;

        }

        var along = Math.Abs(z);

        for (var i = 1; i < Profile.Count; i++) {

            if (along < Profile[i][0]) {

                return double.Lerp(Profile[i - 1][1], Profile[i][1], (along - Profile[i - 1][0]) / (Profile[i][0] - Profile[i - 1][0]));

            }

        }

        return Profile[^1][1];

    }

}

// One of the pad's water systems, fed through its own channel.
public sealed class PadWaterData {

    public string Channel { get; set; } = "";

    // Share of the pad's whole supply that it throws.
    public double Share { get; set; }

    // Seconds over which it drains once shut.
    public double Drain { get; set; } = 3;

}

// A solid box: its lowest and highest corners before a turn about the up axis through its middle.
public sealed class SolidData {

    public double[] Min { get; set; } = [0, 0, 0];

    public double[] Max { get; set; } = [0, 0, 0];

    public double YawDeg { get; set; }

}

// How a pad channel moves a structure: a turn about its own origin, a slide, or a stretch of its height, each in full at 1.
public sealed class StructureMotionData {

    public string Channel { get; set; } = "";

    public double[] Axis { get; set; } = [0, 1, 0];

    public double Degrees { get; set; }

    // The point it turns about, in the site's axes; the model's own origin if left out.
    public double[]? Pivot { get; set; }

    public double[] Travel { get; set; } = [0, 0, 0];

    // Times its own height it grows by.
    public double Stretch { get; set; }

}

// A model placed in its site's frame, the one clearings use: x and z across the ground, y up, metres from the site centre.
// How a structure comes down: as a mast so many metres tall, about a point in the site's axes if not its own foot. With no height it is torn away with the first of the others.
public sealed class StructureFallData {

    public double Height { get; set; }

    public double[]? Pivot { get; set; }

    // Share of explosions it does not stand up to.
    public double Odds { get; set; } = 1;

}

public sealed class StructureData {

    // Defaults to the model's file name.
    public string Name { get; set; } = "";

    // Relative to data/models.
    public string Model { get; set; } = "";

    public double[] Position { get; set; } = [0, 0, 0];

    // Turn about the site's up axis.
    public double YawDeg { get; set; }

    // Placed from the first threshold of the site's runway instead: x down the strip, y up from its face, z to the right.
    public bool OnRunway { get; set; }

    // The set of lamps on it that shine at night; see StripLamps.
    public string Lamps { get; set; } = "";

    // Copies placed evenly round the site's centre.
    public int Count { get; set; } = 1;

    public List<StructureMotionData> Motions { get; set; } = [];

    // Stands until an explosion next to it.
    public StructureFallData? Fall { get; set; }

}
