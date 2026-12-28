using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen;

// Quadric simplification for models put together from countless loose and open pieces, which Decimator leaves alone: edges collapse by place, so that borders and
// texture seams may move along themselves, each corner taking the texture coordinate its own side of the seam has at the other end.
public static class Slimmer {

    // How firmly open borders and seams hold their line against the surfaces beside them.
    private const double BorderWeight = 4;
    private const double SeamWeight = 0.5;

    private const float LeastAgreement = 0.2f;

    private struct Quadric {

        private double _a2, _ab, _ac, _ad, _b2, _bc, _bd, _c2, _cd, _d2;

        public void Plane(double3 n, double d, double weight) {

            _a2 += n.X * n.X * weight;
            _ab += n.X * n.Y * weight;
            _ac += n.X * n.Z * weight;
            _ad += n.X * d * weight;
            _b2 += n.Y * n.Y * weight;
            _bc += n.Y * n.Z * weight;
            _bd += n.Y * d * weight;
            _c2 += n.Z * n.Z * weight;
            _cd += n.Z * d * weight;
            _d2 += d * d * weight;

        }

        public void Add(in Quadric q) {

            _a2 += q._a2;
            _ab += q._ab;
            _ac += q._ac;
            _ad += q._ad;
            _b2 += q._b2;
            _bc += q._bc;
            _bd += q._bd;
            _c2 += q._c2;
            _cd += q._cd;
            _d2 += q._d2;

        }

        // The mean square of how far a point is from its planes.
        public readonly double Spread(double3 p) => Error(p) / Math.Max(_a2 + _b2 + _c2, 1e-12);

        public readonly double Error(double3 p) {

            return _a2 * p.X * p.X + 2 * _ab * p.X * p.Y + 2 * _ac * p.X * p.Z + 2 * _ad * p.X + _b2 * p.Y * p.Y + 2 * _bc * p.Y * p.Z + 2 * _bd * p.Y + _c2 * p.Z * p.Z + 2 * _cd * p.Z + _d2;

        }

    }

    // Expects a model of one mesh whose vertices MeshCleaner.Weld has joined.
    // No surface moves further than about `stray`; what is then still too much goes by whole loose pieces if `prune` is set, those with the most triangles for their size first.
    public static void Reduce(ModelData model, int target, float cell, float stray, bool prune = true) {

        var places = new Dictionary<(int, int, int), int>();
        var points = new List<double3>();
        var place = new int[model.Vertices.Length];

        for (var i = 0; i < place.Length; i++) {

            var p = model.Vertices[i].Position;
            var key = ((int)MathF.Round(p.X / cell), (int)MathF.Round(p.Y / cell), (int)MathF.Round(p.Z / cell));

            if (!places.TryGetValue(key, out place[i])) {

                places[key] = place[i] = points.Count;
                points.Add(new double3(p.X, p.Y, p.Z));

            }

        }

        var corners = new List<uint>(model.Indices.Length);
        var materials = new List<int>(model.Indices.Length / 3);

        foreach (var primitive in model.Primitives) {

            for (var t = primitive.FirstIndex; t + 2 < primitive.FirstIndex + primitive.IndexCount; t += 3) {

                var (a, b, c) = (model.Indices[t], model.Indices[t + 1], model.Indices[t + 2]);

                if (place[a] == place[b] || place[b] == place[c] || place[c] == place[a]) {

                    continue;

                }

                corners.AddRange([a, b, c]);
                materials.Add(primitive.Material);

            }

        }

        var faces = materials.Count;
        var alive = new bool[faces];
        var around = new List<int>[points.Count];
        var quadrics = new Quadric[points.Count];
        var edges = new Dictionary<(int, int), (int Count, uint A, uint B, int Face)>();

        double3 Normal(int face, int from = -1, int to = -1) {

            double3 At(int k) {

                var p = place[corners[face * 3 + k]];

                return points[p == from ? to : p];

            }

            var a = At(0);

            return double3.Cross(At(1) - a, At(2) - a);

        }

        static double Length(double3 v) => Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

        void Hold(int p, int q, int face, double weight) {

            var along = points[q] - points[p];
            var across = double3.Cross(along, Normal(face));
            var length = Length(across);

            if (length < 1e-12) {

                return;

            }

            across = across * (1 / length);

            var d = -double3.Dot(across, points[p]);
            var size = double3.Dot(along, along) * weight;

            quadrics[p].Plane(across, d, size);
            quadrics[q].Plane(across, d, size);

        }

        for (var f = 0; f < faces; f++) {

            alive[f] = true;

            var normal = Normal(f);
            var area = Length(normal);

            for (var k = 0; k < 3; k++) {

                var (a, b) = (corners[f * 3 + k], corners[f * 3 + (k + 1) % 3]);
                var (p, q) = (place[a], place[b]);

                (around[p] ??= []).Add(f);

                if (area > 1e-14) {

                    var unit = normal * (1 / area);

                    quadrics[p].Plane(unit, -double3.Dot(unit, points[p]), area);

                }

                var (key, low, high) = p < q ? ((p, q), a, b) : ((q, p), b, a);

                if (edges.TryGetValue(key, out var edge)) {

                    if (edge.Count == 1 && (edge.A != low || edge.B != high)) {

                        Hold(p, q, f, SeamWeight);
                        Hold(p, q, edge.Face, SeamWeight);

                    }

                    edges[key] = edge with { Count = edge.Count + 1 };

                } else {

                    edges[key] = (1, low, high, f);

                }

            }

        }

        foreach (var ((p, q), edge) in edges) {

            if (edge.Count == 1) {

                Hold(p, q, edge.Face, BorderWeight);

            }

        }

        var version = new int[points.Count];
        var queue = new PriorityQueue<(int From, int To, int Version), double>();
        var neighbours = new HashSet<int>();

        void Push(int from) {

            neighbours.Clear();

            foreach (var f in around[from]) {

                for (var k = 0; k < 3 && alive[f]; k++) {

                    neighbours.Add(place[corners[f * 3 + k]]);

                }

            }

            neighbours.Remove(from);

            foreach (var to in neighbours) {

                if (quadrics[from].Spread(points[to]) <= stray * stray) {

                    queue.Enqueue((from, to, version[from]), quadrics[from].Error(points[to]) + quadrics[to].Error(points[to]));

                }

            }

        }

        for (var p = 0; p < points.Count; p++) {

            if (around[p] is not null) {

                Push(p);

            }

        }

        var remaining = faces;
        var carried = new Dictionary<uint, uint>();
        var touched = new HashSet<int>();

        // What each corner at `from` becomes at `to`, or none where a corner's side of a seam does not reach there.
        bool Carry(int from, int to) {

            carried.Clear();

            foreach (var f in around[from]) {

                if (!alive[f]) {

                    continue;

                }

                var (here, there) = (-1, -1);

                for (var k = 0; k < 3; k++) {

                    here = place[corners[f * 3 + k]] == from ? k : here;
                    there = place[corners[f * 3 + k]] == to ? k : there;

                }

                if (there >= 0) {

                    carried.TryAdd(corners[f * 3 + here], corners[f * 3 + there]);

                    continue;

                }

                var before = Normal(f);
                var after = Normal(f, from, to);
                var sizes = Length(before) * Length(after);

                if (Length(after) > stray * stray / 2 && double3.Dot(before, after) < LeastAgreement * sizes) {

                    return false;

                }

            }

            foreach (var f in around[from]) {

                for (var k = 0; k < 3 && alive[f]; k++) {

                    if (place[corners[f * 3 + k]] == from && !carried.ContainsKey(corners[f * 3 + k])) {

                        return false;

                    }

                }

            }

            return true;

        }

        while (remaining > target && queue.TryDequeue(out var edge, out _)) {

            var (from, to, stamp) = edge;

            if (version[from] != stamp || around[from].Count == 0 || !Carry(from, to)) {

                continue;

            }

            touched.Clear();

            foreach (var f in around[from]) {

                if (!alive[f]) {

                    continue;

                }

                var dies = false;

                for (var k = 0; k < 3; k++) {

                    dies |= place[corners[f * 3 + k]] == to;

                }

                if (dies) {

                    alive[f] = false;
                    remaining--;

                    continue;

                }

                for (var k = 0; k < 3; k++) {

                    if (place[corners[f * 3 + k]] == from) {

                        corners[f * 3 + k] = carried[corners[f * 3 + k]];

                    }

                }

                around[to].Add(f);

            }

            around[from].Clear();
            around[to].RemoveAll(f => !alive[f]);
            quadrics[to].Add(quadrics[from]);
            touched.Add(to);

            foreach (var f in around[to]) {

                for (var k = 0; k < 3; k++) {

                    touched.Add(place[corners[f * 3 + k]]);

                }

            }

            foreach (var p in touched) {

                version[p]++;
                Push(p);

            }

        }

        if (prune && remaining > target) {

            Prune();

        }

        void Prune() {

            var parent = Enumerable.Range(0, points.Count).ToArray();

            int Root(int p) {

                while (parent[p] != p) {

                    p = parent[p] = parent[parent[p]];

                }

                return p;

            }

            for (var f = 0; f < faces; f++) {

                if (alive[f]) {

                    parent[Root(place[corners[f * 3]])] = Root(place[corners[f * 3 + 1]]);
                    parent[Root(place[corners[f * 3 + 1]])] = Root(place[corners[f * 3 + 2]]);

                }

            }

            var pieces = new Dictionary<int, (double3 Low, double3 High, List<int> Faces)>();

            for (var f = 0; f < faces; f++) {

                if (!alive[f]) {

                    continue;

                }

                var root = Root(place[corners[f * 3]]);

                if (!pieces.TryGetValue(root, out var piece)) {

                    piece = (new double3(double.MaxValue), new double3(double.MinValue), []);

                }

                for (var k = 0; k < 3; k++) {

                    var p = points[place[corners[f * 3 + k]]];

                    piece.Low = double3.Min(piece.Low, p);
                    piece.High = double3.Max(piece.High, p);

                }

                piece.Faces.Add(f);
                pieces[root] = piece;

            }

            foreach (var piece in pieces.Values.OrderBy(p => Math.Pow(Length(p.High - p.Low), 2) / p.Faces.Count)) {

                if (remaining <= target) {

                    break;

                }

                foreach (var f in piece.Faces) {

                    alive[f] = false;

                }

                remaining -= piece.Faces.Count;

            }

        }

        var indices = new List<uint>();
        var primitives = new List<PrimitiveData>();

        foreach (var material in model.Primitives.Select(p => p.Material).Distinct()) {

            var first = indices.Count;

            for (var f = 0; f < faces; f++) {

                if (alive[f] && materials[f] == material) {

                    indices.AddRange([corners[f * 3], corners[f * 3 + 1], corners[f * 3 + 2]]);

                }

            }

            if (indices.Count > first) {

                primitives.Add(new PrimitiveData(first, indices.Count - first, material));

            }

        }

        model.Indices = [.. indices];
        model.Primitives = [.. primitives];
        model.Meshes = [new MeshRange(0, primitives.Count, model.Meshes[0].Name)];

    }

}
