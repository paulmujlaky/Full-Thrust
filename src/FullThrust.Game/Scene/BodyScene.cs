using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Ecs;
using FullThrust.Core.Orbits;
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

            world.Add(entity, new Name(body.Name));
            world.Add(entity, new CelestialBodyRef(body.Index));
            world.Add(entity, new Transform(System.Position(body.Index), body.RotationAt(universalTime)));

            _bodyEntities[body.Index] = entity;

        }

    }

}
