using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen.Vehicles;

// Hubble as Discovery let it go in April 1990: NASA's model of how the last crew left it, without what the crews between brought, and with the first roll-out arrays from an older one.
// +Y runs from the middle of the aft bulkhead to the aperture, +X is the telescope's V2, along which its arrays and trunnions lie, and -Z its V3, the side of the door's hinge.
public sealed partial class Payloads {

    // The aft shroud's 4.27 m across and the forward shell's 3.05 m: the source is as long as the real one but a little stout.
    private const float HubbleGirth = 0.946f;
    private const float Bulkhead = -5.65f;

    // Where the door swings, worked out so that it lies flat on the tube's rim when shut; it is drawn open.
    private static readonly float3 DoorHinge = new(0, 7.246f, -1.6055f);
    private const float DoorOpen = 107.03f;

    private static readonly float3 AntennaHinge = new(0, 0.3f, -1.81f);

    // The older model, in fortieths of a metre: its drum's middle, and how far along it stands from the telescope's axis.
    private const float ArrayScale = 12.1f / 496.7f;
    private static readonly float3 Drum = new(172, -27.55f, -0.12f);
    private const float ArrayReach = 4.2f;
    private const float ArrayHinge = 1.6f;
    private const float ArrayLevel = 5.65f;

    private void Hubble() {

        var scene = new Scene(Path.Combine(_nasa, "hubble-c.glb"));
        var shape = Moved(0, -Bulkhead, 0) * float4x4.CreateScale(new float3(HubbleGirth, 1, HubbleGirth));
        var drawn = Gather(scene, p => p.EndsWith("_root", StringComparison.Ordinal) ? null : float4x4.Identity);

        foreach (var material in drawn.Materials) {

            Foil(material);

        }

        static bool Door(float3 low, float3 high) => low.Y > 7.195f && high.Z < -1.45f && high.Y > 8;
        static bool Antenna(float3 low, float3 high) => low.Z < -2.35f && low.Y > -1 && high.Y < 1;
        static bool OtherAntenna(float3 low, float3 high) => high.Z > 2.35f && low.Y > -1 && high.Y < 1;

        // The ring for a craft to take it down by, the third crew's radiator, and the rigid arrays.
        static bool Later(float3 low, float3 high) => low.Y < -5.86f && high.Y > -6.1f && MathF.Max(-low.X, high.X) < 0.75f || low is { X: > 1.3f, Y: > -5.6f, Z: > 1.1f } && high.Y is > -2.3f and < -2.2f || MathF.Max(-low.X, high.X) > 2.5f;

        Save("kits/hubble/body", Placed(Pick(drawn, (low, high) => !Door(low, high) && !Antenna(low, high) && !OtherAntenna(low, high) && !Later(low, high)), shape));

        var hinge = Moved(DoorHinge.X, DoorHinge.Y, DoorHinge.Z);
        var shut = Inverse(hinge) * float4x4.CreateRotationX(Radians(DoorOpen)) * float4x4.CreateScale(HubbleGirth);

        Save("kits/hubble/door", Dress(Placed(Pick(drawn, Door), shut), ("AO_light", Silver)));
        Place("door hinge", hinge * shape);

        // Drawn standing out; it is launched folded up along the tube, its dish outwards, so that it looks aft once let down.
        var boom = Moved(-AntennaHinge.X, -AntennaHinge.Y, -AntennaHinge.Z);

        Save("kits/hubble/antenna", Placed(Pick(drawn, Antenna), boom * float4x4.CreateRotationZ(MathF.PI) * float4x4.CreateScale(HubbleGirth)));
        Place("antenna hinge", Inverse(boom) * shape);

        Arrays();

    }

    // One wing's arm with its drum, and the two halves its blanket unrolls into, each from the drum outwards along its own Z.
    private void Arrays() {

        var scene = new Scene(Path.Combine(_nasa, "hubble-a.glb"));
        var place = Moved(-Drum.X, -Drum.Y, -Drum.Z) * float4x4.CreateScale(ArrayScale) * Moved(ArrayReach - ArrayHinge, 0, 0);
        var wing = Gather(scene, _ => place, (a, b, c, _) => MathF.Min(a.X, MathF.Min(b.X, c.X)) > -0.5f && MathF.Max(MathF.Abs(a.Y), MathF.Max(MathF.Abs(b.Y), MathF.Abs(c.Y))) < 0.12f);

        for (var i = 0; i < wing.Vertices.Length; i++) {

            ref var at = ref wing.Vertices[i].Position;

            at = at with { X = MathF.Max(at.X, -0.1f) };

        }

        foreach (var material in wing.Materials) {

            material.BaseColor = new float4(1, 1, 1, 1);
            material.Roughness = 0.45f;

        }

        // The arm reaches from the hinge, which stands off the tube, to beyond the drum.
        var arm = Pick(wing, (low, high) => high.Z - low.Z < 1);

        Save("kits/hubble/array-arm", arm);

        var rest = Pick(wing, (low, high) => high.Z - low.Z >= 1);

        foreach (var (name, side) in new[] { ("a", 1), ("b", -1) }) {

            // The frame is one loop round both halves, so each takes its side of it.
            var half = Pick(rest, (low, high) => high.Z - low.Z > 8 || side * (low.Z + high.Z) > 0);

            for (var i = 0; i < half.Vertices.Length; i++) {

                ref var at = ref half.Vertices[i].Position;

                at = at with { Z = side * MathF.Max(side * at.Z, 0) };

            }

            Save($"kits/hubble/array-blanket-{name}", Sunward(half));

        }

        Place("array hinge", Moved(ArrayHinge, ArrayLevel, 0));

    }

    // The cells are on the blanket's upper face, dark blue over the gold of its back.
    private static ModelData Sunward(ModelData model) {

        var materials = model.Materials.ToList();
        var groups = new List<(int, List<uint>)>();

        foreach (var primitive in model.Primitives) {

            var cells = new List<uint>();
            var back = new List<uint>();

            for (var t = primitive.FirstIndex; t + 2 < primitive.FirstIndex + primitive.IndexCount; t += 3) {

                var corners = model.Indices.AsSpan(t, 3);
                var a = model.Vertices[corners[0]].Position;
                var normal = float3.Cross(model.Vertices[corners[1]].Position - a, model.Vertices[corners[2]].Position - a);

                if (normal.Length() < 1e-9f) {

                    continue;

                }

                (model.Materials[primitive.Material].Name == "hbltel_3" && normal.Y > 0.5f * normal.Length() ? cells : back).AddRange(corners);

            }

            groups.Add((primitive.Material, back));

            if (cells.Count > 0) {

                var dark = Copy(model.Materials[primitive.Material], i => i);

                dark.Name = "cells";
                dark.BaseColor = new float4(0.16f, 0.17f, 0.36f, 1);
                dark.Roughness = 0.25f;
                groups.Add((materials.Count, cells));
                materials.Add(dark);

            }

        }

        return Assemble([.. model.Vertices], groups.Where(g => g.Item2.Count > 0), [.. materials], model.Textures);

    }

    // Bare metal foil would show nothing but black space; some of it is left to scatter the sun.
    private static void Foil(MaterialData material) {

        if (material.Name == "Default") {

            material.Name = "foil_gold";
            material.BaseColor = new float4(0.75f, 0.5f, 0.16f, 1);

        }

        if (material.Metallic > 0.5f) {

            material.Metallic = 0.65f;
            material.Roughness = MathF.Max(material.Roughness, 0.3f);

        }

    }

    // The connected pieces of a model whose bounds `take` says yes to.
    private static ModelData Pick(ModelData model, Func<float3, float3, bool> take) {

        const float Cell = 0.0005f;

        var places = new Dictionary<(int, int, int), int>();
        var parent = new int[model.Vertices.Length];

        int Root(int v) {

            while (parent[v] != v) {

                v = parent[v] = parent[parent[v]];

            }

            return v;

        }

        for (var i = 0; i < parent.Length; i++) {

            var p = model.Vertices[i].Position / Cell;

            parent[i] = i;

            if (!places.TryAdd(((int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z)), i)) {

                parent[i] = places[((int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z))];

            }

        }

        for (var t = 0; t + 2 < model.Indices.Length; t += 3) {

            parent[Root((int)model.Indices[t])] = Root((int)model.Indices[t + 1]);
            parent[Root((int)model.Indices[t + 1])] = Root((int)model.Indices[t + 2]);

        }

        var bounds = new Dictionary<int, (float3 Low, float3 High)>();

        foreach (var index in model.Indices) {

            var p = model.Vertices[index].Position;

            bounds[Root((int)index)] = bounds.TryGetValue(Root((int)index), out var box) ? (float3.Min(box.Low, p), float3.Max(box.High, p)) : (p, p);

        }

        var taken = bounds.Where(b => take(b.Value.Low, b.Value.High)).Select(b => b.Key).ToHashSet();
        var groups = new List<(int, List<uint>)>();

        foreach (var primitive in model.Primitives) {

            var kept = new List<uint>();

            for (var t = primitive.FirstIndex; t + 2 < primitive.FirstIndex + primitive.IndexCount; t += 3) {

                if (taken.Contains(Root((int)model.Indices[t]))) {

                    kept.AddRange(model.Indices.AsSpan(t, 3));

                }

            }

            if (kept.Count > 0) {

                groups.Add((primitive.Material, kept));

            }

        }

        return Assemble([.. model.Vertices], groups, model.Materials, model.Textures);

    }

}
