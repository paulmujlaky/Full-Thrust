namespace FullThrust.ModelGen;

public sealed class RecipeFile {

    public List<Recipe> Models { get; set; } = [];

}

// One generated model. Unused fields are ignored by the recipe type.
public sealed class Recipe {

    // Relative to data/models.
    public string Output { get; set; } = "";

    // crop, plant, scanned-tree, formation, tower, cables, hall-floor, hall-wall, skin.
    public string Type { get; set; } = "";

    public double Length { get; set; }

    public double Diameter { get; set; }

    // cables: half the sides of the rectangle they hang round.
    public double[] Half { get; set; } = [];
    // plant: the growth form; formation: wall, hoodoo, ledge, slab or block.
    public string Pattern { get; set; } = "solid";

    // crop and scanned-tree: a source model relative to data/models.
    public string? Source { get; set; }

    // crop and scanned-tree: a model made earlier, relative to data/models, that serves where the source is not on this machine.
    public string? StandIn { get; set; }

    public double[] SourceRotationDeg { get; set; } = [0, 0, 0];

    public double CropMinY { get; set; } = double.NegativeInfinity;

    public double CropMaxY { get; set; } = double.PositiveInfinity;

    // crop: a box in the rotated source, as [x, y, z]; overrides cropMinY and cropMaxY.
    public double[]? CropMin { get; set; }

    public double[]? CropMax { get; set; }

    // crop: source meshes and materials to leave out, matched by name fragment.
    public List<string> DropMeshes { get; set; } = [];

    public List<string> DropMaterials { get; set; } = [];

    // crop: when set, only source meshes matching one of these name fragments are kept.
    public List<string> KeepMeshes { get; set; } = [];

    // crop: triangle budget for scanned sources; 0 keeps every triangle.
    public int Decimate { get; set; }

    // crop: how a tuft of loose blades decimates. thin straightens every blade; redraw makes ribbons of them, drops whole blades and widens the rest.
    public string? Blades { get; set; }

    // crop and scanned-tree: how far surfaces may move, in metres, to reach a budget that open borders and texture seams keep out of reach; 0 leaves them over it.
    public double Stray { get; set; }

    // crop: the source direction turned to +Y before sourceRotationDeg, for scans whose axis is tilted.
    public double[]? SourceUp { get; set; }

    // crop: the trunk diameter in source units, so branches past it do not shrink the fit; 0 uses the bounds.
    public double SourceDiameter { get; set; }

    // crop: where the trunk axis crosses the rotated source, as [x, z], used with sourceDiameter; omitted uses the bounds centre.
    public double[]? SourceAxis { get; set; }

    // crop, scanned-tree: a coverage map relative to data/models, written into the alpha of every cut-out material's base colour.
    public string? Alpha { get; set; }

    // crop: textures larger than this are halved until they fit; 0 keeps them.
    public int MaxTextureSize { get; set; }

    // crop: none, stretch, uniform or length, against diameter and length; ground stands a prop on y = 0.
    public string Fit { get; set; } = "none";

    public int Seed { get; set; } = 1;

    // plant: 0 for the full model, 1 for the simplified distant one.
    public int Lod { get; set; }

    // scanned-tree: materials whose triangles are needles or leaves, matched by name fragment; they become cards.
    public List<string> FoliageMaterials { get; set; } = [];

    // scanned-tree: the edge of a foliage card's cell in metres, at the full level.
    public double CardSize { get; set; }

    // scanned-tree: height of a card's cell against its breadth; under 1 the cards lie in the layers that conifers hold their boughs in.
    public double Flatten { get; set; } = 1;

    // scanned-tree: foliage colour multiplier; skin: its colour, linear.
    public double[]? Tint { get; set; }

    // skin: how much of the texture's own light and dark shows, and times its roughness and relief.
    public double Contrast { get; set; } = 1;

    public double Roughness { get; set; } = 1;

    public double Relief { get; set; } = 1;

    // scanned-tree: horizontal stretch after scaling to length, for crowns broader than the scan's.
    public double Spread { get; set; }

    // scanned-tree: wood triangles whose edges are all shorter than this, in metres, are twigs and go into the cards; 0 keeps all wood as mesh.
    public double TwigEdge { get; set; }

    // tower, formation (rock), hall-floor and hall-wall: a texture set folder per material slot (frame, deck; floor, wall, door), relative to data/models.
    public Dictionary<string, string> Materials { get; set; } = [];

    // tower and formation: metres of surface one texture tile covers.
    public double TileMetres { get; set; } = 2;

    // tower: height between service decks; 0 for none.
    public double DeckSpacing { get; set; }

    // tower: length of the access arm reaching out along +X; 0 for none.
    public double Reach { get; set; }

}
