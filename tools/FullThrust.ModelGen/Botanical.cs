using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen;

public enum PlantShape {

    // Whorled branches on a trunk that runs to the top.
    Pine,
    Spire,
    Broadleaf,

    // The trunk forks into limbs that carry the crown.
    Spreading,
    Umbrella,
    Mangrove,

    Shrub,
    Palm,
    Palmetto,
    Grass,
    Corn,
    Wheat,

}

// The botanical character of a species; recipes give its height, crown width and seed.
public sealed record PlantForm(PlantShape Shape, string Bark, string Foliage, float CrownStart, float TrunkRatio, int Branches, float PitchDeg, float Droop, float CardSize, float CardsPerMetre, int Stems = 1, CrownForm? Crown = null, float FanDeg = 0) {

    public static PlantForm Get(string name) => name switch {

        "slash-pine" => new(PlantShape.Pine, "pine", "needle-tuft", 0.6f, 0.016f, 22, 18, 0.15f, 1.35f, 5.0f, Crown: new(CrownVolume.Columnar, 480, 13, 0.75f, -0.12f, 4)),
        "longleaf-pine" => new(PlantShape.Pine, "pine", "needle-tuft-sparse", 0.66f, 0.015f, 14, 24, 0.1f, 1.45f, 3.6f, Crown: new(CrownVolume.Columnar, 360, 9, 0.8f, -0.08f, 4)),
        "spruce" => new(PlantShape.Spire, "spruce", "spruce-spray", 0.08f, 0.018f, 40, -12, 0.35f, 0.75f, 5.5f),
        "fir" => new(PlantShape.Spire, "spruce", "fir-spray", 0.12f, 0.017f, 44, -4, 0.25f, 0.7f, 6.0f),
        "live-oak" => new(PlantShape.Spreading, "oak", "oak-small", 0.2f, 0.045f, 6, 12, 0.25f, 1.6f, 4.5f, Crown: new(CrownVolume.Dome, 750, 22, 0.5f, 0.04f, 4)),
        "oak" => new(PlantShape.Broadleaf, "oak", "broadleaf", 0.3f, 0.024f, 18, 42, 0.1f, 1.4f, 4.2f, Crown: new(CrownVolume.Ovoid, 700, 16, 0.45f, 0.0f, 3)),
        "maple" => new(PlantShape.Broadleaf, "maple", "broadleaf", 0.34f, 0.02f, 22, 52, 0.05f, 1.35f, 4.4f, Crown: new(CrownVolume.Ovoid, 700, 13, 0.35f, -0.04f, 3)),
        "tropical-emergent" => new(PlantShape.Umbrella, "smooth", "broadleaf-large", 0.6f, 0.025f, 6, 40, 0.0f, 1.6f, 3.6f, Crown: new(CrownVolume.Umbrella, 650, 12, 0.6f, 0.0f, 3)),
        "tropical-understory" => new(PlantShape.Broadleaf, "smooth", "broadleaf-large", 0.35f, 0.02f, 14, 48, 0.15f, 1.4f, 4.0f, Crown: new(CrownVolume.Ovoid, 500, 10, 0.4f, 0.05f, 3)),
        "acacia" => new(PlantShape.Umbrella, "oak", "leaflet", 0.4f, 0.03f, 5, 48, 0.0f, 1.2f, 5.0f, Crown: new(CrownVolume.Umbrella, 550, 9, 0.5f, 0.0f, 3)),
        "mangrove" => new(PlantShape.Mangrove, "smooth", "myrtle", 0.3f, 0.03f, 7, 35, 0.1f, 1.1f, 5.0f, Crown: new(CrownVolume.Dome, 550, 14, 0.5f, 0.05f, 3)),
        "scrub-oak" => new(PlantShape.Shrub, "shrub", "oak-small", 0.15f, 0.03f, 6, 40, 0.15f, 0.5f, 6.5f, 5, new(CrownVolume.Bush, 260, 6, 0.4f, 0.0f, 2)),
        "wax-myrtle" => new(PlantShape.Shrub, "shrub", "myrtle", 0.2f, 0.025f, 6, 45, 0.1f, 0.55f, 6.5f, 6, new(CrownVolume.Bush, 260, 6, 0.4f, -0.05f, 2)),
        "hazel" => new(PlantShape.Shrub, "shrub", "broadleaf", 0.15f, 0.02f, 6, 50, 0.15f, 0.6f, 6.0f, 7, new(CrownVolume.Bush, 280, 7, 0.35f, -0.08f, 2)),
        "thornbush" => new(PlantShape.Shrub, "shrub", "thorn", 0.1f, 0.025f, 7, 38, 0.05f, 0.5f, 6.0f, 5, new(CrownVolume.Bush, 240, 6, 0.4f, 0.0f, 2)),
        "dwarf-shrub" => new(PlantShape.Shrub, "shrub", "dwarf", 0.05f, 0.03f, 5, 30, 0.1f, 0.26f, 8.0f, 6, new(CrownVolume.Bush, 160, 5, 0.4f, 0.0f, 2)),
        "cabbage-palm" => new(PlantShape.Palm, "palm", "palm-fan", 0.9f, 0.022f, 44, 30, 0.35f, 1.0f, 0),
        "saw-palmetto" => new(PlantShape.Palmetto, "palm", "palmetto", 0, 0.03f, 12, 55, 0.2f, 0.55f, 0),
        "sawgrass" => new(PlantShape.Grass, "", "saw", 0, 0, 12, 10, 0.25f, 0.025f, 0),
        "bunch-grass" => new(PlantShape.Grass, "", "wire", 0, 0, 22, 22, 0.45f, 0.012f, 0),
        "meadow-grass" => new(PlantShape.Grass, "", "meadow", 0, 0, 16, 18, 0.4f, 0.022f, 0),
        "dry-grass" => new(PlantShape.Grass, "", "dry", 0, 0, 44, 24, 0.5f, 0.009f, 0),
        "yucca" => new(PlantShape.Grass, "", "yucca", 0, 0, 64, 40, 0.06f, 0.026f, 0, FanDeg: 38),
        "sedge" => new(PlantShape.Grass, "", "sedge", 0, 0, 16, 28, 0.6f, 0.014f, 0),
        "corn" => new(PlantShape.Corn, "stalk", "corn", 0, 0.012f, 10, 50, 0.5f, 0.08f, 0),
        "wheat" => new(PlantShape.Wheat, "", "wheat", 0, 0, 26, 6, 0.05f, 0.008f, 0),
        _ => throw new InvalidDataException($"Unknown plant form '{name}'."),

    };

}

// Trees, palms, shrubs and grasses: tube skeletons with textured foliage cards, or blade strips for grasses.
public sealed class Botanical {

    private readonly MeshBuilder _mesh = new();
    private readonly Random _random;
    private readonly PlantForm _form;
    private readonly float _height;
    private readonly float _width;
    private readonly bool _low;

    private int _bark = -1;
    private int _foliage = -1;
    private int _deadFoliage = -1;
    private int _blade = -1;

    private Botanical(Recipe recipe) {

        _form = PlantForm.Get(recipe.Pattern);
        _random = new Random(recipe.Seed);
        _height = (float)recipe.Length;
        _width = (float)(recipe.Diameter > 0 ? recipe.Diameter : recipe.Length * 0.6);
        _low = recipe.Lod > 0;

    }

    public static ModelData Build(Recipe recipe) {

        var plant = new Botanical(recipe);

        plant.Grow();

        return plant._mesh.Build(recipe.Output);

    }

    private void Grow() {

        if (_form.Crown is not null) {

            Colonized(_form.Crown);

            if (_form.Shape == PlantShape.Mangrove) {

                PropRoots(_height * _form.TrunkRatio);

            }

            return;

        }

        switch (_form.Shape) {

            case PlantShape.Grass:
                Grass();
                break;

            case PlantShape.Wheat:
                Wheat();
                break;

            case PlantShape.Corn:
                Corn();
                break;

            case PlantShape.Palm:
                Palm();
                break;

            case PlantShape.Palmetto:
                Palmetto();
                break;

            default:
                Whorled(float3.Zero, _height, _width);
                break;

        }

    }

    private int Bark {

        get {

            if (_bark < 0) {

                var (color, normal) = PlantTextures.Bark(_form.Bark);

                _bark = _mesh.AddMaterial(new MaterialData {

                    Name = "bark_" + _form.Bark,
                    BaseColorTexture = _mesh.AddTexture(color),
                    NormalTexture = _mesh.AddTexture(normal),
                    Metallic = 0,
                    Roughness = 0.92f,

                });

            }

            return _bark;

        }

    }

    private int Foliage => _foliage >= 0 ? _foliage : _foliage = FoliageMaterial(_form.Foliage);

    private int DeadFoliage => _deadFoliage >= 0 ? _deadFoliage : _deadFoliage = FoliageMaterial("palm-fan-dead");

    private int FoliageMaterial(string style) {

        return _mesh.AddMaterial(new MaterialData {

            Name = "foliage_" + style,
            BaseColorTexture = _mesh.AddTexture(PlantTextures.Foliage(style)),
            Metallic = 0,
            Roughness = 0.8f,
            AlphaMode = AlphaMode.Mask,
            AlphaCutoff = 0.4f,
            DoubleSided = true,

        });

    }

    private int Blade {

        get {

            if (_blade < 0) {

                _blade = _mesh.AddMaterial(new MaterialData {

                    Name = "blade_" + _form.Foliage,
                    BaseColorTexture = _mesh.AddTexture(PlantTextures.Blade(_form.Foliage)),
                    Metallic = 0,
                    Roughness = 0.75f,
                    DoubleSided = true,

                });

            }

            return _blade;

        }

    }

    private float Next(float min, float max) => min + (max - min) * _random.NextSingle();

    private float3 RandomUnit() {

        var z = Next(-1, 1);
        var angle = Next(0, MathF.Tau);
        var r = MathF.Sqrt(1 - z * z);

        return new float3(r * MathF.Cos(angle), z, r * MathF.Sin(angle));

    }

    // Trunk to the top with branches in whorls; the crown envelope sets how far each reaches.
    private void Whorled(float3 foot, float height, float width) {

        var trunkRadius = height * _form.TrunkRatio;
        var lean = new float3(Next(-1, 1), 0, Next(-1, 1)) * height * 0.025f;
        var trunk = Path(foot - float3.UnitY * 0.4f, float3.UnitY * (height + 0.4f) + lean, _low ? 5 : 9, height * 0.012f);

        Tube(trunk, t => trunkRadius * Taper(t), _low ? 5 : 9);

        var count = _low ? Math.Max(4, _form.Branches * 2 / 5) : _form.Branches;
        var start = _form.CrownStart;

        for (var b = 0; b < count; b++) {

            var t = start + (1 - start) * (b + Next(0.2f, 0.8f)) / count;
            var envelope = Envelope(_form.Shape, (t - start) / (1 - start));
            var reach = width * 0.5f * envelope * Next(0.8f, 1.1f);

            if (reach < 0.15f) {

                continue;

            }

            var origin = Sample(trunk, t);
            var azimuth = b * 2.39996f + Next(-0.3f, 0.3f);
            var pitch = (_form.PitchDeg + Next(-8, 8)) * MathF.PI / 180;
            var direction = new float3(MathF.Cos(azimuth) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Sin(azimuth) * MathF.Cos(pitch));

            Branch(origin, direction, reach / MathF.Max(MathF.Cos(pitch), 0.3f), trunkRadius * Taper(t) * 0.55f, _form.Shape == PlantShape.Broadleaf && !_low ? 1 : 0);

        }

        // A leader tuft or spray keeps the crown from ending in a bare tip.
        var top = trunk[^1];

        for (var c = 0; c < (_low ? 2 : 4); c++) {

            Card(top - float3.UnitY * _form.CardSize * 0.4f, float3.Normalize(float3.UnitY + RandomUnit() * 0.6f), _form.CardSize * 0.9f);

        }

    }

    // A trunk, then limbs grown toward points scattered through the crown, with bark down to twig size and leaf clumps at every tip.
    private void Colonized(CrownForm crown) {

        // Both mesh levels grow the same skeleton, so they share a silhouette; only meshing differs.
        var segment = Math.Clamp(MathF.Max(_height, _width) * 0.022f, 0.06f, 0.55f);
        var seeds = Seeds(crown, segment);
        var nodes = CrownSkeleton.Grow(_random, seeds, Attractors(crown), segment, crown.Tropism);
        var thickest = 0f;

        foreach (var node in nodes) {

            if (node.Parent < 0) {

                thickest = MathF.Max(thickest, node.Radius);

            }

        }

        var scale = _height * _form.TrunkRatio / MathF.Max(thickest, 1e-4f);
        var meshing = new Random(_random.Next() ^ (_low ? 0x2F6B : 0x51D3));
        var minRadius = MathF.Min(_low ? 0.09f : 0.026f, _height * _form.TrunkRatio * 0.5f);

        for (var i = 0; i < nodes.Count; i++) {

            var node = nodes[i];

            // A limb starts at a root or wherever it leaves its parent's main line.
            if (node.Parent >= 0 && nodes[node.Parent].Primary == i || node.Radius * scale < minRadius) {

                continue;

            }

            var points = new List<float3>();
            var radii = new List<float>();

            if (node.Parent >= 0) {

                points.Add(nodes[node.Parent].Position);
                radii.Add(node.Radius * scale);

            }

            var thin = node.Radius * scale < (_low ? 0.16f : 0.08f);
            var step = 0;

            for (var at = i; at >= 0 && nodes[at].Radius * scale >= minRadius * 0.7f; at = nodes[at].Primary, step++) {

                var next = nodes[at].Primary;
                var last = next < 0 || nodes[next].Radius * scale < minRadius * 0.7f;

                // Thin limbs bend gently, so every other node is enough.
                if (thin && step % 2 == 1 && !last) {

                    continue;

                }

                var position = nodes[at].Position;
                var flare = 1 + 0.45f * MathF.Max(0, 1 - (position.Y + 0.4f) / 1.2f);

                points.Add(position);
                radii.Add(nodes[at].Radius * scale * (nodes[at].Trunk ? flare : 1));

            }

            if (points.Count >= 2) {

                var radius = radii[0];
                var sides = radius > 0.2f ? (_low ? 6 : 10) : radius > 0.07f ? (_low ? 4 : 7) : radius > 0.03f ? (_low ? 3 : 5) : 3;

                Tube(points, t => radii[(int)MathF.Round(t * (radii.Count - 1))], sides);

            }

        }

        // The far level clothes every other tip with fewer, larger cards over about the same leaf area.
        var size = _form.CardSize * (_low ? 1.8f : 1);
        var cards = _low ? 2 : crown.ClumpCards;
        var flat = crown.Volume == CrownVolume.Umbrella;
        var tips = 0;

        foreach (var tip in nodes) {

            if (tip.Trunk || tip.Children > 0 || _low && tips++ % 2 == 1) {

                continue;

            }

            // Leaves clothe the last few nodes of each twig, thickest at the tip.
            var node = tip;

            for (var back = 0; back < (_low ? 1 : 3) && !node.Trunk; back++) {

                var count = back == 0 ? cards : 1;

                for (var c = 0; c < count; c++) {

                    var offset = new float3(meshing.NextSingle() - 0.5f, meshing.NextSingle() - 0.5f, meshing.NextSingle() - 0.5f) * size * 0.5f;
                    var spread = flat ? float3.UnitY * 1.2f : new float3(meshing.NextSingle() - 0.5f, meshing.NextSingle() - 0.5f, meshing.NextSingle() - 0.5f) * 1.6f;
                    var up = float3.NormalizeOrZero(node.Direction * 0.7f + spread + float3.UnitY * 0.35f);

                    Card(node.Position + offset, up, size * (0.8f + 0.4f * meshing.NextSingle()), flat, node.Position - node.Direction * size * 0.5f);

                }

                node = nodes[node.Parent];

            }

        }

    }

    // The trunk, or a shrub's stems, as chains of nodes for the crown to grow from.
    private List<CrownNode> Seeds(CrownForm crown, float segment) {

        var nodes = new List<CrownNode>();
        var crownBase = _height * _form.CrownStart;
        var stems = crown.Volume == CrownVolume.Bush ? _form.Stems : 1;

        var top = crown.Volume switch {

            CrownVolume.Columnar => _height * 0.9f,
            CrownVolume.Ovoid => crownBase + (_height - crownBase) * 0.3f,
            CrownVolume.Umbrella => crownBase + (_height - crownBase) * 0.1f,
            CrownVolume.Bush => _height * 0.25f,
            _ => crownBase,

        };

        for (var s = 0; s < stems; s++) {

            var angle = s * 2.39996f;
            var foot = stems > 1 ? new float3(MathF.Cos(angle), 0, MathF.Sin(angle)) * _width * 0.1f * Next(0.2f, 1) : float3.Zero;
            var lean = new float3(Next(-1, 1), 0, Next(-1, 1)) * top * (stems > 1 ? 0.3f : 0.03f) + foot;
            var length = top + 0.4f;
            var path = Path(foot - float3.UnitY * 0.4f, float3.UnitY * length + lean, Math.Max(2, (int)MathF.Ceiling(length / segment)), top * 0.012f);

            for (var i = 0; i < path.Count; i++) {

                var direction = float3.NormalizeOrZero(path[Math.Min(i + 1, path.Count - 1)] - path[Math.Max(i - 1, 0)]);

                nodes.Add(new CrownNode { Position = path[i], Direction = direction, Parent = i == 0 ? -1 : nodes.Count - 1, Primary = -1, Trunk = true });

            }

        }

        return nodes;

    }

    // Growth points through the crown volume, bunched into lumps and thicker toward the outside, where the leaves are.
    private List<float3> Attractors(CrownForm crown) {

        var crownBase = _height * _form.CrownStart;
        var depth = _height - crownBase;
        var radius = _width * 0.5f;
        var phase = new float3(Next(0, MathF.Tau), Next(0, MathF.Tau), Next(0, MathF.Tau));

        // Normalised distance from the crown's middle: 1 on its surface, with a few lobes so no two crowns share an outline.
        float Distance(float3 p) {

            var azimuth = MathF.Atan2(p.Z, p.X);
            var lobes = 1 + 0.12f * MathF.Sin(2 * azimuth + phase.X) + 0.08f * MathF.Sin(3 * azimuth + phase.Y) + 0.06f * MathF.Sin(5 * azimuth + phase.Z);
            var across = MathF.Sqrt(p.X * p.X + p.Z * p.Z) / (radius * lobes);

            switch (crown.Volume) {

                case CrownVolume.Dome: {

                    var middle = crownBase + depth * 0.22f;
                    var dy = p.Y - middle;

                    return p.Y < crownBase ? 2 : MathF.Sqrt(across * across + MathF.Pow(dy / (dy > 0 ? _height - middle : middle - crownBase + 0.5f), 2));

                }

                case CrownVolume.Umbrella: {

                    var middle = _height - depth * 0.35f;
                    var dy = p.Y - middle;

                    return MathF.Sqrt(MathF.Pow(across, 2.5f) + MathF.Pow(dy / (dy > 0 ? _height - middle : (middle - crownBase) * 0.6f), 2));

                }

                case CrownVolume.Columnar: {

                    var middle = crownBase + depth * 0.5f;
                    var dy = (p.Y - middle) / (depth * 0.5f);

                    return MathF.Sqrt(across * across + (dy > 0 ? MathF.Pow(dy, 4) : dy * dy));

                }

                case CrownVolume.Bush: {

                    var dy = (p.Y - _height * 0.45f) / (_height * 0.55f);

                    return p.Y < _height * 0.06f ? 2 : MathF.Sqrt(across * across + dy * dy);

                }

                default: {

                    var middle = crownBase + depth * 0.5f;
                    var dy = (p.Y - middle) / (depth * (p.Y < middle ? 0.45f : 0.5f));

                    return MathF.Sqrt(across * across + dy * dy);

                }

            }

        }

        var low = crown.Volume == CrownVolume.Bush ? 0 : crownBase;
        var puffRadius = 0.32f * MathF.Max(radius, depth * 0.5f);
        var puffs = new List<float3>();

        for (var tries = 0; puffs.Count < crown.Puffs && tries < 10000; tries++) {

            var p = new float3(Next(-radius, radius), Next(low, _height), Next(-radius, radius));

            if (Distance(p) < 0.85f) {

                puffs.Add(p);

            }

        }

        var points = new List<float3>(crown.Attractors);

        for (var tries = 0; points.Count < crown.Attractors && tries < 400000; tries++) {

            float3 p;

            if (puffs.Count > 0 && _random.NextSingle() < crown.PuffShare) {

                var u = _random.NextSingle();

                p = puffs[_random.Next(puffs.Count)] + RandomUnit() * puffRadius * MathF.Cbrt(u);

            }
            else {

                p = new float3(Next(-radius, radius), Next(low, _height), Next(-radius, radius));

            }

            var d = Distance(p);

            if (d <= 1 && _random.NextSingle() < 0.3f + 0.7f * d * d) {

                points.Add(p);

            }

        }

        return points;

    }

    private void PropRoots(float trunkRadius) {

        var roots = _low ? 5 : 11;

        for (var r = 0; r < roots; r++) {

            var azimuth = r * MathF.Tau / roots + Next(-0.2f, 0.2f);
            var outward = new float3(MathF.Cos(azimuth), 0, MathF.Sin(azimuth));
            var start = new float3(0, _height * _form.CrownStart * Next(0.4f, 0.9f), 0) + outward * trunkRadius;
            var foot = outward * Next(1.0f, 2.2f) - float3.UnitY * 0.3f;
            var points = new List<float3>();

            for (var i = 0; i <= 6; i++) {

                var s = i / 6f;

                points.Add(float3.Lerp(start, foot, s) + float3.UnitY * MathF.Sin(s * MathF.PI) * 0.6f);

            }

            Tube(points, _ => trunkRadius * 0.28f, _low ? 3 : 5);

        }

    }

    private void Branch(float3 origin, float3 direction, float length, float radius, int depth) {

        var end = direction * length;

        // Gravity bends branches over; spire branches turn up again at their tips.
        var path = Path(origin, end, _low ? 3 : 5, length * 0.04f);

        for (var i = 1; i < path.Count; i++) {

            var s = (float)i / (path.Count - 1);
            var sag = -_form.Droop * length * s * s;

            if (_form.Shape is PlantShape.Spire or PlantShape.Pine) {

                sag += length * 0.18f * MathF.Pow(s, 3);

            }

            path[i] += float3.UnitY * sag;

        }

        if (!_low || radius > 0.04f) {

            Tube(path, t => MathF.Max(radius * (1 - 0.8f * t), 0.006f), _low ? 3 : radius > 0.05f ? 5 : 4);

        }

        if (depth > 0) {

            var twigs = 4;

            for (var t = 0; t < twigs; t++) {

                var at = 0.35f + 0.6f * (t + Next(0.1f, 0.9f)) / twigs;
                var twigDirection = float3.Normalize(direction + RandomUnit() * 0.9f + float3.UnitY * 0.3f);

                Branch(Sample(path, at), twigDirection, length * Next(0.3f, 0.45f), radius * 0.45f, depth - 1);

            }

            return;

        }

        Foliate(path, _form.Shape == PlantShape.Pine ? 0.4f : 0.2f, flat: false);

    }

    // Cards along the outer part of a branch; pines bunch theirs at the tips.
    private void Foliate(List<float3> path, float from, bool flat) {

        var length = PathLength(path);
        var size = _form.CardSize * (_low ? 1.3f : 1);
        var cards = Math.Max(1, (int)MathF.Round(length * (1 - from) * _form.CardsPerMetre * (_low ? 0.55f : 1)));

        for (var c = 0; c < cards; c++) {

            var t = from + (1 - from) * (c + Next(0.1f, 0.9f)) / cards;
            var at = Sample(path, t);
            var tangent = float3.NormalizeOrZero(Sample(path, MathF.Min(t + 0.05f, 1)) - Sample(path, MathF.Max(t - 0.05f, 0)));
            var spread = flat ? float3.UnitY * 1.4f : RandomUnit() * 0.9f;
            var up = float3.NormalizeOrZero(tangent + spread + float3.UnitY * 0.25f);

            Card(at, up, size * Next(0.8f, 1.15f), flat);

        }

        Card(path[^1], float3.NormalizeOrZero(path[^1] - path[^2] + float3.UnitY * 0.3f), size, flat);

    }

    // A foliage card standing on its base point; flat cards lie closer to horizontal, like an acacia's layered crown.
    // With a clump centre, normals fan out from it, so each clump has a lit and a shaded side within the crown.
    private void Card(float3 at, float3 up, float size, bool flat = false, float3? clump = null) {

        if (up == float3.Zero) {

            up = float3.UnitY;

        }

        var helper = flat ? float3.UnitY : RandomUnit();
        var right = float3.NormalizeOrZero(float3.Cross(up, helper));

        if (right == float3.Zero) {

            right = float3.NormalizeOrZero(float3.Cross(up, float3.UnitX));

        }

        var half = right * size * 0.5f;
        var length = up * size;
        var a = at - half - up * size * 0.1f;
        var b = at + half - up * size * 0.1f;

        CardQuad(a, b, b + length, a + length, clump);

        // A second card across the first keeps the clump from vanishing edge-on.
        var across = float3.NormalizeOrZero(float3.Cross(up, right)) * size * 0.5f;
        var c = at - across - up * size * 0.1f;
        var d = at + across - up * size * 0.1f;

        CardQuad(c, d, d + length, c + length, clump);

    }

    private void CardQuad(float3 a, float3 b, float3 c, float3 d, float3? clump) {

        if (clump is not { } center) {

            _mesh.Quad(a, b, c, d, Foliage, 1, 0);

            return;

        }

        var plane = float3.NormalizeOrZero(float3.Cross(b - a, d - a));
        var first = _mesh.Vertex(new MeshVertex(a, Fan(a), new float2(0, 1)));

        _mesh.Vertex(new MeshVertex(b, Fan(b), new float2(1, 1)));
        _mesh.Vertex(new MeshVertex(c, Fan(c), new float2(1, 0)));
        _mesh.Vertex(new MeshVertex(d, Fan(d), new float2(0, 0)));
        _mesh.Triangle(first, first + 1, first + 2, Foliage);
        _mesh.Triangle(first, first + 2, first + 3, Foliage);

        float3 Fan(float3 p) {

            var outward = float3.NormalizeOrZero(p - center);

            return outward == float3.Zero ? plane : outward;

        }

    }

    private void Palm() {

        var trunkRadius = _height * _form.TrunkRatio;
        var bend = new float3(Next(-1, 1), 0, Next(-1, 1)) * _height * 0.08f;
        var trunk = new List<float3>();
        var segments = _low ? 5 : 10;

        for (var i = 0; i <= segments; i++) {

            var s = (float)i / segments;

            trunk.Add(new float3(0, -0.3f + (_height + 0.3f) * s, 0) + bend * s * s);

        }

        Tube(trunk, t => trunkRadius * (t < 0.06f ? 1.4f - t * 6 : t > 0.88f ? 1.0f + (t - 0.88f) * 3 : 1.0f), _low ? 6 : 10);

        var crown = trunk[^1];
        var fronds = _low ? _form.Branches * 9 / 20 : _form.Branches;
        var size = _form.CardSize * _height / 10 + 0.8f;

        // Young fronds stand up from the bud, older ones arch out and hang, so the head fills out into a ball.
        for (var f = 0; f < fronds; f++) {

            var azimuth = f * 2.39996f + Next(-0.15f, 0.15f);
            var outward = new float3(MathF.Cos(azimuth), 0, MathF.Sin(azimuth));
            var age = (f + Next(0, 1)) / fronds;
            var elevation = (75 - 125 * MathF.Pow(age, 0.85f)) * MathF.PI / 180;
            var direction = outward * MathF.Cos(elevation) + float3.UnitY * MathF.Sin(elevation);
            var petiole = size * Next(0.75f, 1.05f);
            var sag = _form.Droop * petiole * (0.3f + 0.7f * age);
            var path = new List<float3>();

            for (var i = 0; i <= 4; i++) {

                var s = i / 4f;

                path.Add(crown + direction * petiole * s - float3.UnitY * sag * s * s);

            }

            if (!_low) {

                Tube(path, t => 0.03f * (1 - 0.5f * t), 3);

            }

            var axis = float3.NormalizeOrZero(path[^1] - path[^2]);

            FoldedFan(path[^1], axis, size * Next(0.85f, 1.1f), 0.32f + 0.25f * age, 0.24f, Foliage);

        }

        // A skirt of dead fronds hangs under the living crown.
        for (var d = 0; d < (_low ? 3 : 8); d++) {

            var azimuth = d * 2.1f + Next(0, 1);
            var outward = new float3(MathF.Cos(azimuth), 0, MathF.Sin(azimuth));
            var down = float3.Normalize(-float3.UnitY + outward * Next(0.25f, 0.5f));

            FoldedFan(crown + outward * trunkRadius * 1.3f - float3.UnitY * Next(0.1f, 0.5f), down, size * 0.75f, 0.1f, 0.3f, DeadFoliage);

        }

    }

    private void Palmetto() {

        var fronds = _low ? _form.Branches * 3 / 5 : _form.Branches;
        var origin = new float3(Next(-0.1f, 0.1f), 0.05f, Next(-0.1f, 0.1f));

        for (var f = 0; f < fronds; f++) {

            var azimuth = f * 2.39996f + Next(-0.2f, 0.2f);
            var outward = new float3(MathF.Cos(azimuth), 0, MathF.Sin(azimuth));
            var pitch = (_form.PitchDeg + Next(-20, 20)) * MathF.PI / 180;
            var direction = float3.Normalize(outward * MathF.Cos(pitch) + float3.UnitY * MathF.Sin(pitch));
            var petiole = _height * Next(0.4f, 0.65f);
            var end = origin + direction * petiole;

            if (!_low) {

                Tube([origin, (origin + end) * 0.5f, end], t => 0.014f * (1 - 0.4f * t), 3);

            }

            FoldedFan(end, float3.Normalize(direction + float3.UnitY * 0.25f), _width * 0.45f * Next(0.8f, 1.05f), 0.12f, 0.12f, Foliage);

        }

    }

    // A palm leaf as a pleated fan that folds up along its rib and droops toward its tips, mapped onto the fan texture.
    private void FoldedFan(float3 at, float3 axis, float size, float droop, float fold, int material) {

        var side = float3.NormalizeOrZero(float3.Cross(axis, float3.UnitY));

        if (side == float3.Zero) {

            side = float3.NormalizeOrZero(float3.Cross(axis, float3.UnitX));

        }

        var normal = float3.Normalize(float3.Cross(side, axis));

        if (normal.Y < 0) {

            normal = -normal;

        }

        var spokes = _low ? 6 : 14;
        var rings = _low ? 2 : 4;
        var first = 0u;

        for (var k = 0; k <= spokes; k++) {

            var t = (float)k / spokes;

            // Same angles as PlantTextures.Fan, measured from the rib instead of the texture's x axis.
            var textureAngle = -MathF.PI * (0.06f + 0.88f * t);
            var angle = (0.5f - t) * 0.88f * MathF.PI;
            var spread = axis * MathF.Cos(angle) + side * MathF.Sin(angle);
            var pleat = _low ? 0 : (k % 2 == 0 ? 1 : -1) * 0.035f;

            for (var j = 0; j <= rings; j++) {

                var r = 0.06f + 0.94f * j / rings;
                var lift = fold * MathF.Abs(MathF.Sin(angle)) * r + pleat * r;
                var sag = droop * r * r * (0.45f + 0.55f * MathF.Cos(angle));
                var position = at + spread * size * r + normal * size * lift - float3.UnitY * size * sag;
                var uv = new float2(0.5f, 0.98f) + new float2(MathF.Cos(textureAngle), MathF.Sin(textureAngle)) * 0.5f * r;
                var index = _mesh.Vertex(new MeshVertex(position, normal, uv));

                if (k == 0 && j == 0) {

                    first = index;

                }

            }

        }

        for (var k = 0; k < spokes; k++) {

            for (var j = 0; j < rings; j++) {

                var a = first + (uint)(k * (rings + 1) + j);
                var b = a + (uint)(rings + 1);

                _mesh.Triangle(a, b, b + 1, material);
                _mesh.Triangle(a, b + 1, a + 1, material);

            }

        }

    }

    private void Grass() {

        var blades = _low ? _form.Branches / 2 : _form.Branches;

        for (var b = 0; b < blades; b++) {

            var angle = Next(0, MathF.Tau);
            var foot = new float3(MathF.Cos(angle), 0, MathF.Sin(angle)) * _width * 0.5f * MathF.Sqrt(_random.NextSingle());
            var outward = float3.NormalizeOrZero(foot + new float3(Next(-0.3f, 0.3f), 0, Next(-0.3f, 0.3f)));
            var tilt = (_form.PitchDeg + Next(-8, 14) + (_form.FanDeg > 0 ? Next(-_form.FanDeg, _form.FanDeg) : 0)) * MathF.PI / 180;

            BladeStrip(foot - float3.UnitY * 0.03f, outward, tilt, _height * Next(0.55f, 1.0f), _form.CardSize * Next(0.7f, 1.2f), _form.Droop, 3);

        }

    }

    private void Wheat() {

        var stems = _low ? _form.Branches / 2 : _form.Branches;

        for (var s = 0; s < stems; s++) {

            var angle = Next(0, MathF.Tau);
            var foot = new float3(MathF.Cos(angle), 0, MathF.Sin(angle)) * _width * 0.5f * MathF.Sqrt(_random.NextSingle());
            var outward = float3.NormalizeOrZero(foot + new float3(0.01f, 0, 0));
            var height = _height * Next(0.85f, 1.05f);

            BladeStrip(foot, outward, Next(0, 6) * MathF.PI / 180, height, _form.CardSize, 0.05f, 2);

            // The ear: a narrow plate at the top of the stem.
            var ear = foot + outward * height * 0.02f + float3.UnitY * height;
            var side = float3.Normalize(float3.Cross(float3.UnitY, outward + new float3(0, 0, 0.01f)));

            _mesh.Quad(ear - side * 0.008f, ear + side * 0.008f, ear + side * 0.008f + float3.UnitY * 0.09f, ear - side * 0.008f + float3.UnitY * 0.09f, Blade, 0.05f, 0);

        }

    }

    private void Corn() {

        var stalk = new List<float3> { new(0, -0.1f, 0), new(0, _height * 0.5f, 0), new(Next(-0.03f, 0.03f), _height, Next(-0.03f, 0.03f)) };

        Tube(stalk, t => 0.022f * (1 - 0.5f * t), _low ? 3 : 5);

        var leaves = _low ? _form.Branches / 2 : _form.Branches;

        for (var l = 0; l < leaves; l++) {

            var y = _height * (0.18f + 0.7f * l / leaves);
            var azimuth = l * MathF.PI + Next(-0.4f, 0.4f);
            var outward = new float3(MathF.Cos(azimuth), 0, MathF.Sin(azimuth));

            BladeStrip(new float3(0, y, 0), outward, _form.PitchDeg * MathF.PI / 180, _height * Next(0.35f, 0.45f), _form.CardSize, _form.Droop, 4);

        }

    }

    // A tapering strip that leans outward and droops along its length.
    private void BladeStrip(float3 foot, float3 outward, float tilt, float length, float width, float droop, int segments) {

        var side = float3.NormalizeOrZero(float3.Cross(float3.UnitY, outward));

        if (side == float3.Zero) {

            side = float3.UnitX;

        }

        var rows = new List<(float3 Center, float3 Normal)>();
        var position = foot;
        var direction = float3.Normalize(float3.UnitY * MathF.Cos(tilt) + outward * MathF.Sin(tilt));

        for (var i = 0; i <= segments; i++) {

            var normal = float3.NormalizeOrZero(float3.Cross(side, direction));

            rows.Add((position, normal));
            position += direction * length / segments;
            direction = float3.Normalize(direction + outward * droop / segments - float3.UnitY * droop * 0.6f / segments);

        }

        var previous = default((uint L, uint R));

        for (var i = 0; i <= segments; i++) {

            var s = (float)i / segments;
            var half = width * 0.5f * (1 - s * 0.85f);
            var (center, normal) = rows[i];
            var left = _mesh.Vertex(new MeshVertex(center - side * half, normal, new float2(0, 1 - s)));
            var right = _mesh.Vertex(new MeshVertex(center + side * half, normal, new float2(1, 1 - s)));

            if (i > 0) {

                _mesh.Triangle(previous.L, previous.R, right, Blade);
                _mesh.Triangle(previous.L, right, left, Blade);

            }

            previous = (left, right);

        }

    }

    // Crown reach by relative height within the crown.
    private static float Envelope(PlantShape shape, float t) {

        t = Math.Clamp(t, 0, 1);

        return shape switch {

            PlantShape.Spire => MathF.Pow(1 - t, 1.05f) * 0.95f + 0.05f,
            PlantShape.Pine => MathF.Pow(MathF.Max(MathF.Sin(MathF.PI * MathF.Min(t * 1.1f, 1)), 0), 0.6f),
            _ => MathF.Sqrt(MathF.Max(0, 1 - (2 * t - 0.85f) * (2 * t - 0.85f) / 1.3f)),

        };

    }

    private static float Taper(float t) => t < 0.04f ? 1.35f - t * 8.75f : 1.0f - 0.85f * t;

    // A wavering polyline from origin along offset.
    private List<float3> Path(float3 origin, float3 offset, int segments, float wobble) {

        var points = new List<float3>(segments + 1);
        var phase = Next(0, MathF.Tau);

        for (var i = 0; i <= segments; i++) {

            var s = (float)i / segments;
            var sway = new float3(MathF.Sin(phase + s * 5.1f), 0, MathF.Cos(phase * 1.3f + s * 4.3f)) * wobble * MathF.Sin(s * MathF.PI);

            points.Add(origin + offset * s + sway);

        }

        return points;

    }

    private static float PathLength(List<float3> path) {

        var length = 0f;

        for (var i = 1; i < path.Count; i++) {

            length += (path[i] - path[i - 1]).Length();

        }

        return length;

    }

    private static float3 Sample(List<float3> path, float t) {

        var f = Math.Clamp(t, 0, 1) * (path.Count - 1);
        var i = Math.Min((int)f, path.Count - 2);

        return float3.Lerp(path[i], path[i + 1], f - i);

    }

    // A closed tube along a polyline with parallel-transported rings; bark tiles about once per metre.
    private void Tube(List<float3> path, Func<float, float> radius, int sides) {

        var tangent = float3.NormalizeOrZero(path[1] - path[0]);
        var normal = float3.NormalizeOrZero(float3.Cross(tangent, MathF.Abs(tangent.Y) < 0.9f ? float3.UnitY : float3.UnitX));
        var rings = new List<uint>();
        var along = 0f;

        for (var i = 0; i < path.Count; i++) {

            var next = i + 1 < path.Count ? path[i + 1] - path[i] : path[i] - path[i - 1];
            var newTangent = float3.NormalizeOrZero(i == 0 ? next : (path[i] - path[i - 1]) + next);

            normal = float3.NormalizeOrZero(normal - newTangent * float3.Dot(normal, newTangent));

            if (normal == float3.Zero) {

                normal = float3.NormalizeOrZero(float3.Cross(newTangent, float3.UnitX));

            }

            tangent = newTangent;

            var binormal = float3.Cross(tangent, normal);
            var t = (float)i / (path.Count - 1);
            var r = radius(t);

            if (i > 0) {

                along += (path[i] - path[i - 1]).Length();

            }

            rings.Add((uint)0);

            var first = 0u;

            for (var s = 0; s <= sides; s++) {

                var angle = MathF.Tau * s / sides;
                var direction = normal * MathF.Cos(angle) + binormal * MathF.Sin(angle);
                var index = _mesh.Vertex(new MeshVertex(path[i] + direction * r, direction, new float2((float)s / sides, along)));

                if (s == 0) {

                    first = index;

                }

            }

            rings[^1] = first;

        }

        for (var i = 1; i < rings.Count; i++) {

            for (var s = 0; s < sides; s++) {

                var a = rings[i - 1] + (uint)s;
                var b = a + 1;
                var c = rings[i] + (uint)s;
                var d = c + 1;

                _mesh.Triangle(a, b, d, Bark);
                _mesh.Triangle(a, d, c, Bark);

            }

        }

    }

}
