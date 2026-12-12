using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Ecs;
using FullThrust.Core.Orbits;
using FullThrust.Core.Rendering;
using FullThrust.Core.Space;

namespace FullThrust.Game.Scene;

// One entity per celestial body; everything else in the world is added on top of these.
public sealed class BodyScene {

    // Where the free camera starts without --camera-site: Cape Canaveral, a few hundred metres up.
    public static readonly double3 HomeSite = new(28.6083, -80.6041, 350);

    private Entity[] _bodyEntities = [];

    public BodyScene(CelestialSystem system) {

        System = system;
        Home = system.Find("Earth") ?? system.Root;

    }

    public CelestialSystem System { get; }

    // The body the free camera starts over.
    public CelestialBody Home { get; }

    public Entity BodyEntity(int index) => _bodyEntities[index];

    public void Populate(World world, double universalTime) {

        _bodyEntities = new Entity[System.Count];

        foreach (var body in System.Bodies) {

            var entity = world.Create();
            var radius = (float)body.Radius;

            world.Add(entity, new Name(body.Name));
            world.Add(entity, new CelestialBodyRef(body.Index));
            world.Add(entity, new Transform(System.Position(body.Index), body.RotationAt(universalTime)));

            // Bodies with terrain are drawn by the terrain renderer. Alpha below 1 asks the debug shader for a checker so rotation is visible.
            if (body.Terrain is null) {

                world.Add(entity, new DebugShape { Kind = ShapeKind.Sphere, Scale = new float3(radius), Color = new float4(body.DebugColor, 0.8f) });

            }

            _bodyEntities[body.Index] = entity;

        }

    }

}
