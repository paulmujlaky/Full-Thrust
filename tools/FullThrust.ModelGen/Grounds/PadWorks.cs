using Brutal.Numerics;
using FullThrust.Assets;
using FullThrust.Core.Terrain;

namespace FullThrust.ModelGen.Grounds;

// What is poured and bolted down at a launch pad: the lining of its trench, the deck over it that the mount stands on, rails, water mains, floodlights and sheds.
// The trench has exactly the shape that the site's pit and trench have in data/celestial, in the site's own axes.
public sealed class PadWorks {

    // Metres that everything lies over the ground, which it would flicker with otherwise, and that its edge goes into it.
    private const double Over = 0.12;
    private const double Buried = 0.4;
    private const double Skirt = 0.6;

    private const double Step = 1;

    // Metres of the trench that the exhaust has burnt darkest, and dark.
    private const double Scorched = 20;
    private const double Stained = 48;

    private const float DeckThick = 1.4f;

    private readonly MeshBuilder _mesh = new();
    private readonly Dictionary<string, MaterialData> _sets = [];
    private readonly string _textures;
    private readonly GroundWork _work;
    private readonly PitData? _pit;
    private readonly FlameTrenchData? _trench;
    private readonly double _top;

    private readonly int _steel;
    private readonly int _white;
    private readonly int _deck;
    private readonly int _lamp;

    private PadWorks(GroundWork work, SiteData site, string textures) {

        _work = work;
        _pit = site.Pit;
        _trench = site.Mount?.Trench;
        _textures = textures;
        _top = _pit?.Depth ?? work.Top;

        _steel = Plain("rail", new float3(0.24f, 0.245f, 0.245f), 0.55f, 0.3f);
        _white = Plain("paint", new float3(0.58f, 0.585f, 0.57f), 0.5f, 0);
        _lamp = Plain("lamp", new float3(0.75f, 0.76f, 0.74f), 0.2f, 0);
        _deck = Concrete(work.Set, "deck", work.Slabs.Count > 0 && work.Color is [var red, var green, var blue] ? new float3((float)red, (float)green, (float)blue) : new float3(0.26f, 0.245f, 0.215f));

    }

    public static ModelData Build(GroundWork work, SiteData site, string textures) {

        var pad = new PadWorks(work, site, textures);

        if (pad._pit is { } pit) {

            pad.Lining(pit);

        }

        if (work.Cover is [var from, var until]) {

            pad.Cover((float)from, (float)until);

        }

        if (work.Deflector) {

            pad.Deflector();

        }

        if (work.Mains) {

            pad.Mains();

        }

        foreach (var rail in work.Rails) {

            pad.Rail(rail);

        }

        foreach (var room in work.Rooms) {

            pad.Room(new float2((float)room[0], (float)room[1]), new float2((float)room[2], (float)room[3]) / 2, (float)room[4]);

        }

        foreach (var slab in work.Slabs) {

            pad.Slab(new float2((float)slab[0], (float)slab[1]), new float2((float)slab[2], (float)slab[3]) / 2, (float)slab[4]);

        }

        foreach (var lamp in work.Lamps) {

            pad.Floodlight(new float2((float)lamp[0], (float)lamp[1]));

        }

        var model = pad._mesh.Build(Path.GetFileNameWithoutExtension(work.Model));

        model.ComputeBounds();

        return model;

    }

    private int Plain(string name, float3 color, float roughness, float metallic) => _mesh.AddMaterial(new MaterialData { Name = name, BaseColor = new float4(color, 1), Roughness = roughness, Metallic = metallic });

    private int Concrete(string set, string name, float3 color) {

        if (!_sets.TryGetValue(set, out var data)) {

            _sets[set] = data = TextureSets.LoadNeutral(_mesh, set, Path.Combine(_textures, set), 2048);

        }

        return _mesh.AddMaterial(new MaterialData {

            Name = name,
            BaseColor = new float4(color / TextureSets.NeutralMean, 1),
            BaseColorTexture = data.BaseColorTexture,
            NormalTexture = data.NormalTexture,
            MetallicRoughnessTexture = data.MetallicRoughnessTexture,
            OcclusionTexture = data.OcclusionTexture,
            Metallic = 0,

        });

    }

    // Concrete over the pit's walls and ramp and round its lip.
    private void Lining(PitData pit) {

        var lip = _work.Lip;
        var color = _work.Color is [var red, var green, var blue] ? new float3((float)red, (float)green, (float)blue) : new float3(0.27f, 0.255f, 0.222f);

        int[] walls = [Concrete("concrete_wall_008", "wall-scorched", color * 0.42f), Concrete("concrete_wall_008", "wall-stained", color * 0.68f), Concrete("concrete_wall_008", "wall", color)];
        int[] floors = [Concrete("concrete_floor_worn_001", "floor-scorched", color * 0.36f), Concrete("concrete_floor_worn_001", "floor-stained", color * 0.62f), Concrete("concrete_floor_worn_001", "floor", color)];

        var back = pit.Back - pit.Depth / pit.Wall;
        double[] breaks = [.. new[] { back - lip - Skirt, back - lip, back, pit.Back, pit.HalfWidth, pit.HalfWidth + (pit.Foot - pit.HalfWidth) / 3, Scorched, Stained, pit.Foot, pit.Top, pit.Top + lip, pit.Top + lip + Skirt }.Order().Distinct()];

        for (var b = 1; b < breaks.Length; b++) {

            var (from, until) = (breaks[b - 1], breaks[b]);
            var pieces = (int)Math.Ceiling((until - from) / Step);
            var rows = new float3[pieces + 1][];
            var zone = until <= Scorched ? 0 : until <= Stained ? 1 : 2;

            for (var i = 0; i <= pieces; i++) {

                rows[i] = Across(double.Lerp(from, until, (double)i / pieces), b == 1 && i == 0 || b == breaks.Length - 1 && i == pieces ? Buried : 0);

            }

            for (var strip = 0; strip < rows[0].Length - 1; strip++) {

                // Behind the back wall there is no side wall left.
                if (Array.TrueForAll(rows, r => (r[strip + 1] - r[strip]).Length() < 0.01f)) {

                    continue;

                }

                var wall = strip == 1 || strip == 0 && until <= pit.Back && from >= back;
                var material = wall ? walls[zone] : strip == 0 && from >= pit.Back && until <= pit.Top ? floors[zone] : _deck;

                foreach (var side in new[] { 1, -1 }) {

                    Strip(rows, strip, side, material, wall ? 2.7f : 3);

                }

            }

        }

        // Railings along both sides and the back.
        var edge = new List<float3>();

        for (var z = pit.Top - 3; z > back; z -= 3) {

            edge.Add(Across(z, 0)[2] + new float3(0.7f, 0, 0));

        }

        edge.Add(Across(back, 0)[2] + new float3(0.7f, 0, -0.7f));

        foreach (var side in new[] { 1, -1 }) {

            Railing([.. edge.Where(p => _work.Cover is not [var low, var high] || p.Z < low || p.Z > high).Select(p => p * new float3(side, 1, 1))]);

        }

        // Across one side at a distance along it: the middle, the wall's foot and top, and the lip's edge.
        float3[] Across(double z, double sunk) {

            var (foot, steep) = pit.Side(z);
            var top = foot + pit.Depth / steep;
            var end = pit.End(z);

            float3 At(double x, double y) => new((float)x, (float)(y + Over - sunk), (float)z);

            return [At(0, end), At(foot + end / steep, end), At(top, pit.Depth), At(top + lip, pit.Depth), At(top + lip + Skirt, pit.Depth - Buried)];

        }

    }

    private void Strip(float3[][] rows, int strip, int side, int material, float tile) {

        var mirror = new float3(side, 1, 1);
        var corners = new uint[rows.Length, 2];

        for (var i = 0; i < rows.Length; i++) {

            // One end of a wall may come to a point, which has no direction of its own.
            var near = Enumerable.Range(0, rows.Length).OrderBy(r => Math.Abs(r - i)).FirstOrDefault(r => (rows[r][strip + 1] - rows[r][strip]).Length() > 0.01f, i);
            var across = rows[near][strip + 1] - rows[near][strip];

            for (var e = 0; e < 2; e++) {

                var along = rows[Math.Min(i + 1, rows.Length - 1)][strip + e] - rows[Math.Max(i - 1, 0)][strip + e];
                var place = rows[i][strip + e];
                var normal = float3.Normalize(float3.Cross(along, across));

                // Laid flat on whichever way it faces, so that pieces that meet go on in each other.
                var uv = MathF.Abs(normal.Y) > 0.7f ? new float2(place.Z, side * place.X) : MathF.Abs(normal.X) > MathF.Abs(normal.Z) ? new float2(place.Z, -place.Y) : new float2(side * place.X, -place.Y);

                corners[i, e] = _mesh.Vertex(new MeshVertex(place * mirror, normal * mirror, uv / tile));

            }

        }

        for (var i = 1; i < rows.Length; i++) {

            var (a, b, c, d) = (corners[i - 1, 0], corners[i, 0], corners[i, 1], corners[i - 1, 1]);

            if (side < 0) {

                (b, d) = (d, b);

            }

            _mesh.Triangle(a, b, c, material);
            _mesh.Triangle(a, c, d, material);

        }

    }

    // Half the trench's width where the deck lies on its walls.
    private float Rim(float z) => (float)(_pit is { } pit ? pit.Side(z).Foot + pit.Depth / pit.Side(z).Steep : _work.HalfWidth);

    // The deck that carries the mount over the trench, with a hole for the exhaust.
    private void Cover(float from, float until) {

        var top = (float)(_top + Over) + 0.01f;
        var wide = Rim((from + until) / 2);
        var (x, z) = ((float)_work.Opening[0], (float)_work.Opening[1]);

        Part(new float2(-wide, from), new float2(wide, -z));
        Part(new float2(-wide, z), new float2(wide, until));
        Part(new float2(-wide, -z), new float2(-x, z));
        Part(new float2(x, -z), new float2(wide, z));

        // Steel round the hole, and a kerb and railing over the open trench.
        foreach (var side in (ReadOnlySpan<int>)[-1, 1]) {

            _mesh.Box(new float3(side * x - 0.18f, top - DeckThick, -z), new float3(side * x + 0.18f, top + 0.12f, z), _steel);
            _mesh.Box(new float3(-x, top - DeckThick, side * z - 0.18f), new float3(x, top + 0.12f, side * z + 0.18f), _steel);

        }

        _mesh.Box(new float3(-wide, top, until - 0.4f), new float3(wide, top + 0.35f, until), _deck, uvMetres: 3);
        Railing([.. Enumerable.Range(0, 9).Select(i => new float3(float.Lerp(-wide, wide, i / 8f), top + 0.35f, until - 0.2f))]);

        // Nozzles that flood the deck.
        foreach (var (sx, sz) in (ReadOnlySpan<(int, int)>)[(-1, -1), (1, -1), (-1, 1), (1, 1)]) {

            var foot = new float3(sx * MathF.Min(x + 3.2f, wide - 0.8f), top, sz * (z + 1.4f));

            _mesh.Pipe(foot, foot + Up(1.6f), 0.16f, _white, 10);
            _mesh.Lathe([new(0.17f, 1.5f), new(0.42f, 1.75f), new(0.42f, 1.82f), new(0.01f, 1.95f)], _white, LatheOptions.Default with { Segments = 14 }, float4x4.CreateTranslation(foot));

        }

        void Part(float2 low, float2 high) => _mesh.Box(new float3(low.X, top - DeckThick, low.Y), new float3(high.X, top, high.Y), _deck, uvMetres: 3);

    }

    private void Slab(float2 middle, float2 half, float high) {

        var top = (float)_top + high;

        _mesh.Box(new float3(middle.X - half.X, top - high - 1, middle.Y - half.Y), new float3(middle.X + half.X, top, middle.Y + half.Y), _deck, uvMetres: 3);

    }

    // Turns the exhaust from straight down to along the trench; what lies behind the ridge closes on the back wall.
    private void Deflector() {

        var trench = _trench ?? throw new InvalidDataException($"{_work.Site} has no trench to turn the exhaust into.");
        var plates = Concrete("metal_plate", "deflector", new float3(0.12f, 0.105f, 0.09f));
        var back = (float)(trench.Back ?? -trench.Cover);
        var end = (float)trench.Profile.First(p => p[1] < 0.35)[0];
        var steps = (int)((end - back) / 0.5f);
        uint? last = null;

        for (var i = 0; i <= steps; i++) {

            var z = float.Lerp(back, end, (float)i / steps);
            var y = Height(z);
            var normal = float3.Normalize(new float3(0, 1, -(Height(z + 0.3f) - Height(z - 0.3f)) / 0.6f));
            var (foot, steep) = _pit!.Side(z);
            var x = (float)(foot + y / steep) + 0.05f;
            var first = _mesh.Vertex(new MeshVertex(new float3(-x, y, z), normal, new float2(-x, i * 0.5f) / 2));

            _mesh.Vertex(new MeshVertex(new float3(x, y, z), normal, new float2(x, i * 0.5f) / 2));

            if (last is { } before) {

                _mesh.Triangle(before, first, first + 1, plates);
                _mesh.Triangle(before, first + 1, before + 1, plates);

            }

            last = first;

        }

        // Water runs down it from a pipe across the ridge.
        _mesh.Pipe(new float3((float)-_pit!.HalfWidth, Height(-1.6f) + 0.35f, -1.6f), new float3((float)_pit.HalfWidth, Height(-1.6f) + 0.35f, -1.6f), 0.3f, _white, 14);

        float Height(float z) => (float)(z < 0 ? trench.Ridge - z * 0.45 : trench.HeightAt(z)) + (float)Over + 0.04f;

    }

    // A main along each side of the trench, on blocks, with branches that reach over its edge.
    private void Mains() {

        const float Radius = 0.45f;
        const float Rise = 1.1f;

        var top = (float)(_top + Over);
        var (from, until) = ((float)(_work.Cover?[0] ?? -8) - 4, (float)(_pit is { } pit ? pit.Foot - 4 : _work.Cover![1] + 30));

        foreach (var side in (ReadOnlySpan<int>)[-1, 1]) {

            var x = side * (Rim(until) + 2.6f);
            var y = top + Rise;

            _mesh.Pipe(new float3(x, y, from), new float3(x, y, until), Radius, _white, 18);

            foreach (var z in (ReadOnlySpan<float>)[from, until]) {

                _mesh.Pipe(new float3(x, y, z), new float3(x, top - 0.4f, z), Radius, _white, 18);
                _mesh.Pipe(new float3(x, y - 0.12f, z + (z == from ? 0.9f : -0.9f)), new float3(x, y + 0.12f, z + (z == from ? 0.9f : -0.9f)), Radius * 1.25f, _white, 18);

            }

            for (var z = from + 3; z < until - 1; z += 6) {

                _mesh.Box(new float3(x - 0.6f, top - 0.2f, z - 0.25f), new float3(x + 0.6f, y - Radius * 0.6f, z + 0.25f), _deck, uvMetres: 3);

                if (_work.Cover is [_, var end] && z < end + 1) {

                    continue;

                }

                var over = new float3(side * (Rim(z) - 0.6f), y + 0.5f, z + 2);

                _mesh.Pipe(new float3(x, y, z + 2), over, 0.16f, _white, 10);
                _mesh.Pipe(over, new float3(side * (Rim(z) - 1), top - 1.2f, z + 2), 0.16f, _white, 10);

            }

        }

    }

    // Two rails on beds of concrete, for what brings the vehicle here.
    private void Rail(GroundRail rail) {

        var top = (float)(_top + Over);
        var (a, b) = (new float2((float)rail.From[0], (float)rail.From[1]), new float2((float)rail.To[0], (float)rail.To[1]));
        var along = float2.Normalize(b - a);
        var across = new float2(-along.Y, along.X);
        var turn = float4x4.CreateRotationY(MathF.Atan2(along.X, along.Y));
        var length = (b - a).Length();

        foreach (var side in (ReadOnlySpan<int>)[-1, 1]) {

            var foot = a + across * (side * (float)rail.Gauge / 2);
            var place = turn * float4x4.CreateTranslation(foot.X, top, foot.Y);

            _mesh.Box(new float3(-0.75f, -0.5f, 0), new float3(0.75f, 0.03f, length), _deck, place, 3);
            _mesh.Box(new float3(-0.045f, 0.03f, 0), new float3(0.045f, 0.19f, length), _steel, place);
            _mesh.Box(new float3(-0.09f, 0.03f, 0), new float3(0.09f, 0.055f, length), _steel, place);

        }

    }

    // A shed for equipment, with doors and air conditioning.
    private void Room(float2 middle, float2 half, float height) {

        var top = (float)(_top + Over);
        var walls = Concrete("concrete_wall_008", "shed", new float3(0.36f, 0.35f, 0.315f));

        _mesh.Box(new float3(middle.X - half.X, top - 0.5f, middle.Y - half.Y), new float3(middle.X + half.X, top + height, middle.Y + half.Y), walls, uvMetres: 2.7f);
        _mesh.Box(new float3(middle.X - half.X - 0.2f, top + height, middle.Y - half.Y - 0.2f), new float3(middle.X + half.X + 0.2f, top + height + 0.25f, middle.Y + half.Y + 0.2f), _white);
        _mesh.Box(new float3(middle.X - 0.9f, top + height + 0.25f, middle.Y - 0.9f), new float3(middle.X + 0.9f, top + height + 1.5f, middle.Y + 0.9f), _steel);

        foreach (var side in (ReadOnlySpan<int>)[-1, 1]) {

            _mesh.Box(new float3(middle.X + side * half.X - 0.05f, top, middle.Y - 0.55f), new float3(middle.X + side * half.X + 0.05f, top + 2.15f, middle.Y + 0.55f), _steel);

        }

    }

    // Three rows of lamps on a mast, turned to the mount.
    private void Floodlight(float2 at) {

        const float High = 24;

        var foot = new float3(at.X, (float)(_top + Over), at.Y);
        var turn = float4x4.CreateRotationY(MathF.Atan2(-at.X, -at.Y)) * float4x4.CreateTranslation(foot);

        _mesh.Lathe([new(0.42f, -0.5f), new(0.34f, High * 0.5f), new(0.2f, High)], _white, LatheOptions.Default with { Segments = 14 }, float4x4.CreateTranslation(foot));
        _mesh.Box(new float3(-0.8f, -0.5f, -0.8f), new float3(0.8f, 0.5f, 0.8f), _deck, float4x4.CreateTranslation(foot), 3);

        for (var row = 0; row < 3; row++) {

            var y = High - 0.6f - row * 1.1f;

            _mesh.Box(new float3(-2.1f, y - 0.07f, -0.07f), new float3(2.1f, y + 0.07f, 0.07f), _steel, turn);

            for (var i = 0; i < 4; i++) {

                var x = -1.65f + i * 1.1f;

                _mesh.Box(new float3(x - 0.36f, y - 0.3f, 0.1f), new float3(x + 0.36f, y + 0.36f, 0.42f), _steel, turn);
                _mesh.Box(new float3(x - 0.31f, y - 0.25f, 0.42f), new float3(x + 0.31f, y + 0.31f, 0.44f), _lamp, turn);

            }

        }

    }

    private void Railing(float3[] feet) {

        for (var i = 0; i < feet.Length; i++) {

            _mesh.Strut(feet[i], feet[i] + Up(1.1f), 0.06f, _steel);

            // A gap in the row is one in the railing.
            if (i == 0 || (feet[i] - feet[i - 1]).Length() > 5) {

                continue;

            }

            foreach (var y in (ReadOnlySpan<float>)[0.55f, 1.1f]) {

                _mesh.Strut(feet[i - 1] + Up(y), feet[i] + Up(y), 0.05f, _steel);

            }

        }

    }

    private static float3 Up(float y) => new(0, y, 0);

}
