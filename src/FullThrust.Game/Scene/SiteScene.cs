using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Ecs;
using FullThrust.Core.Orbits;
using FullThrust.Core.Rendering;
using FullThrust.Core.Space;

namespace FullThrust.Game.Scene;

// The structures each terrain site lists, anchored to its body's surface. Runs before the model library snapshots the catalog.
public static class SiteScene {

    public static void Populate(World world, CelestialSystem system, ModelCatalog models) {

        foreach (var body in system.Bodies) {

            if (body.Terrain is not { } terrain || body.TerrainData is not { } data) {

                continue;

            }

            for (var s = 0; s < Math.Min(terrain.Sites.Count, data.Sites.Count); s++) {

                var site = terrain.Sites[s];

                // The same frame the clearings and the paved slab use.
                var frame = SpaceMath.FromTo(double3.UnitY, site.Direction);
                var center = site.Direction * (body.Radius + site.Height);

                foreach (var structure in data.Sites[s].Structures) {

                    var entity = world.Create();
                    var offset = structure.Position is [var x, var y, var z] ? new double3(x, y, z) : double3.Zero;
                    var yaw = doubleQuat.CreateFromAxisAngle(double3.UnitY, structure.YawDeg * Math.PI / 180);

                    world.Add(entity, new Name(string.IsNullOrEmpty(structure.Name) ? Path.GetFileNameWithoutExtension(structure.Model) : structure.Name));
                    world.Add(entity, new SurfaceAnchor { Body = body.Index, Position = center + frame * offset, Rotation = frame * yaw });
                    world.Add(entity, new Transform(system.Position(body.Index), doubleQuat.Identity));
                    world.Add(entity, new ModelInstance { Model = models.Register(structure.Model).Index });

                }

            }

        }

    }

}
