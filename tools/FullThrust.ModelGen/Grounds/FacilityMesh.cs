using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen.Grounds;

public enum WallStyle { Metal, Concrete, Plaster, Open }

public enum RoofStyle { Flat, Gable, House }

// How a building looks: its walls and roof, whether it has windows, and the colour of its walls over the texture's.
public readonly record struct BuildingStyle(WallStyle Wall, RoofStyle Roof, bool Windows, float Storey, float3 Color, string? Set = null);

// Buildings, tanks and masts drawn from their outlines on a map, in a region's own axes. Everything reaches a few metres into the ground, as no ground is quite level.
public sealed partial class FacilityMesh {

    private const float Buried = 2.5f;
    private const float Parapet = 0.55f;

    private readonly MapPlane _plane;
    private readonly string _repository;
    private readonly Dictionary<string, int> _materials = [];
    private readonly Dictionary<string, MaterialData> _sets = [];

    public FacilityMesh(MapPlane plane, string repository) {

        _plane = plane;
        _repository = repository;

    }

    public MeshBuilder Mesh { get; } = new();

    // A texture set without its own colour, so that one serves for every paint: the material's colour is what it averages to.
    private int Painted(string set, float3 color, float roughness, float metallic) {

        var name = $"{set}-{(int)(color.X * 255):x2}{(int)(color.Y * 255):x2}{(int)(color.Z * 255):x2}";

        if (_materials.TryGetValue(name, out var index)) {

            return index;

        }

        if (!_sets.TryGetValue(set, out var data)) {

            _sets[set] = data = TextureSets.LoadNeutral(Mesh, set, Folder(set), 1024, set == Plate ? 0.3f : 1);

        }

        return _materials[name] = Mesh.AddMaterial(new MaterialData {

            Name = name,
            BaseColor = new float4(color / TextureSets.NeutralMean, 1),
            BaseColorTexture = data.BaseColorTexture,
            NormalTexture = data.NormalTexture,
            MetallicRoughnessTexture = data.MetallicRoughnessTexture,
            OcclusionTexture = data.OcclusionTexture,
            Roughness = roughness,
            Metallic = metallic,

        });

    }

    private int Plain(string name, float3 color, float roughness, float metallic = 0) {

        if (!_materials.TryGetValue(name, out var index)) {

            _materials[name] = index = Mesh.AddMaterial(new MaterialData { Name = name, BaseColor = new float4(color, 1), Roughness = roughness, Metallic = metallic });

        }

        return index;

    }

    private int Glass => Plain("glass", new float3(0.018f, 0.026f, 0.034f), 0.09f);

    private int Dark => Plain("door", new float3(0.16f, 0.17f, 0.18f), 0.55f);

    private int Steel => Plain("steel", new float3(0.42f, 0.43f, 0.43f), 0.45f, 0.35f);

    private int White => Painted(Plate, new float3(0.56f, 0.56f, 0.54f), 1, 0);

    // Painted plate of tanks, whose sheets under a dark coat vary more than white ones do.
    private const string Plate = "blue_metal_plate";
    private const float WhiteTile = 6;

    // Sheeting of metal walls, each building its own.
    private static readonly string[] Sheets = ["box_profile_metal_sheet", "corrugated_iron_03", "CorrugatedSteel007A"];

    private int Wall(in BuildingStyle style) => style.Wall switch {

        _ when style.Set is { } set => Painted(set, style.Color, 1, 0),
        WallStyle.Metal => Painted("box_profile_metal_sheet", style.Color, 1, 0),
        WallStyle.Concrete => Painted("concrete_wall_008", style.Color, 1, 0),
        _ => Painted("white_stucco_02", style.Color, 1, 0),

    };

    private static float WallTile(WallStyle wall) => wall switch { WallStyle.Metal => 2, WallStyle.Concrete => 2.7f, _ => 1.8f };

    // Walls round an outline from its foot up, with whatever kind of roof fits it.
    public void Building(long id, float2[] outline, double ground, float height, BuildingStyle style, float from = 0, GroundBuilding? known = null) {

        var ring = Turned(outline);

        if (ring.Length < 3 || height - from < 0.5f) {

            return;

        }

        var random = new Random((int)(id % int.MaxValue));
        var (corners, filled) = Box(ring);
        var gabled = style.Roof != RoofStyle.Flat && filled > 0.9f;

        if (gabled) {

            ring = corners;

        }

        if (known?.Vertical == true) {

            Vertical(ring, height, known, At);

            return;

        }

        if (style.Wall == WallStyle.Metal && style.Set is null) {

            style = style with { Set = Sheets[random.Next(Sheets.Length)] };

        }

        var wall = Wall(style);
        var tile = WallTile(style.Wall);
        var shift = (float)random.NextDouble() * 7;
        var pale = known is not null || random.Next(3) > 0;
        var roof = style.Roof == RoofStyle.House ? Painted("grey_roof_01", new float3(0.17f, 0.15f, 0.135f), 1, 0) : gabled ? wall : pale ? Painted("concrete_floor_worn_001", new float3(0.42f, 0.415f, 0.40f), 1, 0) : Set("bitumen");
        var low = from > 0 ? from : -Buried;
        var top = gabled || style.Wall == WallStyle.Open ? height : height + Parapet;
        var along = shift;

        float3 At(float2 p, float y) => _plane.Point(p, ground + y);

        bool Faced(float2 a, float2 b) => known?.Faces.Any(f => f.From < 0.1 && Looks(a, b, f.Bearing)) == true;

        if (style.Wall == WallStyle.Open) {

            foreach (var corner in ring) {

                Mesh.Strut(At(corner, -Buried), At(corner, height), 0.3f, Steel);

            }

        } else {

            for (var i = 0; i < ring.Length; i++) {

                var (a, b) = (ring[i], ring[(i + 1) % ring.Length]);
                var length = (b - a).Length();

                Sheet(At(a, low), At(b, low), At(b, top), At(a, top), wall, new float2(along, low) / tile, new float2(along + length, top) / tile);
                along += length;

                if (style.Windows && from == 0 && !Faced(a, b)) {

                    Windows(a, b, height, style.Storey, At, random);

                }

                if (style.Wall == WallStyle.Metal && from == 0) {

                    Flashings(a, b, top, style.Color, At);

                }

                if (known?.Trim is { } trim && !known.Faces.Any(f => f.Photo is not null && Looks(a, b, f.Bearing))) {

                    Trim(a, b, top, trim, At);

                }

                if (known is { Piers: > 0 }) {

                    Piers(a, b, top, (float)known.Piers, style.Color, At);

                }

                if (!gabled) {

                    // The parapet's inner side.
                    Sheet(At(b, height), At(a, height), At(a, top), At(b, top), wall, new float2(along - length, height) / tile, new float2(along, top) / tile);

                }

            }

        }

        Faces(ring, top, style.Color, known?.Faces ?? [], At);

        if (gabled) {

            Gable(ring, height, style.Roof == RoofStyle.House ? 0.42f : 0.11f, roof, wall, style.Roof == RoofStyle.House ? 8 : tile, At);
            Doors(ring, height, style, At, random, known);

            return;

        }

        foreach (var (a, b, c) in Triangles(ring)) {

            Flat(At(a, height), At(b, height), At(c, height), a, b, c, roof, 4);

            if (style.Wall == WallStyle.Open) {

                Flat(At(a, height - 0.3f), At(c, height - 0.3f), At(b, height - 0.3f), a, c, b, roof, 4);

            }

        }

        if (style.Wall != WallStyle.Open) {

            Clutter(ring, height, random, At);

            if (!style.Windows) {

                Doors(ring, height, style, At, random, known);

            }

        }

    }

    // Rows of windows, a storey each; a long front has them in bands.
    private void Windows(float2 a, float2 b, float height, float storey, Func<float2, float, float3> at, Random random) {

        const float Off = 0.05f;

        var length = (b - a).Length();

        if (length < 5) {

            return;

        }

        var along = (b - a) / length;
        var out2 = new float2(-along.Y, along.X) * Off;

        for (var floor = 0; (floor + 1) * storey <= height + 0.3f; floor++) {

            var (sill, head) = (floor * storey + 1.05f, floor * storey + 2.45f);

            if (length > 34) {

                Pane(a + along * 1.8f, b - along * 1.8f, (length - 3.6f) / PaneWidth);

                continue;

            }

            var count = (int)((length - 1.5f) / 3.1f);

            for (var i = 0; i < count; i++) {

                var middle = a + along * (length * (i + 0.5f) / count);

                Pane(middle - along * 0.7f, middle + along * 0.7f, 1);

            }

            // One storey of the photographed glazing, begun at any of its panes.
            void Pane(float2 from, float2 to, float panes) {

                var u = random.Next(GlazedPanes) / (float)GlazedPanes;
                var row = random.Next(GlazedStoreys);

                Sheet(at(from + out2, sill), at(to + out2, sill), at(to + out2, head), at(from + out2, head), Glazing, new float2(u, -(row + GlassTo) / GlazedStoreys), new float2(u + panes / GlazedPanes, -(row + GlassFrom) / GlazedStoreys));

            }

        }

    }

    // The large door of a hall on one end, and smaller ones along a side.
    private void Doors(float2[] ring, float height, BuildingStyle style, Func<float2, float, float3> at, Random random, GroundBuilding? known) {

        const float Off = 0.06f;

        if (style.Roof == RoofStyle.House || height < 2.8f) {

            return;

        }

        var walls = Enumerable.Range(0, ring.Length).Select(i => (A: ring[i], B: ring[(i + 1) % ring.Length])).OrderByDescending(w => (w.B - w.A).Length()).ToArray();
        var great = known?.Door is { } looks ? Side(ring, looks) : null;
        var hall = great is not null || height > 9 && walls.Length == 4;
        var side = great ?? (hall ? walls[2 + random.Next(2)] : walls[0]);

        if (hall) {

            var span = (side.B - side.A).Length();

            Door(side, span * 0.5f, MathF.Min(span * 0.74f, 34), height * 0.84f);
            side = walls[random.Next(2)];

        }

        var length = (side.B - side.A).Length();

        for (var x = 7f; x < length - 5; x += 14 + random.Next(9)) {

            if (random.Next(3) > 0) {

                Door(side, x, 4.2f, MathF.Min(4.4f, height * 0.7f));

            }

            Door(side, x + 4.4f, 1, 2.1f);

        }

        void Door((float2 A, float2 B) wall, float middle, float wide, float tall) {

            var along = float2.Normalize(wall.B - wall.A);
            var foot = wall.A + along * middle + new float2(-along.Y, along.X) * Off;

            Sheet(at(foot - along * wide / 2, 0), at(foot + along * wide / 2, 0), at(foot + along * wide / 2, tall), at(foot - along * wide / 2, tall), wide > 2 ? Painted("painted_metal_shutter", style.Color * 0.8f, 1, 0) : Dark, float2.Zero, new float2(wide, tall) / 3);

        }

    }

    // Coolers, ducts and hatches.
    private void Clutter(float2[] ring, float height, Random random, Func<float2, float, float3> at) {

        var area = MathF.Abs(Area(ring));
        var count = area < 60 ? 0 : (int)MathF.Min(1 + area / 240, 26);
        var (low, high) = (ring.Aggregate(float2.Min), ring.Aggregate(float2.Max));
        var side = float2.Normalize(ring[1] - ring[0]);

        for (int i = 0, tries = 0; i < count && tries < 200; tries++) {

            var middle = new float2(float.Lerp(low.X, high.X, (float)random.NextDouble()), float.Lerp(low.Y, high.Y, (float)random.NextDouble()));
            var size = new float2(0.9f + 1.6f * (float)random.NextDouble(), 0.7f + 0.9f * (float)random.NextDouble());

            if (!Inside(ring, middle) || ring.Zip(ring.Skip(1).Append(ring[0])).Any(e => Distance(middle, e.First, e.Second) < size.X + 1.2f)) {

                continue;

            }

            Block(middle, side, size, height, height + 0.8f + 1.3f * (float)random.NextDouble(), random.Next(3) == 0 ? Steel : White, at);
            i++;

        }

    }

    private void Block(float2 middle, float2 side, float2 half, float low, float high, int material, Func<float2, float, float3> at) {

        var across = new float2(-side.Y, side.X);
        var corners = Turned([middle - side * half.X - across * half.Y, middle + side * half.X - across * half.Y, middle + side * half.X + across * half.Y, middle - side * half.X + across * half.Y]);

        for (var i = 0; i < 4; i++) {

            var (a, b) = (corners[i], corners[(i + 1) % 4]);

            Sheet(at(a, low), at(b, low), at(b, high), at(a, high), material, new float2(0, low) / WhiteTile, new float2((b - a).Length(), high) / WhiteTile);

        }

        Flat(at(corners[0], high), at(corners[1], high), at(corners[2], high), corners[0], corners[1], corners[2], material, WhiteTile);
        Flat(at(corners[0], high), at(corners[2], high), at(corners[3], high), corners[0], corners[2], corners[3], material, WhiteTile);

    }

    // Two slopes from a ridge along the longer side.
    private void Gable(float2[] box, float eaves, float pitch, int roof, int wall, float tile, Func<float2, float, float3> at) {

        const float Overhang = 0.4f;

        if ((box[1] - box[0]).Length() < (box[2] - box[1]).Length()) {

            box = [box[1], box[2], box[3], box[0]];

        }

        var along = float2.Normalize(box[1] - box[0]);
        var across = float2.Normalize(box[2] - box[1]);
        var half = (box[2] - box[1]).Length() / 2;
        var ridge = eaves + half * pitch;
        var (left, right) = ((box[0] + box[3]) / 2, (box[1] + box[2]) / 2);
        var slope = MathF.Sqrt(1 + pitch * pitch) * (half + Overhang);
        var length = (box[1] - box[0]).Length() + 2 * Overhang;
        var drop = eaves - Overhang * pitch + 0.03f;

        var (r0, r1) = (left - along * Overhang, right + along * Overhang);
        var (a, b) = (box[0] - along * Overhang - across * Overhang, box[1] + along * Overhang - across * Overhang);
        var (c, d) = (box[2] + along * Overhang + across * Overhang, box[3] - along * Overhang + across * Overhang);

        // Ribs and shingles run down the slope.
        Sheet(at(a, drop), at(b, drop), at(r1, ridge + 0.03f), at(r0, ridge + 0.03f), roof, float2.Zero, new float2(length, slope) / tile);
        Sheet(at(c, drop), at(d, drop), at(r0, ridge + 0.03f), at(r1, ridge + 0.03f), roof, float2.Zero, new float2(length, slope) / tile);

        // Seen from under the eaves.
        Sheet(at(b, drop - 0.12f), at(a, drop - 0.12f), at(r0, ridge - 0.1f), at(r1, ridge - 0.1f), Steel, float2.Zero, new float2(1, 1));
        Sheet(at(d, drop - 0.12f), at(c, drop - 0.12f), at(r1, ridge - 0.1f), at(r0, ridge - 0.1f), Steel, float2.Zero, new float2(1, 1));

        End(box[1], box[2], right);
        End(box[3], box[0], left);

        void End(float2 from, float2 to, float2 middle) {

            var normal = float3.Normalize(float3.Cross(at(to, eaves) - at(from, eaves), at(middle, ridge) - at(from, eaves)));
            var v = Mesh.Vertex(new MeshVertex(at(from, eaves), normal, new float2(0, -eaves) / 2));

            Mesh.Vertex(new MeshVertex(at(to, eaves), normal, new float2(half * 2, -eaves) / 2));
            Mesh.Vertex(new MeshVertex(at(middle, ridge), normal, new float2(half, -ridge) / 2));
            Mesh.Triangle(v, v + 1, v + 2, wall);

        }

    }

    // A tank as its outline has it: a ball for a large one of something very cold, upright for a round one, lying down for a long one.
    public void Tank(MapFeature feature, double ground, float? height, bool ball) {

        var ring = Turned(PavingReader.Open(feature.Outline));
        var (box, _) = ring.Length > 2 ? Box(ring) : ([], 0);
        var (wide, tall) = box.Length == 4 ? ((box[1] - box[0]).Length(), (box[2] - box[1]).Length()) : (feature.Number("diameter") ?? 3, feature.Number("diameter") ?? 3);
        var middle = box.Length == 4 ? (box[0] + box[2]) / 2 : ring[0];
        var foot = _plane.Point(middle, ground);

        // Each stands upright on the plane rather than the globe, which over a few kilometres nobody sees.
        if (MathF.Max(wide, tall) > 1.45f * MathF.Min(wide, tall)) {

            var along = float2.Normalize(wide > tall ? box[1] - box[0] : box[2] - box[1]);
            var radius = MathF.Min(MathF.Min(wide, tall) / 2, 2.6f);
            var rise = foot.Y + radius + 0.9f;
            var side = new float2(-along.Y, along.X);
            var abreast = Math.Max((int)MathF.Round(MathF.Min(wide, tall) / (radius * 2.25f)), 1);
            var half = MathF.Max(wide, tall) / 2;

            for (var i = 0; i < abreast; i++) {

                var off = side * ((i - (abreast - 1) / 2f) * radius * 2.25f);

                Capsule(new float3(foot.X + off.X, rise, foot.Z + off.Y), new float3(along.X, 0, along.Y), half, radius, foot.Y);

            }

            return;

        }

        var r = (wide + tall) / 4;

        if (ball) {

            Ball(foot, r);

            return;

        }

        var h = height ?? feature.Number("height") ?? MathF.Max(r * 1.3f, 3.2f);
        List<float2> profile = [new(r, -Buried)];

        // Rings of plate, and a shallow dome.
        for (var y = 2.4f; y < h; y += 2.4f) {

            profile.AddRange([new(r, y - 0.03f), new(r + 0.03f, y), new(r, y + 0.03f)]);

        }

        profile.Add(new(r, h));

        for (var i = 1; i <= 5; i++) {

            var turn = MathF.PI / 2 * i / 5;

            profile.Add(new(MathF.Max(r * MathF.Cos(turn), 0.01f), h + r * 0.22f * MathF.Sin(turn)));

        }

        Round(profile, r > 6 ? 40 : 20, r, float4x4.CreateTranslation(foot));

    }

    private void Round(List<float2> profile, int segments, float radius, float4x4 place, int? material = null) {

        var options = LatheOptions.Default;

        options.Segments = segments;
        options.URepeat = MathF.Max(MathF.Round(MathF.Tau * radius / WhiteTile), 1);
        options.VMetres = WhiteTile;
        options.SmoothAngleDeg = 40;

        Mesh.Lathe([.. profile], material ?? White, options, place);

    }

    // Starhopper: a drum of steel on three splayed legs.
    public void Hopper(float2 at, double ground) {

        const float Wide = 4.5f;
        const float Belly = 4.6f;
        const float Shoulder = 15.6f;

        var foot = _plane.Point(at, ground);
        var steel = Painted("metal_plate", new float3(0.46f, 0.465f, 0.47f), 0.75f, 0.6f);

        Round([new(0.01f, Belly - 1.4f), new(Wide * 0.7f, Belly - 0.9f), new(Wide, Belly), new(Wide, Shoulder), new(Wide * 0.72f, Shoulder + 1.5f), new(0.01f, Shoulder + 2.1f)], 40, Wide, float4x4.CreateTranslation(foot), steel);

        for (var i = 0; i < 3; i++) {

            var turn = i * MathF.Tau / 3;
            var place = float4x4.CreateRotationZ(0.2f) * float4x4.CreateTranslation(new float3(Wide + 2.1f, 0, 0)) * float4x4.CreateRotationY(turn) * float4x4.CreateTranslation(foot);

            Round([new(1.5f, -Buried), new(1.5f, 0.35f), new(1.05f, 0.5f), new(0.95f, 11.4f), new(0.01f, 12.3f)], 16, 1, place, steel);

        }

    }

    private void Ball(float3 foot, float radius) {

        const int Legs = 10;

        var middle = radius + MathF.Min(radius * 0.32f, 3.5f);
        var profile = new List<float2>();

        for (var i = 0; i <= 24; i++) {

            var turn = MathF.PI * (i / 24f - 0.5f);

            profile.Add(new(MathF.Max(radius * MathF.Cos(turn), 0.01f), middle + radius * MathF.Sin(turn)));

        }

        Round(profile, 48, radius, float4x4.CreateTranslation(foot));

        for (var i = 0; i < Legs; i++) {

            var turn = MathF.Tau * i / Legs;
            var next = MathF.Tau * (i + 1) / Legs;
            var (a, b) = (new float3(MathF.Cos(turn), 0, MathF.Sin(turn)) * radius, new float3(MathF.Cos(next), 0, MathF.Sin(next)) * radius);

            Mesh.Pipe(foot + a - Up(Buried), foot + a + Up(middle), 0.35f, White, 8);
            Mesh.Pipe(foot + a, foot + b + Up(middle * 0.8f), 0.07f, Steel, 4);
            Mesh.Pipe(foot + b, foot + a + Up(middle * 0.8f), 0.07f, Steel, 4);

        }

        // The stairs' landing and the rail round the top.
        Mesh.Cylinder(1.6f, middle + radius - 0.2f, middle + radius + 0.15f, Steel, 12, float4x4.CreateTranslation(foot));
        Mesh.Pipe(foot + Up(middle + radius), foot + Up(middle + radius + 2.6f), 0.18f, Steel, 6);

    }

    private void Capsule(float3 middle, float3 along, float half, float radius, float floor) {

        var profile = new List<float2>();
        var straight = MathF.Max(half - radius * 0.5f, 0.1f);

        for (var i = 0; i <= 5; i++) {

            var turn = MathF.PI / 2 * (i / 5f - 1);

            profile.Add(new(MathF.Max(radius * MathF.Cos(turn), 0.01f), -straight + radius * 0.5f * MathF.Sin(turn)));

        }

        for (var i = 0; i <= 5; i++) {

            var turn = MathF.PI / 2 * i / 5;

            profile.Add(new(MathF.Max(radius * MathF.Cos(turn), 0.01f), straight + radius * 0.5f * MathF.Sin(turn)));

        }

        var across = new float3(-along.Z, 0, along.X);
        var place = new float4x4(across.X, across.Y, across.Z, 0, along.X, along.Y, along.Z, 0, 0, 1, 0, 0, middle.X, middle.Y, middle.Z, 1);

        Round(profile, 20, radius, place);

        // Saddles, a walkway and the pipe that feeds it.
        foreach (var x in (ReadOnlySpan<float>)[-0.62f, 0.62f]) {

            var at = middle + along * (half * x);

            Mesh.Box(new float3(-radius * 0.8f, floor - Buried, -0.25f), new float3(radius * 0.8f, middle.Y - radius * 0.55f, 0.25f), Painted("concrete_wall_008", new float3(0.42f, 0.41f, 0.38f), 1, 0), float4x4.CreateRotationY(MathF.Atan2(-across.Z, across.X)) * float4x4.CreateTranslation(at.X, 0, at.Z), 2.7f);

        }

        Mesh.Pipe(middle - along * half * 0.8f + Up(radius + 0.18f), middle + along * half * 0.8f + Up(radius + 0.18f), 0.09f, Steel, 5);

    }

    // A mast of angle iron, square and tapering, or a plain pole for a light one.
    public void Mast(float2 at, double ground, float height, bool lit, bool banded) {

        var foot = _plane.Point(at, ground);

        if (height < 22) {

            Mesh.Pipe(foot - Up(1), foot + Up(height), 0.16f, Steel, 8);

            if (lit) {

                Mesh.Box(new float3(-1.6f, height - 0.2f, -0.3f), new float3(1.6f, height + 0.5f, 0.3f), Steel, float4x4.CreateTranslation(foot));

            }

            return;

        }

        var wide = Math.Clamp(height * 0.045f, 0.8f, 4.5f);
        var bays = (int)(height / MathF.Max(wide * 1.5f, 3));
        var red = Plain("signal-red", new float3(0.42f, 0.045f, 0.02f), 0.6f);
        var pale = Plain("signal-white", new float3(0.72f, 0.72f, 0.70f), 0.6f);
        float2[] corners = [new(-1, -1), new(1, -1), new(1, 1), new(-1, 1)];

        float3 Leg(int corner, float y) {

            var half = wide * float.Lerp(1, 0.35f, y / height);

            return foot + new float3(corners[corner % 4].X * half, y, corners[corner % 4].Y * half);

        }

        for (var bay = 0; bay < bays; bay++) {

            var (low, high) = (height * bay / bays, height * (bay + 1) / bays);
            var paint = !banded ? Steel : bay * 7 / bays % 2 == 0 ? red : pale;

            for (var c = 0; c < 4; c++) {

                Mesh.Strut(Leg(c, bay == 0 ? -1 : low), Leg(c, high), 0.18f, paint);
                Mesh.Strut(Leg(c, high), Leg(c + 1, high), 0.1f, paint);
                Mesh.Strut(bay % 2 == 0 ? Leg(c, low) : Leg(c + 1, low), bay % 2 == 0 ? Leg(c + 1, high) : Leg(c, high), 0.1f, paint);

            }

        }

        Mesh.Pipe(foot + Up(height), foot + Up(height + 4), 0.07f, Steel, 5);

    }

    // A bowl on one thick stem, as water towers are here.
    public void WaterTower(float2 at, double ground, float height, float radius) {

        var foot = _plane.Point(at, ground);
        List<float2> profile = [new(radius * 0.75f, -1), new(radius * 0.42f, 5), new(radius * 0.32f, 9), new(radius * 0.32f, height - radius * 1.7f)];

        for (var i = 1; i <= 14; i++) {

            var turn = MathF.PI * (i / 14f - 0.5f);

            if (radius * MathF.Cos(turn) > radius * 0.33f || turn > 0) {

                profile.Add(new(MathF.Max(radius * MathF.Cos(turn), 0.01f), height - radius * 0.8f + radius * 0.8f * MathF.Sin(turn)));

            }

        }

        Round(profile, 40, radius, float4x4.CreateTranslation(foot));

    }

    // Cape Canaveral's: iron, 46 m tall, in bands of black and white with a brown lantern.
    public void Lighthouse(float2 at, double ground) {

        const float Tall = 38;

        var foot = _plane.Point(at, ground);
        var place = float4x4.CreateTranslation(foot);
        var black = Plain("lighthouse-black", new float3(0.03f, 0.03f, 0.032f), 0.45f);
        var white = Plain("lighthouse-white", new float3(0.74f, 0.74f, 0.72f), 0.45f);
        var brown = Plain("lighthouse-lantern", new float3(0.12f, 0.055f, 0.03f), 0.5f);

        for (var i = 0; i < 6; i++) {

            var (low, high) = (Tall * i / 6, Tall * (i + 1) / 6);

            Mesh.Lathe([new(float.Lerp(5, 2.6f, low / Tall), i == 0 ? -Buried : low), new(float.Lerp(5, 2.6f, high / Tall), high)], i % 2 == 0 ? white : black, LatheOptions.Default, place);

        }

        Mesh.Lathe([new(2.6f, Tall), new(3.7f, Tall + 0.4f), new(3.7f, Tall + 0.8f), new(1.9f, Tall + 0.8f), new(1.9f, Tall + 2)], brown, LatheOptions.Default, place);
        Mesh.Cylinder(1.8f, Tall + 2, Tall + 5, Glass, 16, place);
        Mesh.Lathe([new(2.2f, Tall + 5), new(1.1f, Tall + 6.4f), new(0.25f, Tall + 7), new(0.01f, Tall + 8.2f)], brown, LatheOptions.Default, place);

    }

    private void Sheet(float3 a, float3 b, float3 c, float3 d, int material, float2 from, float2 to) {

        var normal = float3.NormalizeOrZero(float3.Cross(b - a, d - a));
        var first = Mesh.Vertex(new MeshVertex(a, normal, new float2(from.X, -from.Y)));

        Mesh.Vertex(new MeshVertex(b, normal, new float2(to.X, -from.Y)));
        Mesh.Vertex(new MeshVertex(c, normal, new float2(to.X, -to.Y)));
        Mesh.Vertex(new MeshVertex(d, normal, new float2(from.X, -to.Y)));
        Mesh.Triangle(first, first + 1, first + 2, material);
        Mesh.Triangle(first, first + 2, first + 3, material);

    }

    private void Flat(float3 a, float3 b, float3 c, float2 ua, float2 ub, float2 uc, int material, float tile) {

        var normal = float3.NormalizeOrZero(float3.Cross(b - a, c - a));
        var first = Mesh.Vertex(new MeshVertex(a, normal, ua / tile));

        Mesh.Vertex(new MeshVertex(b, normal, ub / tile));
        Mesh.Vertex(new MeshVertex(c, normal, uc / tile));
        Mesh.Triangle(first, first + 1, first + 2, material);

    }

    private static float3 Up(float y) => new(0, y, 0);

    public static float Area(float2[] ring) {

        var sum = 0f;

        for (var i = 0; i < ring.Length; i++) {

            var (a, b) = (ring[i] - ring[0], ring[(i + 1) % ring.Length] - ring[0]);

            sum += a.X * b.Y - b.X * a.Y;

        }

        return sum / 2;

    }

    // Anticlockwise as seen from above, without points that repeat.
    public static float2[] Turned(float2[] ring) {

        var clean = new List<float2>();

        foreach (var p in ring) {

            if (clean.Count == 0 || (p - clean[^1]).Length() > 0.05f) {

                clean.Add(p);

            }

        }

        while (clean.Count > 1 && (clean[0] - clean[^1]).Length() < 0.05f) {

            clean.RemoveAt(clean.Count - 1);

        }

        if (Area([.. clean]) > 0) {

            clean.Reverse();

        }

        return [.. clean];

    }

    // The smallest box round an outline, turned like it, and how much of it that fills.
    public static (float2[] Corners, float Filled) Box(float2[] ring) {

        var best = float.MaxValue;
        float2[] corners = [];

        for (var i = 0; i < ring.Length; i++) {

            var along = float2.NormalizeOrZero(ring[(i + 1) % ring.Length] - ring[i]);

            if (along == float2.Zero) {

                continue;

            }

            var across = new float2(-along.Y, along.X);
            var (u, v) = (ring.Select(p => float2.Dot(p - ring[0], along)).ToArray(), ring.Select(p => float2.Dot(p - ring[0], across)).ToArray());
            var (u0, u1, v0, v1) = (u.Min(), u.Max(), v.Min(), v.Max());

            if ((u1 - u0) * (v1 - v0) < best) {

                best = (u1 - u0) * (v1 - v0);
                corners = [ring[0] + along * u0 + across * v0, ring[0] + along * u1 + across * v0, ring[0] + along * u1 + across * v1, ring[0] + along * u0 + across * v1];

            }

        }

        return (Turned(corners), MathF.Abs(Area(ring)) / MathF.Max(best, 1e-3f));

    }

    public static bool Inside(float2[] ring, float2 p) {

        var inside = false;

        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++) {

            if (ring[i].Y > p.Y != ring[j].Y > p.Y && p.X < (ring[j].X - ring[i].X) * (p.Y - ring[i].Y) / (ring[j].Y - ring[i].Y) + ring[i].X) {

                inside = !inside;

            }

        }

        return inside;

    }

    private static float Distance(float2 p, float2 a, float2 b) {

        var along = b - a;

        return (p - a - along * Math.Clamp(float2.Dot(p - a, along) / MathF.Max(float2.Dot(along, along), 1e-9f), 0, 1)).Length();

    }

    // Cuts ears off an anticlockwise outline until nothing is left.
    private static List<(float2, float2, float2)> Triangles(float2[] ring) {

        var left = ring.ToList();
        var made = new List<(float2, float2, float2)>();

        static float Turn(float2 a, float2 b, float2 c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

        while (left.Count > 3) {

            var cut = -1;

            for (var i = 0; i < left.Count && cut < 0; i++) {

                var (a, b, c) = (left[(i + left.Count - 1) % left.Count], left[i], left[(i + 1) % left.Count]);

                if (Turn(a, b, c) < 0 && !left.Any(p => p != a && p != b && p != c && Turn(a, b, p) <= 0 && Turn(b, c, p) <= 0 && Turn(c, a, p) <= 0)) {

                    cut = i;

                }

            }

            // An outline that crosses itself has no ear left; the rest is closed as it is.
            cut = Math.Max(cut, 0);
            made.Add((left[(cut + left.Count - 1) % left.Count], left[cut], left[(cut + 1) % left.Count]));
            left.RemoveAt(cut);

        }

        made.Add((left[0], left[1], left[2]));

        return made;

    }

}
