using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Ecs;
using FullThrust.Core.Flight;
using FullThrust.Core.Orbits;
using FullThrust.Core.Rendering;
using FullThrust.Core.Simulation;
using FullThrust.Core.Space;
using FullThrust.Core.Terrain;
using FullThrust.Game.Flight;

namespace FullThrust.Game.Scene;

// The structures each terrain site lists, anchored to its body's surface, and the parts of its launch pad that move.
// Populated before the model library snapshots the catalog.
public sealed class SiteScene : ISystem {

    // Movement in a frame that is worth redrawing shadows for, metres.
    private const double Still = 1e-5;

    // Metres nothing is ever seen from, for a pad that is not there.
    private const double Unseen = 1e-3;

    // Metres across a ball that brings structures down, how many of its radii off, and how fast it gets there.
    private const double LeastBlast = 15;
    private const double BlastReach = 1.6;
    private const double BlastPace = 380;

    // Metres from the middle at which what falls goes over the platform's edge.
    private const double PlatformReach = 45;

    private sealed class Piece {

        public required Entity Entity;
        public required LaunchPad? Pad;
        public required double3 Position;
        public required doubleQuat Rotation;
        public required doubleQuat Ring;
        public required StructureMotionData[] Motions;

        public bool Shown = true;

        // How it comes down, and how far and which way it has tipped.
        public required StructureFallData? Fall;
        public double Tilt;
        public double3 Way;
        public bool Torn;

    }

    private readonly CelestialSystem _system;
    private readonly List<Piece> _pieces = [];
    private readonly List<(double3 Position, double Moved)> _moving = [];

    // Structures of sites without a pad, which burn as well.
    private readonly List<Entity> _plain = [];

    private double[] _shown = [];
    private bool _burnt;

    public SiteScene(CelestialSystem system) {

        _system = system;

    }

    // The lamps of all of them, for what they shine at night.
    public List<LampSet> Lamps { get; } = [];

    // Where structures moved this frame, in world space, and how far.
    public IReadOnlyList<(double3 Position, double Moved)> Moving => _moving;

    // What explosions left.
    public IReadOnlyList<Scar> Scars { get; set; } = [];

    public void Populate(World world, ModelCatalog models, IReadOnlyList<LaunchPad> pads) {

        foreach (var body in _system.Bodies) {

            if (body.Terrain is not { } terrain || body.TerrainData is not { } data) {

                continue;

            }

            foreach (var grounds in data.Grounds) {

                var entity = world.Create();
                var up = TerrainSites.Direction(grounds.LatitudeDeg * Math.PI / 180, grounds.LongitudeDeg * Math.PI / 180);

                world.Add(entity, new Name(Path.GetFileNameWithoutExtension(grounds.Model)));
                world.Add(entity, new SurfaceAnchor { Body = body.Index, Position = up * body.Radius, Rotation = TerrainSites.Frame(up, 0) });
                world.Add(entity, new Transform(_system.Position(body.Index), doubleQuat.Identity));
                world.Add(entity, new ModelInstance { Model = models.Register(grounds.Model).Index });
                _plain.Add(entity);

            }

            for (var s = 0; s < Math.Min(terrain.Sites.Count, data.Sites.Count); s++) {

                var site = terrain.Sites[s];

                // The same frame the clearings and the paved slab use.
                var frame = site.Frame;
                var center = site.Direction * (body.Radius + site.Height);
                var pad = pads.FirstOrDefault(p => p.Body == body.Index && p.Name == site.Name);
                var strip = data.Sites[s].Runway is { } runway ? new Runway(body, site, runway, false) : null;

                foreach (var structure in data.Sites[s].Structures) {

                    var (origin, axes) = structure.OnRunway && strip is not null ? (strip.Center, strip.Frame) : (center, frame);

                    for (var copy = 0; copy < structure.Count; copy++) {

                        var entity = world.Create();
                        var ring = doubleQuat.Normalize(axes * doubleQuat.CreateFromAxisAngle(double3.UnitY, copy * Math.Tau / structure.Count));
                        var yaw = doubleQuat.CreateFromAxisAngle(double3.UnitY, structure.YawDeg * Math.PI / 180);
                        var piece = new Piece { Entity = entity, Pad = pad, Position = LaunchPad.Vector(structure.Position), Rotation = yaw, Ring = ring, Motions = [.. structure.Motions], Fall = structure.Fall };

                        world.Add(entity, new Name(string.IsNullOrEmpty(structure.Name) ? Path.GetFileNameWithoutExtension(structure.Model) : structure.Name));
                        world.Add(entity, new SurfaceAnchor { Body = body.Index, Position = origin + ring * piece.Position, Rotation = ring * yaw });
                        world.Add(entity, new Transform(_system.Position(body.Index), doubleQuat.Identity));
                        world.Add(entity, new ModelInstance { Model = models.Register(structure.Model).Index });

                        if (structure.Lamps.Length > 0) {

                            Lamps.Add(new LampSet(body.Index, origin + ring * piece.Position, doubleQuat.Normalize(ring * yaw), StripLamps.Of(structure.Lamps, data.Sites[s].Runway)));

                        }

                        if (pad is null) {

                            _plain.Add(entity);

                        }

                        if (pad is not null) {

                            _pieces.Add(piece);

                        }

                    }

                }

            }

        }

        _shown = new double[_pieces.Count];
        Array.Fill(_shown, -1);

    }

    // Runs before the anchors are carried to where their bodies are.
    public void Update(World world, in SimTime time) {

        _moving.Clear();

        if (Scars.Count > 0 || _burnt) {

            _burnt = Scars.Count > 0;

            foreach (var entity in _plain) {

                world.Get<ModelInstance>(entity).Skin = PadSkin.Pack(0, double3.Zero, _burnt);

            }

        }

        var anchors = world.Store<SurfaceAnchor>();
        var models = world.Store<ModelInstance>();

        for (var i = 0; i < _pieces.Count; i++) {

            var piece = _pieces[i];
            var pad = piece.Pad!;

            models.Get(piece.Entity).Skin = PadSkin.Pack(pad.Scorch, piece.Position, Scars.Count > 0);

            var fallen = Topple(piece, i, time.UniversalTime);

            if (piece.Shown != (pad.Standing && !piece.Torn)) {

                piece.Shown = pad.Standing && !piece.Torn;
                models.Get(piece.Entity).DetailRange = piece.Shown ? 0 : Unseen;
                _moving.Add((_system.BodyFixedToWorld(pad.Body, anchors.Get(piece.Entity).Position, time.UniversalTime).Position, 1));

            }

            if (!pad.Standing) {

                continue;

            }

            // A blend of all its channels, which changes whenever one of them does.
            var pose = 0.0;

            for (var m = 0; m < piece.Motions.Length; m++) {

                pose += pad.Value(piece.Motions[m].Channel) * (m + 1.37);

            }

            if (Math.Abs(pose - _shown[i]) < 1e-9 && !fallen) {

                continue;

            }

            _shown[i] = pose;

            var carried = piece.Position;
            var carrier = doubleQuat.Identity;
            var rotation = piece.Rotation;
            var stretch = 0.0;

            foreach (var motion in piece.Motions) {

                // Heavy machinery starts and stops gently.
                var share = pad.Value(motion.Channel);

                share = share * share * (3 - 2 * share);

                var turn = doubleQuat.CreateFromAxisAngle(double3.Normalize(LaunchPad.Vector(motion.Axis)), motion.Degrees * share * Math.PI / 180);

                if (motion.Pivot is { } pivot) {

                    // Carried by something else: what comes after it in the list still turns about the model's own origin.
                    carried += LaunchPad.Vector(motion.Travel) * share;
                    carried = LaunchPad.Vector(pivot) + turn * (carried - LaunchPad.Vector(pivot));
                    carrier = turn * carrier;

                } else {

                    carried += carrier * (LaunchPad.Vector(motion.Travel) * share);
                    rotation *= turn;

                }

                stretch += motion.Stretch * share;

            }

            ref var anchor = ref anchors.Get(piece.Entity);
            var target = pad.Center + piece.Ring * carried;
            var upright = doubleQuat.Normalize(piece.Ring * carrier * rotation);

            (target, upright) = Tipped(piece, target, upright);

            var moved = (target - anchor.Position).Length() + (piece.Motions.Length > 0 || fallen ? 0.05 : 0);

            anchor.Position = target;
            anchor.Rotation = upright;
            models.Get(piece.Entity).Stretch = (float)stretch;

            if (moved > Still) {

                _moving.Add((_system.BodyFixedToWorld(pad.Body, target, time.UniversalTime).Position, moved));

            }

        }

    }

    // Whether an explosion has moved it since the last frame.
    private bool Topple(Piece piece, int index, double time) {

        if (piece.Fall is not { } fall) {

            return false;

        }

        var (tilt, way) = (0.0, piece.Way);

        piece.Torn = false;

        foreach (var scar in Scars) {

            var pivot = Pivot(piece);
            var off = pivot - scar.Position;
            var away = off.Length();

            if (scar.Body != piece.Pad!.Body || scar.Radius < LeastBlast || scar.Wet || away > scar.Radius * scar.Strength * BlastReach) {

                continue;

            }

            var since = time - scar.Time - away / BlastPace;

            if (fall.Height <= 0) {

                piece.Torn |= since > 0;

                continue;

            }

            if (since <= 0 || HullShell.Noise(index * 7 + (int)(scar.Radius * 13)) > fall.Odds) {

                continue;

            }

            // Tips like a mast cut at its foot, and stops once it lies on the ground, or over the platform's edge below it.
            var up = double3.Normalize(pivot);
            var foot = fall.Pivot is { } given ? LaunchPad.Vector(given) : piece.Position;
            var drop = Math.Sqrt(foot.X * foot.X + foot.Z * foot.Z) > PlatformReach ? foot.Y : 0;
            var lying = Math.PI / 2 + 0.8 * Math.Atan2(drop, fall.Height);
            var tipped = Math.Min(0.035 * Math.Cosh(Math.Sqrt(1.5 * 9.8 / fall.Height) * Math.Min(since, 60)), lying);

            if (tipped > tilt) {

                off -= up * double3.Dot(off, up);
                (tilt, way) = (tipped, off.Length() > 0.5 ? double3.Normalize(off) : double3.Normalize(double3.Cross(up, double3.UnitX)));

            }

        }

        var changed = Math.Abs(tilt - piece.Tilt) > 1e-6;

        (piece.Tilt, piece.Way) = (tilt, way);

        return changed;

    }

    private static double3 Pivot(Piece piece) => piece.Fall?.Pivot is { } pivot ? piece.Pad!.Center + piece.Ring * LaunchPad.Vector(pivot) : piece.Pad!.Center + piece.Ring * piece.Position;

    private static (double3 Position, doubleQuat Rotation) Tipped(Piece piece, double3 position, doubleQuat rotation) {

        if (piece.Tilt <= 0) {

            return (position, rotation);

        }

        var pivot = Pivot(piece);
        var turn = doubleQuat.CreateFromAxisAngle(double3.Normalize(double3.Cross(double3.Normalize(pivot), piece.Way)), piece.Tilt);

        return (pivot + turn * (position - pivot), doubleQuat.Normalize(turn * rotation));

    }

}
