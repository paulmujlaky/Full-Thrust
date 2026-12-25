using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen.Vehicles;

// Shapes every launcher is made of. Parts are built in the frames data/design/kits describes: stages from their base on the axis,
// engines from their gimbal pivot with the nozzle towards -Y, ring-mounted parts with +X pointing away from the axis.
public static class RocketKit {

    public const int HullSegments = 96;

    public static MaterialData Paint(string name, float r, float g, float b, float metallic, float roughness, bool doubleSided = false) {

        return new MaterialData { Name = name, BaseColor = new float4(r, g, b, 1), Metallic = metallic, Roughness = roughness, DoubleSided = doubleSided };

    }

    public static float4x4 AtAzimuth(float degrees) => float4x4.CreateRotationY(degrees * MathF.PI / 180);

    // Carries +Y onto the line from one point to another, with the origin at its start.
    public static float4x4 Along(float3 from, float3 to) {

        return float4x4.CreateFromQuaternion(Generators.FromTo(float3.UnitY, float3.Normalize(to - from))) * float4x4.CreateTranslation(from);

    }

    public static void Tube(MeshBuilder mesh, float3 from, float3 to, float radius, int material, int segments = 16, float4x4? transform = null) {

        mesh.Cylinder(radius, 0, (to - from).Length(), material, segments, Along(from, to) * (transform ?? float4x4.Identity));

    }

    public static LatheOptions Round(int segments = HullSegments, float smoothDeg = 40) {

        var options = LatheOptions.Default;

        options.Segments = segments;
        options.SmoothAngleDeg = smoothDeg;

        return options;

    }

    // A surface of revolution between two azimuths, for half shells; angles in degrees from +X towards -Z.
    public static LatheOptions Sector(float fromDeg, float toDeg, int segments = HullSegments / 2) {

        var options = Round(segments);

        options.StartAngle = fromDeg * MathF.PI / 180;
        options.EndAngle = toDeg * MathF.PI / 180;

        return options;

    }

    // Tangent ogive rising from `radius` at y0 over `length`, cut off at `tipRadius` and closed with a rounded cap.
    public static List<float2> Ogive(float radius, float length, float y0, float tipRadius, int steps = 24) {

        var rho = (radius * radius + length * length) / (2 * radius);
        var points = new List<float2>();

        for (var i = 0; i <= steps; i++) {

            var x = length * i / steps;
            var r = MathF.Sqrt(rho * rho - x * x) + radius - rho;

            if (r < tipRadius) {

                break;

            }

            points.Add(new float2(r, y0 + x));

        }

        var last = points[^1];

        // A shallow dome over the opening.
        for (var i = 1; i <= 6; i++) {

            var a = MathF.PI / 2 * i / 6;

            points.Add(new float2(last.X * MathF.Cos(a), last.Y + last.X * 0.6f * MathF.Sin(a)));

        }

        return points;

    }

    // Half an ellipsoid closing a tank: from the rim at y0 bulging by `depth` (negative bulges downwards).
    public static List<float2> Dome(float radius, float y0, float depth, int steps = 10) {

        var points = new List<float2>();

        for (var i = 0; i <= steps; i++) {

            var a = MathF.PI / 2 * i / steps;

            points.Add(new float2(radius * MathF.Cos(a), y0 + depth * MathF.Sin(a)));

        }

        // Profiles run bottom to top.
        if (depth < 0) {

            points.Reverse();

        }

        return points;

    }

    // A bell nozzle hanging from its throat at y = top down to its exit: steep at the throat, nearly straight at the lip.
    public static void Bell(MeshBuilder mesh, float throatRadius, float exitRadius, float top, float bottom, int material, int segments = 32, float4x4? transform = null) {

        const int Steps = 14;

        Span<float2> profile = stackalloc float2[Steps + 1];

        for (var i = 0; i <= Steps; i++) {

            var t = (float)i / Steps;

            // i = 0 is the exit, so the profile runs bottom to top.
            profile[i] = new float2(throatRadius + (exitRadius - throatRadius) * MathF.Pow(1 - t, 0.62f), bottom + (top - bottom) * t);

        }

        mesh.Lathe(profile, material, Round(segments), transform);

    }

    // How an engine's machinery sits above its bell.
    public enum Powerhead {

        // One turbopump beside the chamber, its sooty exhaust duct running down the bell (Merlin).
        GasGenerator,

        // Preburners and pumps stacked on the chamber's axis, wrapped in feed lines (Raptor, BE-3U).
        Stacked,

        // A large pump pack offset to one side with a broad hot-gas duct across to the injector (BE-4).
        SidePack,

    }

    // A rocket engine from its gimbal pivot down: mount, powerhead, chamber, throat and bell. Lengths scale with the pivot-to-exit length.
    // `extension` gives the lower bell, from `extensionFrom` of the way down, its own finish; `flutes` runs that many stiffeners down it
    // and `hoops` rings round it, as thin radiatively cooled vacuum nozzles have.
    public static ModelData Engine(string name, float length, float exitRadius, float chamberRadius, MaterialData bellFinish, Powerhead powerhead,
        MaterialData? extension = null, float extensionFrom = 0.4f, int flutes = 0, int hoops = 0) {

        var mesh = new MeshBuilder();
        var steel = mesh.AddMaterial(Paint("engine-steel", 0.32f, 0.32f, 0.34f, 1, 0.42f));
        var dark = mesh.AddMaterial(Paint("engine-dark", 0.08f, 0.08f, 0.09f, 0.8f, 0.55f));
        var bell = mesh.AddMaterial(bellFinish);
        var skirt = extension is null ? bell : mesh.AddMaterial(extension);

        var throat = chamberRadius * 0.55f;
        var chamberTop = -0.16f * length;
        var chamberBottom = -0.30f * length;
        var throatY = -0.36f * length;

        // Radius and height of the bell `t` of the way from throat to exit.
        float BellRadius(float t) => throat + (exitRadius - throat) * MathF.Pow(t, 0.62f);
        float BellY(float t) => throatY - (length + throatY) * t;

        void BellPart(float from, float to, int material) {

            const int Steps = 12;

            Span<float2> profile = stackalloc float2[Steps + 1];

            for (var i = 0; i <= Steps; i++) {

                // Bottom to top, as the lathe faces outwards that way.
                var t = to + (from - to) * i / Steps;

                profile[i] = new float2(BellRadius(t), BellY(t));

            }

            mesh.Lathe(profile, material, Round(36));

        }

        // Gimbal block and thrust mount.
        mesh.Cylinder(chamberRadius * 0.7f, -0.06f * length, 0, steel, 20);
        mesh.Lathe([new(chamberRadius * 0.7f, chamberTop), new(chamberRadius * 0.9f, -0.06f * length)], steel, Round(24));

        // Chamber narrowing to the throat, with the injector flange on top and a coolant manifold at the throat.
        mesh.Lathe([new(throat, throatY), new(chamberRadius, chamberBottom), new(chamberRadius, chamberTop), new(chamberRadius * 0.7f, chamberTop)], steel, Round(28));
        Torus(mesh, chamberRadius, chamberTop, chamberRadius * 0.12f, steel);
        Torus(mesh, throat * 1.15f, throatY, chamberRadius * 0.1f, steel);

        if (extension is null) {

            BellPart(0, 1, bell);

        } else {

            BellPart(0, extensionFrom, bell);
            BellPart(extensionFrom, 1, skirt);

            // Bolted joint between the cooled nozzle and its extension.
            Torus(mesh, BellRadius(extensionFrom), BellY(extensionFrom), 0.012f * length, steel, 48);

        }

        // Manifold where the bell's coolant enters, and the stiffened lip.
        Torus(mesh, BellRadius(extension is null ? 0.42f : extensionFrom * 0.5f), BellY(extension is null ? 0.42f : extensionFrom * 0.5f), chamberRadius * 0.13f, steel);
        Torus(mesh, exitRadius, -length + 0.008f * length, 0.008f * length, skirt, 48);

        for (var i = 0; i < flutes; i++) {

            var turn = float4x4.CreateRotationY(MathF.Tau * i / flutes);
            var top = extensionFrom + 0.03f;

            Tube(mesh, new float3(BellRadius(top), BellY(top), 0), new float3(BellRadius(0.97f), BellY(0.97f), 0), 0.006f * length, skirt, 6, turn);

        }

        for (var i = 1; i <= hoops; i++) {

            var t = extensionFrom + (1 - extensionFrom) * i / (hoops + 1);

            Torus(mesh, BellRadius(t), BellY(t), 0.01f * length, dark, 48);

        }

        switch (powerhead) {

            case Powerhead.GasGenerator: {

                var pump = new float3(chamberRadius * 2.3f, chamberTop - 0.03f * length, 0);

                Tube(mesh, pump + new float3(0, 0.07f * length, 0), pump - new float3(0, 0.12f * length, 0), chamberRadius * 0.75f, steel, 20);
                Tube(mesh, pump + new float3(0, 0.04f * length, 0), new float3(0, chamberTop + 0.03f * length, 0), chamberRadius * 0.3f, dark, 12);

                // Turbine exhaust, dumped overboard beside the bell.
                Tube(mesh, pump - new float3(0, 0.12f * length, 0), new float3(pump.X + chamberRadius * 0.3f, throatY - 0.22f * length, 0), chamberRadius * 0.26f, dark, 12);

                // Fuel line down to the bell's manifold on the far side.
                Tube(mesh, new float3(-chamberRadius * 1.5f, chamberTop, 0), new float3(-BellRadius(0.42f), BellY(0.42f), 0), chamberRadius * 0.16f, steel, 10);
                Tube(mesh, new float3(0, chamberTop + 0.02f * length, 0), new float3(-chamberRadius * 1.5f, chamberTop, 0), chamberRadius * 0.16f, steel, 10);

                break;

            }

            case Powerhead.Stacked: {

                // Preburner on the axis above the injector, a pump either side, and the lines that loop between them.
                Tube(mesh, new float3(0, chamberTop, 0), new float3(0, -0.05f * length, 0), chamberRadius * 0.62f, steel, 20);

                foreach (var side in (ReadOnlySpan<float>)[-1, 1]) {

                    var pump = new float3(side * chamberRadius * 1.9f, chamberTop + 0.02f * length, side * chamberRadius * 0.5f);

                    Tube(mesh, pump + new float3(0, 0.07f * length, 0), pump - new float3(0, 0.07f * length, 0), chamberRadius * 0.55f, steel, 16);
                    Tube(mesh, pump + new float3(0, 0.05f * length, 0), new float3(0, -0.07f * length, 0), chamberRadius * 0.24f, dark, 10);
                    Tube(mesh, pump - new float3(0, 0.07f * length, 0), new float3(side * chamberRadius * 0.95f, chamberBottom, 0), chamberRadius * 0.24f, steel, 10);
                    Tube(mesh, pump - new float3(0, 0.05f * length, 0), new float3(side * BellRadius(0.2f), BellY(0.2f), side * chamberRadius * 0.9f), chamberRadius * 0.14f, steel, 8);

                }

                break;

            }

            case Powerhead.SidePack: {

                var pack = new float3(chamberRadius * 2.6f, chamberTop + 0.01f * length, 0);

                // Turbopump and preburner as one tall pack, with the hot-gas duct arching across to the injector.
                Tube(mesh, pack + new float3(0, 0.11f * length, 0), pack - new float3(0, 0.13f * length, 0), chamberRadius * 0.95f, steel, 24);
                Tube(mesh, pack + new float3(0, 0.11f * length, 0), pack + new float3(0, 0.15f * length, 0), chamberRadius * 0.6f, dark, 16);
                Tube(mesh, pack + new float3(-chamberRadius * 0.5f, 0.06f * length, 0), new float3(chamberRadius * 0.5f, chamberTop + 0.07f * length, 0), chamberRadius * 0.5f, steel, 16);
                Tube(mesh, new float3(chamberRadius * 0.5f, chamberTop + 0.07f * length, 0), new float3(0, chamberTop, 0), chamberRadius * 0.5f, steel, 16);

                // Methane feed down to the nozzle's manifold.
                Tube(mesh, pack - new float3(0, 0.13f * length, 0), new float3(BellRadius(0.42f), BellY(0.42f), 0), chamberRadius * 0.3f, steel, 12);
                Tube(mesh, new float3(-chamberRadius * 1.4f, chamberTop + 0.04f * length, 0), new float3(-BellRadius(0.3f), BellY(0.3f), 0), chamberRadius * 0.2f, dark, 10);

                break;

            }

        }

        return mesh.Build(name);

    }

    public static void Torus(MeshBuilder mesh, float radius, float y, float tube, int material, int segments = 32, float4x4? transform = null) {

        const int Around = 8;

        Span<float2> profile = stackalloc float2[Around + 1];

        for (var i = 0; i <= Around; i++) {

            // Starting on the inside going down and round, so the surface faces outwards.
            var a = MathF.PI + MathF.Tau * i / Around;

            profile[i] = new float2(radius + tube * MathF.Cos(a), y - tube * MathF.Sin(a));

        }

        var options = Round(segments, 80);

        mesh.Lathe(profile, material, options, transform);

    }

    // A lattice fin lying in the YZ plane, hanging from its hinge at the origin towards -Y, as it stows against a hull.
    // `teeth` chevrons scallop the tip, as on the cast titanium fins; 0 leaves it square. `root` is the yoke's reach from hinge to frame.
    public static ModelData GridFin(string name, float width, float length, float depth, int cells, MaterialData finish, int teeth = 1, float root = -1) {

        var mesh = new MeshBuilder();
        var metal = mesh.AddMaterial(finish);
        var half = width / 2;
        var offset = depth * 0.6f;
        var wall = 0.012f * width + 0.006f;
        var rim = wall * 2.5f;

        root = root < 0 ? 0.22f * length : root;

        // Frame: straight sides and root, and the tip.
        Slat(mesh, new float3(offset, -root, -half), new float3(offset, -root - length, -half), depth, rim, metal);
        Slat(mesh, new float3(offset, -root, half), new float3(offset, -root - length, half), depth, rim, metal);
        Slat(mesh, new float3(offset, -root, -half), new float3(offset, -root, half), depth, rim, metal);

        if (teeth <= 0) {

            Slat(mesh, new float3(offset, -root - length, -half), new float3(offset, -root - length, half), depth, rim, metal);

        } else {

            var tooth = width / teeth;

            for (var i = 0; i < teeth; i++) {

                var z = -half + tooth * i;
                var notch = new float3(offset, -root - length + 0.35f * tooth, z + tooth * 0.5f);

                Slat(mesh, new float3(offset, -root - length, z), notch, depth, rim, metal);
                Slat(mesh, notch, new float3(offset, -root - length, z + tooth), depth, rim, metal);

            }

        }

        // Diagonal lattice, clipped to the frame.
        var pitch = width / cells;

        for (var i = -cells * 3; i <= cells * 3; i++) {

            for (var sign = -1; sign <= 1; sign += 2) {

                // Lines z = sign * (y + root) + i * pitch, between y = -root and y = -root - length.
                var z0 = i * pitch;
                var z1 = z0 - sign * length;
                var a = new float3(offset, -root, z0);
                var b = new float3(offset, -root - length, z1);

                if (Clip(ref a, ref b, half)) {

                    Slat(mesh, a, b, depth, wall, metal);

                }

            }

        }

        // Yoke from the hinge to the frame, round its pivot.
        Slat(mesh, new float3(offset, 0, -half * 0.3f), new float3(offset, -root, -half * 0.75f), depth * 1.1f, 0.09f * width, metal);
        Slat(mesh, new float3(offset, 0, half * 0.3f), new float3(offset, -root, half * 0.75f), depth * 1.1f, 0.09f * width, metal);
        Tube(mesh, new float3(offset, 0, -half * 0.45f), new float3(offset, 0, half * 0.45f), depth * 0.55f, metal, 16);

        return mesh.Build(name);

    }

    private static bool Clip(ref float3 a, ref float3 b, float half) {

        // Both ends share x; trim the segment to |z| <= half.
        var d = b - a;

        float t0 = 0, t1 = 1;

        if (MathF.Abs(d.Z) < 1e-6f) {

            return MathF.Abs(a.Z) <= half;

        }

        var enter = (-half - a.Z) / d.Z;
        var leave = (half - a.Z) / d.Z;

        if (enter > leave) {

            (enter, leave) = (leave, enter);

        }

        t0 = MathF.Max(t0, enter);
        t1 = MathF.Min(t1, leave);

        if (t1 - t0 < 0.02f) {

            return false;

        }

        (a, b) = (a + d * t0, a + d * t1);

        return true;

    }

    // A flat bar between two points in a plane of constant x: `depth` through the plane, `thickness` across the bar.
    public static void Slat(MeshBuilder mesh, float3 from, float3 to, float depth, float thickness, int material) {

        var length = (to - from).Length();

        // Turn +Y onto the bar about X, which keeps the bar's depth along X.
        var direction = (to - from) / length;
        var angle = MathF.Atan2(direction.Z, direction.Y);

        mesh.Box(new float3(-depth / 2, 0, -thickness / 2), new float3(depth / 2, length, thickness / 2), material, float4x4.CreateRotationX(angle) * float4x4.CreateTranslation(from));

    }

    // A panel wrapped round a hull of `hullRadius`, given as rows of (y, half-width, stand-off), in a part frame whose origin sits on the hull's skin with +X outwards.
    public static void Wrap(MeshBuilder mesh, ReadOnlySpan<float3> rows, float hullRadius, int material, int across = 10) {

        var first = new uint[rows.Length, across + 1];

        for (var r = 0; r < rows.Length; r++) {

            var (y, halfWidth, standOff) = (rows[r].X, rows[r].Y, rows[r].Z);
            var radius = hullRadius + standOff;

            for (var i = 0; i <= across; i++) {

                var t = (float)i / across * 2 - 1;
                var angle = t * halfWidth / hullRadius;

                // Bulge the middle outwards so the panel reads as a fairing rather than a decal.
                var bulge = standOff * 0.6f * (1 - t * t);
                var normal = new float3(MathF.Cos(angle), 0, MathF.Sin(angle));
                var position = normal * (radius + bulge) - new float3(hullRadius, 0, 0) + new float3(0, y, 0);

                first[r, i] = mesh.Vertex(new MeshVertex(position, normal, new float2(t * 0.5f + 0.5f, -y)));

            }

        }

        for (var r = 0; r + 1 < rows.Length; r++) {

            for (var i = 0; i < across; i++) {

                mesh.Triangle(first[r, i], first[r + 1, i], first[r + 1, i + 1], material);
                mesh.Triangle(first[r, i], first[r + 1, i + 1], first[r, i + 1], material);

            }

        }

    }

    // A convex outline in the XY plane, given counter-clockwise seen from +Z, extruded to `thickness` about z = 0: flaps, fins, strakes.
    // The +Z face, the -Z face and the rim can each take their own material; texture coordinates are the outline's metres over `uvMetres`.
    public static void Prism(MeshBuilder mesh, ReadOnlySpan<float2> outline, float thickness, int front, int back = -1, int rim = -1, float2? uvMetres = null) {

        var half = thickness / 2;
        var scale = uvMetres ?? new float2(1, 1);

        back = back < 0 ? front : back;
        rim = rim < 0 ? back : rim;

        for (var side = -1; side <= 1; side += 2) {

            var normal = new float3(0, 0, side);
            var first = (uint)0;

            for (var i = 0; i < outline.Length; i++) {

                var index = mesh.Vertex(new MeshVertex(new float3(outline[i].X, outline[i].Y, half * side), normal, new float2(outline[i].X / scale.X, -outline[i].Y / scale.Y)));

                if (i == 0) {

                    first = index;

                } else if (i >= 2) {

                    if (side > 0) {

                        mesh.Triangle(first, index - 1, index, front);

                    } else {

                        mesh.Triangle(first, index, index - 1, back);

                    }

                }

            }

        }

        for (var i = 0; i < outline.Length; i++) {

            var a = outline[i];
            var b = outline[(i + 1) % outline.Length];

            mesh.Quad(new float3(a.X, a.Y, half), new float3(a.X, a.Y, -half), new float3(b.X, b.Y, -half), new float3(b.X, b.Y, half), rim, 0, 1);

        }

    }

    // A wing-like plate: a convex outline in the XY plane, counter-clockwise seen from +Z, with its root along x = 0. It is `thickness`
    // deep at the root, thins to `tipShare` of that at its greatest reach, and is bevelled to a sharp edge all round but the root.
    public static void Blade(MeshBuilder mesh, ReadOnlySpan<float2> outline, float thickness, int front, int back = -1, float tipShare = 0.5f, float2? uvMetres = null) {

        var scale = uvMetres ?? new float2(1, 1);
        var centre = float2.Zero;
        var reach = 1e-3f;

        back = back < 0 ? front : back;

        foreach (var point in outline) {

            centre += point / outline.Length;
            reach = MathF.Max(reach, point.X);

        }

        var edge = new float3[outline.Length];
        var crown = new float3[outline.Length];

        for (var i = 0; i < outline.Length; i++) {

            var point = outline[i];
            var atRoot = point.X <= 1e-4f;
            var inner = atRoot ? new float2(point.X, centre.Y + (point.Y - centre.Y) * 0.94f) : centre + (point - centre) * 0.72f;

            edge[i] = new float3(point.X, point.Y, 0);
            crown[i] = new float3(inner.X, inner.Y, 0.5f * thickness * float.Lerp(1, tipShare, Math.Clamp(inner.X / reach, 0, 1)));

        }

        void Face(float3 a, float3 b, float3 c, int material) {

            var normal = float3.Cross(b - a, c - a);

            if (normal.Length() < 1e-7f) {

                return;

            }

            normal = float3.Normalize(normal);

            MeshVertex At(float3 p) => new(p, normal, new float2(p.X / scale.X, -p.Y / scale.Y));

            mesh.Triangle(mesh.Vertex(At(a)), mesh.Vertex(At(b)), mesh.Vertex(At(c)), material);

        }

        static float3 Flip(float3 p) => new(p.X, p.Y, -p.Z);

        for (var i = 0; i < outline.Length; i++) {

            var j = (i + 1) % outline.Length;

            if (i >= 1 && i + 1 < outline.Length) {

                Face(crown[0], crown[i], crown[i + 1], front);
                Face(Flip(crown[0]), Flip(crown[i + 1]), Flip(crown[i]), back);

            }

            Face(edge[i], edge[j], crown[j], front);
            Face(edge[i], crown[j], crown[i], front);
            Face(edge[j], edge[i], Flip(crown[j]), back);
            Face(Flip(crown[j]), edge[i], Flip(crown[i]), back);

        }

    }

    // Lathe settings for a skinned hull: the texture wraps `repeats` times round and covers `tileHeight` metres of height.
    public static LatheOptions Skin(float tileHeight, float repeats = 1, int segments = HullSegments) {

        var options = Round(segments);

        options.URepeat = repeats;
        options.VMetres = tileHeight;

        return options;

    }

    // A welded barrel: rings of sheet with a shallow groove at each seam, over all or part of the circumference.
    public static void RingedHull(MeshBuilder mesh, float radius, float bottom, float top, float ringHeight, int material, LatheOptions? options = null) {

        var profile = new List<float2> { new(radius, bottom) };

        for (var y = bottom + ringHeight; y < top - 0.2f; y += ringHeight) {

            profile.Add(new float2(radius, y - 0.03f));
            profile.Add(new float2(radius - 0.012f, y));
            profile.Add(new float2(radius, y + 0.03f));

        }

        profile.Add(new float2(radius, top));

        var lathe = options ?? Round();

        lathe.SmoothAngleDeg = 8;
        mesh.Lathe(profile.ToArray(), material, lathe);

    }

    // The same model turned or moved, for parts built in one orientation and used in another.
    public static ModelData Placed(ModelData model, float4x4 transform) {

        var mesh = new MeshBuilder();

        mesh.Append(model, transform);

        return mesh.Build(model.Name);

    }

    // A representative satellite standing on its adapter at `floor`, sized by `scale`.
    public static ModelData Satellite(float floor, float scale) {

        var mesh = new MeshBuilder();
        var foil = mesh.AddMaterial(Paint("foil", 0.75f, 0.58f, 0.22f, 1, 0.35f));
        var panel = mesh.AddMaterial(Paint("solar-panel", 0.03f, 0.04f, 0.10f, 0.3f, 0.25f));
        var white = mesh.AddMaterial(Paint("white", 0.85f, 0.85f, 0.85f, 0, 0.5f));
        var s = scale;

        mesh.Cylinder(0.79f * s, floor, floor + 0.25f * s, white, 32);
        mesh.Box(new float3(-1.2f * s, floor + 0.25f * s, -1.1f * s), new float3(1.2f * s, floor + 4.0f * s, 1.1f * s), foil);
        mesh.Box(new float3(-1.1f * s, floor + 0.5f * s, 1.14f * s), new float3(1.1f * s, floor + 3.8f * s, 1.26f * s), panel);
        mesh.Box(new float3(-1.1f * s, floor + 0.5f * s, -1.26f * s), new float3(1.1f * s, floor + 3.8f * s, -1.14f * s), panel);

        // Stowed reflector on top.
        mesh.Lathe([new(0.15f * s, floor + 4.0f * s), new(1.0f * s, floor + 4.5f * s), new(1.02f * s, floor + 4.52f * s)], white, Round(40));
        Tube(mesh, new float3(0, floor + 4.0f * s, 0), new float3(0, floor + 5.0f * s, 0), 0.05f * s, white, 8);

        return mesh.Build("payload");

    }

}
