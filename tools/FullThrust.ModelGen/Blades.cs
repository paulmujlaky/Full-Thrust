using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen;

// Fewer triangles for tufts of loose blades, which Decimator cannot thin: every vertex of a blade lies on its open border, and those it holds in place.
public static class Blades {

    private const float Cell = 1e-5f;

    // Outlines: triangles every blade keeps, and how little a face may turn.
    private const int LeastFaces = 3;
    private const float LeastAgreement = 0.2f;

    // Ribbons: triangles in the simplest, one quad and a tip.
    private const int PerRibbon = 3;

    // How much of the blade's width in the texture a ribbon shows, clear of its ragged edges.
    private const float Inset = 0.6f;

    // Metres to a pixel where coverage is measured, and how far ribbons may widen to make up for lost blades.
    private const float Pixel = 0.0015f;
    private const float MostWidening = 12;

    private sealed class Blade {

        public readonly List<int> Faces = [];

        public float3 Low = new(float.MaxValue);
        public float3 High = new(float.MinValue);

    }

    private readonly record struct Station(float3 Centre, float3 Across, float2 Uv, float2 UvAcross, float3 Normal);

    private sealed record Ribbon(Station[] Stations, int Material, float4 Tangent) {

        public float3 Tip => Stations[^1].Centre;

    }

    // Straightens every blade along its own edges and folds, which keeps its outline and its texture.
    public static void Thin(ModelData model, int target) {

        MeshCleaner.Weld(model, 0, 0, Cell);

        var (corners, materials) = Corners(model);
        var alive = Enumerable.Repeat(true, materials.Count).ToArray();

        Straighten(model.Vertices, corners, alive, Split(model.Vertices, corners), target);

        var primitives = new List<PrimitiveData>();
        var indices = new List<uint>();

        foreach (var group in Enumerable.Range(0, alive.Length).Where(f => alive[f]).GroupBy(f => materials[f]).OrderBy(g => g.Key)) {

            var first = indices.Count;

            indices.AddRange(group.SelectMany(f => new[] { corners[f * 3], corners[f * 3 + 1], corners[f * 3 + 2] }));
            primitives.Add(new PrimitiveData(first, indices.Count - first, group.Key));

        }

        Replace(model, model.Vertices, [.. indices], [.. primitives]);

    }

    // After Overclock.js (MIT), landscape/cover.js: blades become tapered ribbons, whole blades drop out, and those that stay widen until the tuft hides as much as before.
    // Returns how many times wider they are than the blades they came from.
    public static float Redraw(ModelData model, int target) {

        MeshCleaner.Weld(model, 0, 0, Cell);

        var (corners, materials) = Corners(model);
        var blades = Split(model.Vertices, corners);
        var faces = Math.Max(target / blades.Count, PerRibbon);
        var stations = (faces + 3) / 2;
        var ribbons = blades.Select(b => Trace(model, corners, materials[b.Faces[0]], b, stations)).OfType<Ribbon>().ToList();
        var kept = Choose(ribbons, target / (stations * 2 - 3));
        var wanted = Coverage(model, model.Vertices, [.. corners], materials);
        var (low, high) = (0.5f, MostWidening);

        while (high - low > 0.01f) {

            var width = (low + high) / 2;
            var (vertices, indices, slots) = Draw(kept, width);

            if (Coverage(model, vertices, indices, slots).Area < wanted.Area) {

                low = width;

            } else {

                high = width;

            }

        }

        var drawn = Draw([.. kept.OrderBy(r => r.Material)], high);
        var primitives = new List<PrimitiveData>();

        foreach (var group in drawn.Materials.GroupBy(m => m)) {

            primitives.Add(new PrimitiveData(primitives.Sum(p => p.IndexCount), group.Count() * 3, group.Key));

        }

        // Brightness alone: matching each channel turns brown blades mauve.
        var luminance = new float3(0.2126f, 0.7152f, 0.0722f);
        var drawnColor = Coverage(model, drawn.Vertices, drawn.Indices, drawn.Materials).Color;
        var gain = float3.Dot(wanted.Color, luminance) / Math.Max(float3.Dot(drawnColor, luminance), 1e-4f);

        foreach (var material in drawn.Materials.Distinct().Select(m => model.Materials[m])) {

            material.BaseColor *= new float4(gain, gain, gain, 1);

        }

        Replace(model, drawn.Vertices, drawn.Indices, [.. primitives]);

        return high;

    }

    private static void Replace(ModelData model, MeshVertex[] vertices, uint[] indices, PrimitiveData[] primitives) {

        model.Vertices = vertices;
        model.Indices = indices;
        model.Primitives = primitives;
        model.Meshes = [new MeshRange(0, primitives.Length, model.Meshes[0].Name)];
        model.Instances = [new MeshInstance(0, float4x4.Identity)];

        MeshCooker.Compact(model);

    }

    private static (List<uint> Corners, List<int> Materials) Corners(ModelData model) {

        var corners = new List<uint>();
        var materials = new List<int>();

        foreach (var primitive in model.Primitives) {

            corners.AddRange(model.Indices.AsSpan(primitive.FirstIndex, primitive.IndexCount));
            materials.AddRange(Enumerable.Repeat(primitive.Material, primitive.IndexCount / 3));

        }

        return (corners, materials);

    }

    private static List<Blade> Split(MeshVertex[] vertices, List<uint> corners) {

        var parent = Enumerable.Range(0, vertices.Length).ToArray();

        int Root(int v) {

            while (parent[v] != v) {

                v = parent[v] = parent[parent[v]];

            }

            return v;

        }

        for (var i = 0; i < corners.Count; i += 3) {

            parent[Root((int)corners[i])] = Root((int)corners[i + 1]);
            parent[Root((int)corners[i + 1])] = Root((int)corners[i + 2]);

        }

        var blades = new Dictionary<int, Blade>();

        for (var i = 0; i < corners.Count; i++) {

            var root = Root((int)corners[i]);

            if (!blades.TryGetValue(root, out var blade)) {

                blades[root] = blade = new Blade();

            }

            blade.Low = float3.Min(blade.Low, vertices[corners[i]].Position);
            blade.High = float3.Max(blade.High, vertices[corners[i]].Position);

            if (i % 3 == 0) {

                blade.Faces.Add(i / 3);

            }

        }

        return [.. blades.Values];

    }

    // Stations along the longest way through a blade, each across the middle of what its texture shows there; none for a scrap without length.
    private static Ribbon? Trace(ModelData model, List<uint> corners, int slot, Blade blade, int count) {

        var vertices = model.Vertices;
        var material = model.Materials[slot];
        var texture = material.BaseColorTexture >= 0 && material.AlphaMode != AlphaMode.Opaque ? model.Textures[material.BaseColorTexture] : null;
        var links = new Dictionary<uint, HashSet<uint>>();

        foreach (var face in blade.Faces) {

            for (var k = 0; k < 3; k++) {

                var (a, b) = (corners[face * 3 + k], corners[face * 3 + (k + 1) % 3]);

                (links.TryGetValue(a, out var from) ? from : links[a] = []).Add(b);
                (links.TryGetValue(b, out var to) ? to : links[b] = []).Add(a);

            }

        }

        // The foot is the end that is lower and nearer the middle of the tuft.
        static float Outwards(float3 p) => 2 * p.Y + MathF.Sqrt(p.X * p.X + p.Z * p.Z);

        var one = Measure(links.Keys.First()).Way.MaxBy(d => d.Value).Key;
        var other = Measure(one).Way.MaxBy(d => d.Value).Key;
        var (foot, tip) = Outwards(vertices[one].Position) <= Outwards(vertices[other].Position) ? (one, other) : (other, one);
        var (way, back) = Measure(foot);
        var length = way[tip];

        if (length < 1e-3f) {

            return null;

        }

        var path = new List<uint> { tip };

        while (path[^1] != foot) {

            path.Add(back[path[^1]]);

        }

        // Close enough together that every ribbon's stations are among them.
        var cuts = new Station[(count - 1) * 8 + 1];

        for (var s = 0; s < cuts.Length; s++) {

            if (Cut(length * (0.03f + 0.94f * s / (cuts.Length - 1))) is not { } cut) {

                return null;

            }

            // The line across comes out either way round.
            cuts[s] = s > 0 && float3.Dot(cut.Across, cuts[s - 1].Across) < 0 ? cut with { Across = -cut.Across, UvAcross = -cut.UvAcross } : cut;

        }

        // A ribbon spans bends of its texture, so all of it shows the longest straight stretch of the blade instead.
        var (start, end) = Straightest();
        var stations = new Station[count];

        for (var s = 0; s < count; s++) {

            var share = (float)s / (count - 1);

            stations[s] = cuts[s * 8] with { Uv = float2.Lerp(cuts[start].Uv, cuts[end].Uv, share), UvAcross = float2.Lerp(cuts[start].UvAcross, cuts[end].UvAcross, share) };

        }

        stations[^1] = stations[^1] with { Centre = vertices[tip].Position };

        return new Ribbon(stations, slot, vertices[foot].Tangent);

        (Dictionary<uint, float> Way, Dictionary<uint, uint> Back) Measure(uint start) {

            var found = new Dictionary<uint, float>();
            var before = new Dictionary<uint, uint>();
            var queue = new PriorityQueue<(uint At, uint From), float>();

            queue.Enqueue((start, start), 0);

            while (queue.TryDequeue(out var step, out var so)) {

                if (!found.TryAdd(step.At, so)) {

                    continue;

                }

                before[step.At] = step.From;

                foreach (var next in links[step.At]) {

                    if (!found.ContainsKey(next)) {

                        queue.Enqueue((next, step.At), so + (vertices[next].Position - vertices[step.At].Position).Length());

                    }

                }

            }

            return (found, before);

        }

        // The line across the blade at a distance from its foot, on the branch that leads to the tip.
        Station? Cut(float at) {

            var pieces = new List<(MeshVertex A, MeshVertex B)>();
            var middle = path.MinBy(v => MathF.Abs(way[v] - at));

            foreach (var face in blade.Faces) {

                var ends = new List<MeshVertex>();

                for (var k = 0; k < 3; k++) {

                    var (a, b) = (corners[face * 3 + k], corners[face * 3 + (k + 1) % 3]);

                    if (way[a] < at != way[b] < at) {

                        ends.Add(Between(vertices[a], vertices[b], (at - way[a]) / (way[b] - way[a])));

                    }

                }

                if (ends.Count == 2) {

                    pieces.Add((ends[0], ends[1]));

                }

            }

            if (pieces.Count == 0) {

                return null;

            }

            // Grown from the piece nearest the way to the tip, end by end.
            var near = pieces.MinBy(p => ((p.A.Position + p.B.Position) * 0.5f - vertices[middle].Position).LengthSquared());
            var line = new List<MeshVertex> { near.A, near.B };

            pieces.Remove(near);

            for (var grown = true; grown;) {

                grown = false;

                foreach (var piece in pieces) {

                    foreach (var (join, end) in new[] { (piece.A, piece.B), (piece.B, piece.A) }) {

                        if ((join.Position - line[^1].Position).LengthSquared() < 1e-12f) {

                            line.Add(end);
                            grown = true;

                        } else if ((join.Position - line[0].Position).LengthSquared() < 1e-12f) {

                            line.Insert(0, end);
                            grown = true;

                        }

                        if (grown) {

                            break;

                        }

                    }

                    if (grown) {

                        pieces.Remove(piece);

                        break;

                    }

                }

            }

            // Only as far as the texture shows the blade.
            const int Samples = 32;

            var shown = Enumerable.Range(0, Samples).Select(i => Along(line, (i + 0.5f) / Samples)).Where(v => Shows(texture, material.AlphaCutoff, v.Uv)).ToArray();
            var (left, right) = shown.Length > 0 ? (shown[0], shown[^1]) : (line[0], line[^1]);
            var heart = shown.Length > 0 ? shown[shown.Length / 2] : Along(line, 0.5f);

            return new Station(heart.Position, (right.Position - left.Position) * 0.5f, heart.Uv, (right.Uv - left.Uv) * (0.5f * Inset), heart.Normal);

        }

        // Among the long ones, the stretch closest in colour to the whole blade.
        (int Start, int End) Straightest() {

            var whole = Mean(Enumerable.Range(0, cuts.Length).Select(i => cuts[i].Uv));
            var best = (Start: 0, End: 0);
            var least = float.MaxValue;
            var longest = 0;

            for (var span = cuts.Length - 1; span > longest * 3 / 5; span--) {

                for (var from = 0; from + span < cuts.Length; from++) {

                    var (a, b) = (cuts[from], cuts[from + span]);

                    if (!Solid(a, b)) {

                        continue;

                    }

                    var off = (Mean(Enumerable.Range(0, cuts.Length).Select(i => float2.Lerp(a.Uv, b.Uv, (float)i / (cuts.Length - 1)))) - whole).LengthSquared();

                    longest = Math.Max(longest, span);

                    if (off < least) {

                        (least, best) = (off, (from, from + span));

                    }

                }

            }

            return best;

        }

        float3 Mean(IEnumerable<float2> places) {

            var (sum, count) = (float3.Zero, 0);

            foreach (var uv in places) {

                if (texture is not null && Shows(texture, material.AlphaCutoff, uv)) {

                    var texel = Texel(texture, uv);

                    sum += new float3(texture.Pixels[texel], texture.Pixels[texel + 1], texture.Pixels[texel + 2]);
                    count++;

                }

            }

            return sum / Math.Max(count, 1);

        }

        bool Solid(in Station a, in Station b) {

            const int Samples = 48;

            for (var i = 0; i <= Samples; i++) {

                var share = (float)i / Samples;
                var uv = float2.Lerp(a.Uv, b.Uv, share);
                var side = float2.Lerp(a.UvAcross, b.UvAcross, share);

                if (!Shows(texture, material.AlphaCutoff, uv) || !Shows(texture, material.AlphaCutoff, uv - side) || !Shows(texture, material.AlphaCutoff, uv + side)) {

                    return false;

                }

            }

            return true;

        }

    }

    private static MeshVertex Between(in MeshVertex a, in MeshVertex b, float t) {

        return new MeshVertex(a.Position + (b.Position - a.Position) * t, float3.NormalizeOrZero(a.Normal + (b.Normal - a.Normal) * t), a.Uv + (b.Uv - a.Uv) * t);

    }

    private static MeshVertex Along(List<MeshVertex> line, float share) {

        var at = share * (line.Count - 1);
        var i = Math.Min((int)at, line.Count - 2);

        return Between(line[i], line[i + 1], at - i);

    }

    private static bool Shows(TextureData? texture, float cutoff, float2 uv) {

        return texture is null || texture.Pixels[Texel(texture, uv) + 3] >= cutoff * 255;

    }

    private static int Texel(TextureData texture, float2 uv) {

        var x = Math.Clamp((int)((uv.X - MathF.Floor(uv.X)) * texture.Width), 0, texture.Width - 1);
        var y = Math.Clamp((int)((uv.Y - MathF.Floor(uv.Y)) * texture.Height), 0, texture.Height - 1);

        return (y * texture.Width + x) * 4;

    }

    private static float3 Linear(TextureData texture, int texel) {

        float Channel(int c) => MathF.Pow(texture.Pixels[texel + c] / 255f, 2.2f);

        return new float3(Channel(0), Channel(1), Channel(2));

    }

    // Those that reach the tuft's bounds hold its outline. The rest come from whichever kind of blade is furthest short of its share, so the tuft keeps its colours, and stand as far as they can from all chosen before.
    private static List<Ribbon> Choose(List<Ribbon> ribbons, int count) {

        if (count >= ribbons.Count) {

            return ribbons;

        }

        var chosen = new List<Ribbon>();
        var apart = Enumerable.Repeat(float.MaxValue, ribbons.Count).ToArray();
        var areas = ribbons.Select(r => (r.Stations[0].Centre - r.Tip).Length() * r.Stations.Sum(s => s.Across.Length())).ToArray();
        var kinds = ribbons.Select(r => ((int)MathF.Round(r.Stations[0].Uv.X * 64), (int)MathF.Round(r.Stations[0].Uv.Y * 64))).ToArray();
        var shares = Enumerable.Range(0, ribbons.Count).GroupBy(i => kinds[i]).ToDictionary(g => g.Key, g => g.Sum(i => areas[i]) / areas.Sum());
        var taken = shares.Keys.ToDictionary(k => k, _ => 0f);

        void Take(int index) {

            if (apart[index] < 0 || chosen.Count == count) {

                return;

            }

            chosen.Add(ribbons[index]);
            taken[kinds[index]] += areas[index];

            for (var i = 0; i < ribbons.Count; i++) {

                apart[i] = MathF.Min(apart[i], (ribbons[i].Tip - ribbons[index].Tip).LengthSquared());

            }

            apart[index] = -1;

        }

        foreach (var reach in new Func<float3, float>[] { p => p.Y, p => p.X, p => -p.X, p => p.Z, p => -p.Z }) {

            Take(Enumerable.Range(0, ribbons.Count).MaxBy(i => ribbons[i].Stations.Max(s => reach(s.Centre))));

        }

        while (chosen.Count < count) {

            var left = Enumerable.Range(0, ribbons.Count).Where(i => apart[i] >= 0).ToArray();
            var total = taken.Values.Sum();
            var kind = left.Select(i => kinds[i]).Distinct().MaxBy(k => shares[k] * total - taken[k]);

            Take(left.Where(i => kinds[i] == kind).MaxBy(i => apart[i]));

        }

        return chosen;

    }

    private static (MeshVertex[] Vertices, uint[] Indices, List<int> Materials) Draw(List<Ribbon> ribbons, float width) {

        var vertices = new List<MeshVertex>();
        var indices = new List<uint>();
        var materials = new List<int>();

        foreach (var ribbon in ribbons) {

            var first = (uint)vertices.Count;
            var last = ribbon.Stations.Length - 1;

            for (var s = 0; s <= last; s++) {

                var station = ribbon.Stations[s];

                if (s == last) {

                    vertices.Add(new MeshVertex(station.Centre, station.Normal, station.Uv) { Tangent = ribbon.Tangent });

                    continue;

                }

                foreach (var side in new[] { -1, 1 }) {

                    var position = station.Centre + station.Across * (side * width);

                    // Wider blades must not reach into the ground.
                    position.Y = MathF.Max(position.Y, 0);
                    vertices.Add(new MeshVertex(position, station.Normal, station.Uv + station.UvAcross * side) { Tangent = ribbon.Tangent });

                }

            }

            for (var s = 0u; s < last; s++) {

                var (a, b, c, d) = (first + s * 2, first + s * 2 + 1, first + s * 2 + 2, first + s * 2 + 3);

                indices.AddRange([a, b, c]);

                if (s < last - 1) {

                    indices.AddRange([b, d, c]);

                }

            }

            materials.AddRange(Enumerable.Repeat(ribbon.Material, last * 2 - 1));

        }

        return ([.. vertices], [.. indices], materials);

    }

    // Takes away the vertices whose loss moves a blade's outline or fold the least, until `target` triangles are left.
    private static void Straighten(MeshVertex[] vertices, List<uint> corners, bool[] alive, List<Blade> blades, int target) {

        var around = new Dictionary<uint, List<int>>();
        var size = new int[blades.Count];
        var scale = new float[blades.Count];
        var owner = new int[alive.Length];
        var remaining = 0;

        for (var b = 0; b < blades.Count; b++) {

            var (low, high) = (new float2(float.MaxValue), new float2(float.MinValue));

            size[b] = blades[b].Faces.Count;
            remaining += size[b];

            foreach (var face in blades[b].Faces) {

                owner[face] = b;

                for (var k = 0; k < 3; k++) {

                    var corner = corners[face * 3 + k];

                    (around.TryGetValue(corner, out var list) ? list : around[corner] = []).Add(face);
                    low = float2.Min(low, vertices[corner].Uv);
                    high = float2.Max(high, vertices[corner].Uv);

                }

            }

            // Metres to a unit of texture: an outline that cuts through the texture's own shape is as wrong as a bent one.
            scale[b] = (blades[b].High - blades[b].Low).Length() / MathF.Max((high - low).Length(), 1e-6f);

        }

        var strayed = new Dictionary<uint, float>();
        var version = new Dictionary<uint, int>();
        var queue = new PriorityQueue<(uint From, uint To, int Version, float Cost), float>();
        var links = new Dictionary<uint, int>();

        // How many living faces each neighbour shares with a vertex: one along the border, two inside.
        void Link(uint v) {

            links.Clear();

            foreach (var face in around[v]) {

                for (var k = 0; k < 3; k++) {

                    var other = corners[face * 3 + k];

                    if (other != v) {

                        links[other] = links.GetValueOrDefault(other) + 1;

                    }

                }

            }

        }

        void Push(uint v) {

            Link(v);

            if (links.Count == 0) {

                return;

            }

            var ends = links.Where(l => l.Value == 1).Select(l => l.Key).ToArray();

            if (ends.Length is not (0 or 2)) {

                return;

            }

            var stamp = version.GetValueOrDefault(v);

            foreach (var to in ends.Length == 2 ? ends : links.Keys.ToArray()) {

                var cost = strayed.GetValueOrDefault(v) + (ends.Length == 2 ? Bend(v, ends[0], ends[1]) : Fold(v, to));

                queue.Enqueue((v, to, stamp, cost), cost);

            }

        }

        // How far a border vertex stands off the straight line between its neighbours, on the blade and on its texture.
        float Bend(uint v, uint a, uint b) {

            var (p, q, r) = (vertices[v], vertices[a], vertices[b]);
            var along = r.Position - q.Position;
            var t = Math.Clamp(float3.Dot(p.Position - q.Position, along) / MathF.Max(along.LengthSquared(), 1e-12f), 0, 1);

            return MathF.Max((p.Position - q.Position - along * t).Length(), (p.Uv - q.Uv - (r.Uv - q.Uv) * t).Length() * scale[owner[around[v][0]]]);

        }

        // How far an inner vertex stands off the faces that would close over it.
        float Fold(uint v, uint to) {

            var most = 0f;

            foreach (var face in around[v]) {

                var (a, b, c) = Moved(face, v, to);
                var normal = float3.NormalizeOrZero(float3.Cross(b - a, c - a));

                most = MathF.Max(most, MathF.Abs(float3.Dot(normal, vertices[v].Position - vertices[to].Position)));

            }

            return most;

        }

        (float3 A, float3 B, float3 C) Moved(int face, uint from, uint to) {

            float3 Corner(int k) => vertices[corners[face * 3 + k] == from ? to : corners[face * 3 + k]].Position;

            return (Corner(0), Corner(1), Corner(2));

        }

        bool Has(int face, uint v) => corners[face * 3] == v || corners[face * 3 + 1] == v || corners[face * 3 + 2] == v;

        bool Collapsible(uint from, uint to) {

            var dying = around[from].Count(f => Has(f, to));

            if (dying == 0 || size[owner[around[from][0]]] - dying < LeastFaces) {

                return false;

            }

            Link(from);

            var near = links.Keys.ToHashSet();

            Link(to);

            if (links.Keys.Count(near.Contains) != dying) {

                return false;

            }

            foreach (var face in around[from]) {

                if (Has(face, to)) {

                    continue;

                }

                var (a, b, c) = Moved(face, from, from);
                var (d, e, f) = Moved(face, from, to);
                var old = float3.Cross(b - a, c - a);
                var now = float3.Cross(e - d, f - d);

                if (float3.Dot(old, now) <= LeastAgreement * old.Length() * now.Length()) {

                    return false;

                }

            }

            return true;

        }

        foreach (var v in around.Keys.ToArray()) {

            Push(v);

        }

        while (remaining > target && queue.TryDequeue(out var edge, out _)) {

            var (from, to, stamp, cost) = edge;

            if (version.GetValueOrDefault(from) != stamp || around[from].Count == 0 || !Collapsible(from, to)) {

                continue;

            }

            Link(from);

            var touched = links.Keys.ToArray();

            foreach (var face in around[from].ToArray()) {

                if (Has(face, to)) {

                    alive[face] = false;
                    size[owner[face]]--;
                    remaining--;

                    for (var k = 0; k < 3; k++) {

                        around[corners[face * 3 + k]].Remove(face);

                    }

                    continue;

                }

                for (var k = 0; k < 3; k++) {

                    if (corners[face * 3 + k] == from) {

                        corners[face * 3 + k] = to;

                    }

                }

                around[to].Add(face);

            }

            around[from].Clear();

            foreach (var v in touched) {

                strayed[v] = MathF.Max(strayed.GetValueOrDefault(v), cost / 2);
                version[v] = version.GetValueOrDefault(v) + 1;
                Push(v);

            }

        }

    }

    // Square metres the tuft hides and its colour in linear light, the mean of what is seen of it from all round, along the ground and from above.
    private static (float Area, float3 Color) Coverage(ModelData model, MeshVertex[] vertices, uint[] indices, List<int> materials) {

        const int Side = 640;
        const int Views = 12;

        var seen = new float4[Side * Side];
        var total = float4.Zero;

        for (var view = 0; view < Views; view++) {

            var (sin, cos) = MathF.SinCos(view * MathF.Tau / Views);
            var (rise, level) = MathF.SinCos(view % 2 == 0 ? 0.08f : 0.6f);
            var right = new float3(cos, 0, -sin);
            var up = new float3(-sin * rise, level, -cos * rise);

            Array.Clear(seen);

            for (var t = 0; t < indices.Length; t += 3) {

                var material = model.Materials[materials[t / 3]];
                var texture = material.BaseColorTexture >= 0 && material.AlphaMode != AlphaMode.Opaque ? model.Textures[material.BaseColorTexture] : null;

                Mark(vertices[indices[t]], vertices[indices[t + 1]], vertices[indices[t + 2]], right, up, texture, material.AlphaCutoff, seen, Side);

            }

            foreach (var texel in seen) {

                total += texel;

            }

        }

        return (total.W * Pixel * Pixel / Views, new float3(total.X, total.Y, total.Z) / MathF.Max(total.W, 1));

    }

    private static void Mark(in MeshVertex va, in MeshVertex vb, in MeshVertex vc, float3 right, float3 up, TextureData? texture, float cutoff, float4[] seen, int side) {

        var (a, b, c) = (Project(va.Position), Project(vb.Position), Project(vc.Position));
        var area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

        if (MathF.Abs(area) < 1e-6f) {

            return;

        }

        var x0 = Math.Max((int)MathF.Min(a.X, MathF.Min(b.X, c.X)), 0);
        var x1 = Math.Min((int)MathF.Max(a.X, MathF.Max(b.X, c.X)), side - 1);
        var y0 = Math.Max((int)MathF.Min(a.Y, MathF.Min(b.Y, c.Y)), 0);
        var y1 = Math.Min((int)MathF.Max(a.Y, MathF.Max(b.Y, c.Y)), side - 1);

        for (var y = y0; y <= y1; y++) {

            for (var x = x0; x <= x1; x++) {

                var p = new float2(x + 0.5f, y + 0.5f);
                var u = ((b.X - p.X) * (c.Y - p.Y) - (b.Y - p.Y) * (c.X - p.X)) / area;
                var v = ((c.X - p.X) * (a.Y - p.Y) - (c.Y - p.Y) * (a.X - p.X)) / area;

                var uv = va.Uv * u + vb.Uv * v + vc.Uv * (1 - u - v);

                if (u >= 0 && v >= 0 && u + v <= 1 && Shows(texture, cutoff, uv)) {

                    seen[y * side + x] = new float4(texture is null ? float3.One : Linear(texture, Texel(texture, uv)), 1);

                }

            }

        }

        float2 Project(float3 p) => new(float3.Dot(p, right) / Pixel + side / 2, float3.Dot(p, up) / Pixel + side / 4);

    }

}
