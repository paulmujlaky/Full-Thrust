using Brutal.Numerics;
using FullThrust.Assets;
using FullThrust.Core.Vehicles;
using static FullThrust.ModelGen.Vehicles.RocketKit;

namespace FullThrust.ModelGen.Vehicles;

// Starship V3: Super Heavy and Ship. Overall sizes come from data/vehicles/starship-v3.json; chine, truss, flap and tile-line
// stations are community photo measurements (see that file's sources), as SpaceX publishes none.
public static class StarshipModel {

    private const float RingHeight = 1.83f;

    // Rings one tile of the stainless skin covers.
    private const int SkinRings = 8;

    // Booster stations above the outer nozzle exit plane. The hot-staging truss is the short open lattice between the barrel and the ship.
    private const float SkirtEdge = 2.75f;
    // SpaceX's 1.2% wind-tunnel model of the V3 booster puts the truss at about a twentieth of the booster's length.
    private const float BarrelTop = 68.9f;
    private const float DomeRim = 67.8f;
    private const float DomeRise = 2.9f;

    // Ship stations above its aft skirt edge.
    private const float ShipBarrel = 38.4f;

    // The heat shield reaches this far round from the windward centreline (azimuth 0).
    private const float TileLine = 115;

    private static MaterialData Steel => Paint("stainless", 0.62f, 0.63f, 0.64f, 1, 0.30f);

    private static MaterialData Tiles => Paint("heat-shield", 0.035f, 0.035f, 0.04f, 0, 0.85f, doubleSided: true);

    private static MaterialData Dark => Paint("dark-steel", 0.10f, 0.10f, 0.11f, 0.9f, 0.55f, doubleSided: true);

    public static Dictionary<string, ModelData> Build(VehicleDefinition vehicle) {

        var booster = vehicle.Stages[vehicle.StageIndex("booster")];
        var ship = vehicle.Stages[vehicle.StageIndex("ship")];
        var raptor = vehicle.Data.Engines.First(e => e.Id == "raptor-3");
        var vacuum = vehicle.Data.Engines.First(e => e.Id == "raptor-3-vac");
        var radius = (float)booster.Radius;
        var nozzle = Paint("nozzle", 0.07f, 0.07f, 0.075f, 0.9f, 0.5f, doubleSided: true);
        var skin = SurfaceMaps.StainlessRings("stainless", MathF.Tau * radius, RingHeight, SkinRings, 11);
        var tiles = SurfaceMaps.HeatTiles("tiles", 0.3f, 6, 3, 5, out var patch);

        // The kit's fin hangs from a hinge; these stand straight out from the hull, lattice across the airflow.
        var fin = Placed(GridFin("gridfin", 3.0f, 3.4f, 0.45f, 7, Dark, teeth: 0, root: 0.4f), float4x4.CreateRotationZ(MathF.PI / 2));

        // Outlines in the plane through the hull's axis: x away from the hull, y up from the part's station.
        // Both scaled from SpaceX's published V3 ship render against the 9 m hull.
        // Forward flap: hinged along the nose from its station up 5.3 m, level lower edge, tip edge 1.7 m long about 2.7 m out.
        float2[] forward = [new(0, 0), new(2.7f, 0), new(2.7f, 1.7f), new(-1.8f, 5.3f)];

        // Aft flap: from the skirt up, 3.9 m proud of the hull, straight outer edge to 7.8 m, leading edge sweeping in to meet the hull at 12.9 m.
        float2[] aft = [new(0, 0), new(3.9f, 0), new(3.9f, 7.8f), new(0, 12.9f)];

        return new Dictionary<string, ModelData> {

            ["booster.glb"] = Booster(booster, radius, skin),
            ["ship.glb"] = Ship(ship, radius, skin, tiles, patch),
            ["raptor-3.glb"] = Engine("raptor-3", (float)raptor.Length, (float)raptor.ExitDiameter / 2, 0.26f, nozzle, Powerhead.Stacked),
            // The vacuum Raptor's cooled nozzle carries a wide fluted extension, pale against the darker upper bell.
            ["raptor-3-vac.glb"] = Engine("raptor-3-vac", (float)vacuum.Length, (float)vacuum.ExitDiameter / 2, 0.26f, nozzle, Powerhead.Stacked,
                Paint("nozzle-extension", 0.55f, 0.55f, 0.54f, 1, 0.42f, doubleSided: true), 0.32f, flutes: 48, hoops: 2),
            ["gridfin.glb"] = fin,

            // The tiled face is the one turned to windward, which differs between the two sides of the ship.
            ["forward-flap-a.glb"] = Flap("forward-flap-a", forward, 0.45f, 0, tiles, patch, tiledFront: true),
            ["forward-flap-b.glb"] = Flap("forward-flap-b", forward, 0.45f, 0, tiles, patch, tiledFront: false),
            ["aft-flap-a.glb"] = Flap("aft-flap-a", aft, 0.8f, 12.9f, tiles, patch, tiledFront: true),
            ["aft-flap-b.glb"] = Flap("aft-flap-b", aft, 0.8f, 12.9f, tiles, patch, tiledFront: false),

        };

    }

    private static ModelData Booster(StageDefinition stage, float radius, SurfaceMaps skin) {

        var mesh = new MeshBuilder();
        var steel = skin.AddTo(mesh, Steel);
        var plain = mesh.AddMaterial(Steel);
        var dark = mesh.AddMaterial(Dark);
        var top = (float)stage.Data.Length;

        RingedHull(mesh, radius, SkirtEdge, BarrelTop, RingHeight, steel, Skin(RingHeight * SkinRings));

        // Engine bay shielding between the engines, and the band of conduits round the aft end.
        mesh.Lathe([new(0, SkirtEdge + 0.3f), new(radius, SkirtEdge + 0.3f)], dark, Round());
        mesh.Lathe([new(radius, 3.5f), new(radius + 0.15f, 3.6f), new(radius + 0.15f, 4.85f), new(radius, 4.95f)], plain, Round());

        // Forward dome, exposed to the ship's engines, rising inside the open hot-staging truss.
        mesh.Lathe(Dome(radius - 0.05f, DomeRim, DomeRise).ToArray(), plain, Round());
        Torus(mesh, radius - 0.12f, BarrelTop, 0.1f, plain, 64);
        Torus(mesh, radius - 0.12f, top - 0.12f, 0.12f, plain, 64);

        // Twenty brackets carry the ship; each foot between them sends a strut to the bracket either side.
        for (var i = 0; i < 20; i++) {

            var foot = float3.Transform(new float3(radius - 0.12f, BarrelTop, 0), AtAzimuth(9 + 18 * i));

            foreach (var lean in (ReadOnlySpan<int>)[0, 1]) {

                var head = float3.Transform(new float3(radius - 0.12f, top - 0.12f, 0), AtAzimuth(18 * (i + lean)));

                Tube(mesh, foot, head, 0.08f, plain, 8);

            }

            mesh.Box(new float3(radius - 0.32f, top - 0.3f, -0.16f), new float3(radius + 0.02f, top, 0.16f), plain, AtAzimuth(18 * i));

        }

        // Four chines down the oxygen tank; the pair beside the raceway runs higher. Each ends in a ramp.
        foreach (var (azimuth, chineTop) in (ReadOnlySpan<(float, float)>)[(59, 28.8f), (160, 36.8f), (200, 36.8f), (301, 28.8f)]) {

            var turn = AtAzimuth(azimuth);

            mesh.Box(new float3(radius - 0.1f, 4.95f, -0.6f), new float3(5.85f, chineTop - 1.5f, 0.6f), plain, turn);
            Ramp(mesh, radius - 0.1f, 5.85f, chineTop - 1.5f, chineTop, 0.6f, plain, turn);

        }

        mesh.Box(new float3(radius - 0.05f, 36.8f, -0.35f), new float3(radius + 0.15f, BarrelTop - 0.3f, 0.35f), plain, AtAzimuth(178));

        // Stringers stiffening the aft section between the conduit band and the first chine station.
        for (var i = 0; i < 72; i++) {

            mesh.Box(new float3(radius - 0.01f, SkirtEdge + 0.05f, -0.035f), new float3(radius + 0.07f, 3.5f, 0.035f), plain, AtAzimuth(5 * i));

        }

        return mesh.Build("booster");

    }

    // A wedge closing the top of a box: full depth at `bottom`, down to the hull at `top`.
    private static void Ramp(MeshBuilder mesh, float inner, float outer, float bottom, float top, float half, int material, float4x4 transform) {

        float3 P(float x, float y, float z) => float3.Transform(new float3(x, y, z), transform);

        mesh.Quad(P(outer, bottom, half), P(outer, bottom, -half), P(inner, top, -half), P(inner, top, half), material, 0, 1);

        foreach (var side in (ReadOnlySpan<float>)[-half, half]) {

            var a = mesh.Vertex(new MeshVertex(P(inner, bottom, side), float3.TransformNormal(new float3(0, 0, MathF.Sign(side)), transform), default));
            var b = mesh.Vertex(new MeshVertex(P(outer, bottom, side), float3.TransformNormal(new float3(0, 0, MathF.Sign(side)), transform), default));
            var c = mesh.Vertex(new MeshVertex(P(inner, top, side), float3.TransformNormal(new float3(0, 0, MathF.Sign(side)), transform), default));

            if (side > 0) {

                mesh.Triangle(a, b, c, material);

            } else {

                mesh.Triangle(a, c, b, material);

            }

        }

    }

    private static ModelData Ship(StageDefinition stage, float radius, SurfaceMaps skin, SurfaceMaps tileMaps, float2 patch) {

        var mesh = new MeshBuilder();
        var steel = skin.AddTo(mesh, Steel);
        var tiles = tileMaps.AddTo(mesh, Tiles);
        var plain = mesh.AddMaterial(Steel);
        var dark = mesh.AddMaterial(Dark);
        var top = (float)stage.Data.Length;
        var nose = Ogive(radius, top - ShipBarrel, ShipBarrel, 0.25f, 32).ToArray();

        // Leeward side bare steel, windward side tiled a little proud of it.
        var leeShare = (360 - 2 * TileLine) / 360;
        var lee = Skin(RingHeight * SkinRings, leeShare, (int)(HullSegments * leeShare));

        lee.StartAngle = TileLine * MathF.PI / 180;
        lee.EndAngle = (360 - TileLine) * MathF.PI / 180;

        var windArc = MathF.Tau * radius * (1 - leeShare);
        var wind = Skin(patch.Y, MathF.Round(windArc / patch.X), HullSegments - (int)(HullSegments * leeShare));

        wind.StartAngle = -TileLine * MathF.PI / 180;
        wind.EndAngle = TileLine * MathF.PI / 180;

        RingedHull(mesh, radius, 0, ShipBarrel, RingHeight, steel, lee);
        mesh.Lathe(nose, steel, lee);
        mesh.Lathe([new(radius + 0.03f, 0), new(radius + 0.03f, ShipBarrel)], tiles, wind);
        mesh.Lathe(nose.Select(p => new float2(p.X + 0.03f, p.Y)).ToArray(), tiles, wind);

        // Engine bay.
        mesh.Lathe([new(0, 1.0f), new(radius, 1.0f)], dark, Round());

        foreach (var azimuth in (ReadOnlySpan<float>)[165, 195]) {

            mesh.Box(new float3(radius - 0.05f, 2.4f, -0.3f), new float3(radius + 0.14f, 35, 0.3f), plain, AtAzimuth(azimuth));

        }

        // Catch pins under the nose.
        foreach (var azimuth in (ReadOnlySpan<float>)[90, 270]) {

            mesh.Box(new float3(radius - 0.3f, 39.0f, -0.6f), new float3(radius + 0.44f, 39.9f, 0.6f), plain, AtAzimuth(azimuth));

        }

        // Payload door slot on the leeward side.
        mesh.Box(new float3(radius - 0.1f, 35.3f, -3.4f), new float3(radius + 0.02f, 36.2f, 3.4f), dark, AtAzimuth(180));

        return mesh.Build("ship");

    }

    // A flap as a plate in the plane through the hull's axis, +X pointing away from the hull, tiled on one face and bare steel on the other.
    // A hinge fairing of `rootLength` runs up the hull side of the larger flaps.
    private static ModelData Flap(string name, ReadOnlySpan<float2> outline, float thickness, float rootLength, SurfaceMaps tileMaps, float2 patch, bool tiledFront) {

        var mesh = new MeshBuilder();
        var tiles = tileMaps.AddTo(mesh, Tiles);
        var steel = mesh.AddMaterial(Steel);

        Blade(mesh, outline, thickness, tiledFront ? tiles : steel, tiledFront ? steel : tiles, 0.6f, patch);

        if (rootLength > 0) {

            // Half-round fairing over the hinge line, tiled like the windward hull.
            var options = Sector(-90, 90, 12);

            mesh.Lathe([new(0.55f, 0), new(0.55f, rootLength - 2.5f), new(0.05f, rootLength)], tiles, options, float4x4.CreateTranslation(new float3(-0.15f, 0, 0)));

        }

        return mesh.Build(name);

    }

}
