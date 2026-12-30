using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen.Grounds;

// What sets single buildings apart: sides out of photographs, bands, piers, and ULA's tower.
public sealed partial class FacilityMesh {

    // Metres between the flashings that run up a metal wall.
    private const float Bay = 7.6f;

    // Storeys and panes in one laying of Facade006, and the share of a storey its glass starts and ends at.
    private const int GlazedStoreys = 8;
    private const int GlazedPanes = 14;
    private const float GlassFrom = 0.13f;
    private const float GlassTo = 0.88f;
    private const float PaneWidth = 1.5f;

    private int Glazing => Set("Facade006");

    // A texture set as it is, colour and all.
    private int Set(string set) {

        if (!_materials.TryGetValue(set, out var index)) {

            _materials[set] = index = Mesh.AddMaterial(TextureSets.Load(Mesh, set, Folder(set), 1024));

        }

        return index;

    }

    private string Folder(string set) => new[] { Path.Combine(_repository, "data", "models", "polyhaven", set), Path.Combine(_repository, "external", "ambientcg", set) }.First(Directory.Exists);

    private int Photo(string photo, double[][] corners, int width, int height, float3 paint, bool mirrored = false, float contrast = 1) {

        var name = $"photo-{photo}-{corners[0][0]}-{corners[0][1]}";

        if (_materials.TryGetValue(name, out var index)) {

            return index;

        }

        var texture = PhotoWall.Load(Path.Combine(_repository, "external", "photos", photo + ".jpg"), corners, width, height, paint, contrast);

        return _materials[name] = Mesh.AddMaterial(new MaterialData { Name = name, BaseColorTexture = Mesh.AddTexture(mirrored ? PhotoWall.Mirrored(texture) : texture), Roughness = 0.7f });

    }

    // Where a wall from a to b looks, in degrees from north.
    private static double Bearing(float2 a, float2 b) => (Math.Atan2(-(b.Y - a.Y), -(b.X - a.X)) * 180 / Math.PI + 360) % 360;

    private static bool Looks(float2 a, float2 b, double bearing) => Math.Abs((Bearing(a, b) - bearing + 540) % 360 - 180) < 20;

    // The side of a building that looks one way: the longest wall that does, with those that go on in line with it.
    private static (float2 A, float2 B)? Side(float2[] ring, double bearing) {

        var walls = ring.Select((a, i) => (A: a, B: ring[(i + 1) % ring.Length])).Where(w => Looks(w.A, w.B, bearing)).OrderByDescending(w => (w.B - w.A).Length()).ToArray();

        if (walls.Length == 0) {

            return null;

        }

        var (first, along) = (walls[0].A, float2.Normalize(walls[0].B - walls[0].A));
        var across = new float2(-along.Y, along.X);
        var reach = walls.Where(w => MathF.Abs(float2.Dot(w.A - first, across)) < 1.5f).SelectMany(w => new[] { float2.Dot(w.A - first, along), float2.Dot(w.B - first, along) }).ToArray();

        return (first + along * reach.Min(), first + along * reach.Max());

    }

    private void Faces(float2[] ring, float height, float3 color, List<GroundFace> faces, Func<float2, float, float3> at) {

        foreach (var face in faces) {

            if (Side(ring, face.Bearing) is not var (a, b)) {

                throw new InvalidDataException($"No wall looks {face.Bearing} degrees.");

            }

            var length = (b - a).Length();
            var along = (b - a) / length;
            var off = new float2(-along.Y, along.X) * 0.09f;
            var low = height * (float)face.From;
            var (tall, wide) = (height - low, 2048);

            if (face.Photo is { } photo) {

                var rows = tall / length > 0.35f ? 1024 : tall / length > 0.18f ? 512 : 256;

                Sheet(at(a + off, low), at(b + off, low), at(b + off, height), at(a + off, height), Photo(photo, face.Corners, wide, rows, color), new float2(0, -1), new float2(1, 0));

                continue;

            }

            if (face.Set == "GlassWall") {

                Curtain(a + off, b + off, low, height * (float)face.To, at);

                if (face.Emblem is [var share, var up, var across]) {

                    Emblem(a + off * 3 + along * (length * (float)share), along, low + tall * (float)up, (float)across, at);

                }

                continue;

            }

            if (face.Color is [var red, var green, var blue]) {

                Sheet(at(a + off, low), at(b + off, low), at(b + off, height), at(a + off, height), Painted(face.Set!, new float3((float)red, (float)green, (float)blue), 1, 0), float2.Zero, new float2(length, tall) / 2);

                continue;

            }

            Sheet(at(a + off, low), at(b + off, low), at(b + off, height), at(a + off, height), Set(face.Set!), float2.Zero, new float2(length / (float)face.Tile[0], tall / (float)face.Tile[1]));

        }

    }

    // A short bar crossed by a long stroke that thins out as it sweeps up to the right.
    private void Emblem(float2 middle, float2 along, float high, float across, Func<float2, float, float3> at) {

        const int Steps = 14;
        const float Tall = 0.43f;

        var white = Plain("emblem", new float3(0.82f, 0.82f, 0.81f), 0.4f);

        float3 Point(float x, float y) => at(middle + along * ((x - 0.5f) * across), high + (y - Tall / 2) * across);

        Sheet(Point(0.3f, 0), Point(0.46f, 0), Point(0.15f, 0.27f), Point(0, 0.27f), white, float2.Zero, new float2(1, 1));

        for (var i = 0; i < Steps; i++) {

            var (a, b) = (Stroke((float)i / Steps), Stroke((i + 1f) / Steps));

            Sheet(Point(a.X, a.Y), Point(a.X + a.Z, a.Y), Point(b.X + b.Z, b.Y), Point(b.X, b.Y), white, float2.Zero, new float2(1, 1));

        }

        // Left edge and height, and how wide it is there.
        float3 Stroke(float t) => new(2 * t * (1 - t) * 0.3f + t * t, 2 * t * (1 - t) * 0.33f + t * t * Tall, 0.17f * (1 - t));

    }

    // A wall all of dark glass, with thin bars between its panes and a line at every floor.
    private void Curtain(float2 a, float2 b, float low, float top, Func<float2, float, float3> at) {

        const float Pane = 1.55f;
        const float Floor = 3.65f;

        var length = (b - a).Length();
        var along = (b - a) / length;
        var off = new float2(-along.Y, along.X) * 0.07f;
        var bar = Plain("mullion", new float3(0.10f, 0.115f, 0.125f), 0.4f, 0.4f);
        var panes = Math.Max((int)MathF.Round(length / Pane), 1);

        Sheet(at(a, low), at(b, low), at(b, top), at(a, top), Glass, float2.Zero, new float2(1, 1));

        for (var i = 0; i <= panes; i++) {

            var middle = a + along * (length * i / panes) + off;

            Sheet(at(middle - along * 0.035f, low), at(middle + along * 0.035f, low), at(middle + along * 0.035f, top), at(middle - along * 0.035f, top), bar, float2.Zero, new float2(1, 1));

        }

        for (var y = low + Floor; y < top - 1; y += Floor) {

            Sheet(at(a + off, y - 0.09f), at(b + off, y - 0.09f), at(b + off, y + 0.09f), at(a + off, y + 0.09f), bar, float2.Zero, new float2(1, 1));

        }

    }

    // Flashings up a metal wall and the drip edge at its head.
    private void Flashings(float2 a, float2 b, float top, float3 color, Func<float2, float, float3> at) {

        var length = (b - a).Length();

        if (length < 4) {

            return;

        }

        var along = (b - a) / length;
        var off = new float2(-along.Y, along.X) * 0.05f;
        var paint = Plain($"flashing-{(int)(color.X * 255):x2}{(int)(color.Y * 255):x2}{(int)(color.Z * 255):x2}", color * 0.72f, 0.55f);

        Sheet(at(a + off, top - 0.32f), at(b + off, top - 0.32f), at(b + off, top), at(a + off, top), paint, float2.Zero, new float2(1, 1));

        for (var i = 0; i <= (int)(length / Bay); i++) {

            var middle = a + along * (length * i / Math.Max((int)(length / Bay), 1)) + off;

            Sheet(at(middle - along * 0.09f, 0), at(middle + along * 0.09f, 0), at(middle + along * 0.09f, top), at(middle - along * 0.09f, top), paint, float2.Zero, new float2(1, 1));

        }

    }

    private void Trim(float2 a, float2 b, float top, double[] trim, Func<float2, float, float3> at) {

        var along = float2.Normalize(b - a);
        var off = new float2(-along.Y, along.X) * 0.12f;
        var color = new float3((float)trim[0], (float)trim[1], (float)trim[2]);
        var low = top - (float)trim[3];

        Sheet(at(a + off, low), at(b + off, low), at(b + off, top), at(a + off, top), Painted("box_profile_metal_sheet", color, 1, 0), new float2(0, low) / 2, new float2((b - a).Length(), top) / 2);

    }

    private void Piers(float2 a, float2 b, float top, float apart, float3 color, Func<float2, float, float3> at) {

        var length = (b - a).Length();
        var count = (int)MathF.Round(length / apart);

        for (var i = 0; i <= count && count > 0; i++) {

            var along = (b - a) / length;

            Block(a + along * (length * i / count) + new float2(-along.Y, along.X) * 0.3f, along, new float2(0.35f, 0.45f), -Buried, top, Painted("concrete_wall_008", color, 1, 0), at);

        }

    }

    // ULA's Vertical Integration Facility: a white tower open to the pad for all its height, its front corners cut back to bare trusses under a closed head.
    private void Vertical(float2[] ring, float height, GroundBuilding look, Func<float2, float, float3> at) {

        const float Corner = 4.2f;
        const float Slot = 6;
        const float Deep = 7;
        const float Back = 19;

        if (Side(ring, look.Door ?? 0) is not var (a, b)) {

            return;

        }

        var width = (b - a).Length();
        var along = (b - a) / width;
        var inward = new float2(along.Y, -along.X);
        var depth = ring.Max(p => float2.Dot(p - a, inward));
        var (left, right) = (width / 2 - Slot, width / 2 + Slot);
        var (head, lintel) = (height * 0.79f, height * 0.88f);
        var panel = Photo("KSC-20210717-PH-BOE01_0003", [[40, 1700], [1090, 1700], [1090, 3936], [40, 3936]], 512, 1024, new float3(0.62f, 0.62f, 0.605f), true, 0.35f);
        var tile = new float2(13.2f, 26);
        var inside = Plain("vif-steel", new float3(0.10f, 0.11f, 0.12f), 0.6f, 0.3f);

        float3 P(float u, float v, float y) => at(a + along * u + inward * v, y);

        void Part(float u0, float u1, float v0, float v1, float y0, float y1, int material) {

            Face(new(u0, v0), new(u1, v0));
            Face(new(u1, v0), new(u1, v1));
            Face(new(u1, v1), new(u0, v1));
            Face(new(u0, v1), new(u0, v0));
            Flat(P(u0, v0, y1), P(u1, v0, y1), P(u1, v1, y1), new(u0, v0), new(u1, v0), new(u1, v1), material, 13);
            Flat(P(u0, v0, y1), P(u1, v1, y1), P(u0, v1, y1), new(u0, v0), new(u1, v1), new(u0, v1), material, 13);
            Flat(P(u0, v0, y0), P(u1, v1, y0), P(u1, v0, y0), new(u0, v0), new(u1, v1), new(u1, v0), material, 13);
            Flat(P(u0, v0, y0), P(u0, v1, y0), P(u1, v1, y0), new(u0, v0), new(u0, v1), new(u1, v1), material, 13);

            void Face(float2 from, float2 to) => Sheet(P(from.X, from.Y, y0), P(to.X, to.Y, y0), P(to.X, to.Y, y1), P(from.X, from.Y, y1), material, new float2(from.X + from.Y, y0) / tile, new float2(from.X + from.Y + (to - from).Length(), y1) / tile);

        }

        Part(0, width, Back, depth, -Buried, height, panel);
        Part(0, left, Deep, Back, -Buried, height, panel);
        Part(right, width, Deep, Back, -Buried, height, panel);
        Part(Corner, left, 0, Deep, -Buried, height, panel);
        Part(right, width - Corner, 0, Deep, -Buried, height, panel);
        Part(0, Corner, 0, Deep, head, height, panel);
        Part(width - Corner, width, 0, Deep, head, height, panel);
        Part(left, right, 0, Back, lintel, height, panel);

        // The slot's lining, and the platforms that close round a rocket.
        Sheet(P(left, Back - 0.05f, 0), P(right, Back - 0.05f, 0), P(right, Back - 0.05f, lintel), P(left, Back - 0.05f, lintel), inside, float2.Zero, new float2(1, 1));
        Sheet(P(left + 0.05f, 1, 0), P(left + 0.05f, Back, 0), P(left + 0.05f, Back, lintel), P(left + 0.05f, 1, lintel), inside, float2.Zero, new float2(1, 1));
        Sheet(P(right - 0.05f, Back, 0), P(right - 0.05f, 1, 0), P(right - 0.05f, 1, lintel), P(right - 0.05f, Back, lintel), inside, float2.Zero, new float2(1, 1));

        for (var y = 9f; y < lintel - 4; y += 6.4f) {

            Part(left, left + 2.6f, 2.5f, Back, y, y + 0.45f, Steel);
            Part(right - 2.6f, right, 2.5f, Back, y, y + 0.45f, Steel);
            Part(left + 2.6f, right - 2.6f, 15.5f, Back, y, y + 0.45f, Steel);

            foreach (var x in (ReadOnlySpan<float>)[left + 2.5f, right - 2.5f]) {

                Mesh.Pipe(P(x, 2.6f, y + 1.5f), P(x, 15.4f, y + 1.5f), 0.05f, White, 5);

            }

        }

        // The trusses at the corners.
        const int Bays = 11;

        for (var i = 0; i < Bays; i++) {

            var (low, high) = (head * i / Bays, head * (i + 1) / Bays);

            foreach (var (edge, wall) in (ReadOnlySpan<(float, float)>)[(0.3f, Corner), (width - 0.3f, width - Corner)]) {

                Mesh.Strut(P(edge, 0.3f, i == 0 ? -1 : low), P(edge, 0.3f, high), 0.5f, Steel);
                Mesh.Strut(P(edge, 0.3f, high), P(wall, 0.3f, high), 0.3f, Steel);
                Mesh.Strut(P(edge, 0.3f, high), P(edge, Deep, high), 0.3f, Steel);
                Mesh.Strut(P(edge, 0.3f, i % 2 == 0 ? low : high), P(wall, 0.3f, i % 2 == 0 ? high : low), 0.22f, Steel);
                Mesh.Strut(P(edge, 0.3f, i % 2 == 0 ? low : high), P(edge, Deep, i % 2 == 0 ? high : low), 0.22f, Steel);

            }

        }

        // The flag hangs on both sides of the head, its stripes downwards.
        var flag = Photo("SpaceX_Hangar", [[682, 1058], [682, 1500], [932, 1468], [932, 1018]], 512, 1024, new float3(0.6f, 0.6f, 0.58f));
        var (flagLow, flagHigh) = (height * 0.80f, height * 0.97f);
        const float FlagWide = 8.4f;

        Sheet(P(width + 0.06f, 1, flagLow), P(width + 0.06f, 1 + FlagWide, flagLow), P(width + 0.06f, 1 + FlagWide, flagHigh), P(width + 0.06f, 1, flagHigh), flag, new float2(0, -1), new float2(1, 0));
        Sheet(P(-0.06f, 1 + FlagWide, flagLow), P(-0.06f, 1, flagLow), P(-0.06f, 1, flagHigh), P(-0.06f, 1 + FlagWide, flagHigh), flag, new float2(0, -1), new float2(1, 0));

    }

}
