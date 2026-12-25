using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Core.Space;
using FullThrust.Core.Terrain;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

// Somewhere a stage can come down: the arms of a tower, a pad on the ground, the deck of a ship, or a patch of sea.
public abstract class LandingSpot {

    protected LandingSpot(string name, int body, double3 center, doubleQuat frame) {

        Name = name;
        Body = body;
        Center = center;
        Frame = frame;

    }

    public string Name { get; }

    public int Body { get; }

    // Its middle and axes, fixed to the body: x east, y up, z south unless it is turned.
    public double3 Center { get; }

    public doubleQuat Frame { get; }

    // Metres over the middle at which a stage comes to rest.
    public abstract double RestHeight { get; }

    // Where a stage that stays clear of it comes down, along its own axes.
    public abstract double3 Divert { get; }

    // Whether anything can land there at all, and whether it could right now.
    public abstract bool Open { get; }

    public virtual bool Ready => true;

    // How far off the middle still counts as on it.
    public abstract double Reach { get; }

    // From where a stage would come to rest to where it is, along the spot's axes.
    public abstract double3 Offset(Vessel vessel, CelestialSystem system, double time);

    // Height over the middle of the highest solid thing under a point, or null off its edge.
    public abstract double? SurfaceBelow(double3 local);

    public double3 ToPad(double3 bodyFixed) => doubleQuat.Conjugate(Frame) * (bodyFixed - Center);

    public double3 FromPad(double3 local) => Center + Frame * local;

}

public enum DeckKind {

    Pad,
    Ship,

    // Nothing there but waves: the middle of where a stage is to come down at sea.
    Water,

}

// A flat place to land on legs.
public sealed class LandingDeck : LandingSpot {

    // Metres from the sea to a barge's deck, and half its width and length (models/site/drone-ship).
    public const double Freeboard = 4.2;
    public const double HalfWidth = 25;
    public const double HalfLength = 45;

    // A stage that gives the ship up comes down this far abeam of it.
    private const double Abeam = 400;

    private LandingDeck(string name, int body, double3 center, doubleQuat frame, DeckKind kind, double radius, double3 divert) : base(name, body, center, frame) {

        Kind = kind;
        Radius = radius;
        Divert = divert;

    }

    public DeckKind Kind { get; }

    // Of a round pad.
    public double Radius { get; }

    // Where someone would stand to watch, or null out on the water.
    public double3? Lookout => Kind switch {

        DeckKind.Ship => new double3(HalfWidth - 2, 3, HalfLength - 5),
        DeckKind.Pad => new double3(Radius * 2.2, 2, Radius * 1.6),
        _ => null,

    };

    public override double RestHeight => 0;

    public override double3 Divert { get; }

    public override bool Open => true;

    public override double Reach => Kind == DeckKind.Ship ? HalfWidth - 6 : Kind == DeckKind.Pad ? Radius : double.MaxValue;

    // On the ground of a site.
    public static LandingDeck Pad(CelestialBody body, TerrainSite site, LandingZoneData data) {

        var center = site.Direction * (body.Radius + site.Height + data.Height);

        return new LandingDeck(site.Name, body.Index, center, SpaceMath.FromTo(double3.UnitY, site.Direction), DeckKind.Pad, data.Radius, LaunchPad.Vector(data.Divert));

    }

    // Afloat.
    public static LandingDeck Ship(CelestialBody body, ShipData data) {

        var center = CelestialSystem.BodyFixedPoint(body, data.LatitudeDeg * Math.PI / 180, data.LongitudeDeg * Math.PI / 180, data.Empty ? 0 : Freeboard);
        var frame = GuideMath.Attitude(center, double3.Cross(double3.UnitY, center)) * doubleQuat.CreateFromAxisAngle(double3.UnitY, -data.HeadingDeg * Math.PI / 180);

        return new LandingDeck(data.Name, body.Index, center, doubleQuat.Normalize(frame), data.Empty ? DeckKind.Water : DeckKind.Ship, 0, new double3(data.Empty ? 0 : Abeam, 0, 0));

    }

    public override double3 Offset(Vessel vessel, CelestialSystem system, double time) {

        var stage = vessel.Vehicle.Stages[Math.Max(vessel.LowestStage, 0)];
        var sole = vessel.Position + vessel.Rotation * (stage.Axis + new double3(0, stage.Base + stage.Foot, 0));

        return ToPad(system.WorldToBodyFixed(Body, sole, time));

    }

    public override double? SurfaceBelow(double3 local) => Kind switch {

        DeckKind.Pad => local.X * local.X + local.Z * local.Z < Radius * Radius ? 0 : null,
        DeckKind.Ship => Math.Abs(local.X) < HalfWidth && Math.Abs(local.Z) < HalfLength ? 0 : null,
        _ => null,

    };

}
