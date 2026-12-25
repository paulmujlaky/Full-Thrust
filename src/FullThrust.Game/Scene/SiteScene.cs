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

    private sealed class Piece {

        public required Entity Entity;
        public required LaunchPad? Pad;
        public required double3 Position;
        public required doubleQuat Rotation;
        public required doubleQuat Ring;
        public required StructureMotionData[] Motions;

    }

    private readonly CelestialSystem _system;
    private readonly List<Piece> _pieces = [];
    private readonly List<(double3 Position, double Moved)> _moving = [];

    private double[] _shown = [];

    public SiteScene(CelestialSystem system) {

        _system = system;

    }

    // Where structures moved this frame, in world space, and how far.
    public IReadOnlyList<(double3 Position, double Moved)> Moving => _moving;

    // Models that could not be found under `modelsRoot`: those a fresh clone has to build for itself.
    public IReadOnlyList<string> Populate(World world, ModelCatalog models, IReadOnlyList<LaunchPad> pads, string modelsRoot) {

        var missing = new List<string>();

        foreach (var body in _system.Bodies) {

            if (body.Terrain is not { } terrain || body.TerrainData is not { } data) {

                continue;

            }

            for (var s = 0; s < Math.Min(terrain.Sites.Count, data.Sites.Count); s++) {

                var site = terrain.Sites[s];

                // The same frame the clearings and the paved slab use.
                var frame = SpaceMath.FromTo(double3.UnitY, site.Direction);
                var center = site.Direction * (body.Radius + site.Height);
                var pad = pads.FirstOrDefault(p => p.Body == body.Index && p.Center == center);

                foreach (var structure in data.Sites[s].Structures) {

                    if (!File.Exists(Path.Combine(modelsRoot, structure.Model))) {

                        missing.Add(structure.Model);

                        continue;

                    }

                    for (var copy = 0; copy < structure.Count; copy++) {

                        var entity = world.Create();
                        var ring = doubleQuat.Normalize(frame * doubleQuat.CreateFromAxisAngle(double3.UnitY, copy * Math.Tau / structure.Count));
                        var yaw = doubleQuat.CreateFromAxisAngle(double3.UnitY, structure.YawDeg * Math.PI / 180);
                        var piece = new Piece { Entity = entity, Pad = pad, Position = LaunchPad.Vector(structure.Position), Rotation = yaw, Ring = ring, Motions = [.. structure.Motions] };

                        world.Add(entity, new Name(string.IsNullOrEmpty(structure.Name) ? Path.GetFileNameWithoutExtension(structure.Model) : structure.Name));
                        world.Add(entity, new SurfaceAnchor { Body = body.Index, Position = center + ring * piece.Position, Rotation = ring * yaw });
                        world.Add(entity, new Transform(_system.Position(body.Index), doubleQuat.Identity));
                        world.Add(entity, new ModelInstance { Model = models.Register(structure.Model).Index });

                        if (pad is not null) {

                            _pieces.Add(piece);

                        }

                    }

                }

            }

        }

        _shown = new double[_pieces.Count];
        Array.Fill(_shown, -1);

        return missing;

    }

    // Runs before the anchors are carried to where their bodies are.
    public void Update(World world, in SimTime time) {

        _moving.Clear();

        var anchors = world.Store<SurfaceAnchor>();
        var models = world.Store<ModelInstance>();

        for (var i = 0; i < _pieces.Count; i++) {

            var piece = _pieces[i];
            var pad = piece.Pad!;

            models.Get(piece.Entity).Skin = PadSkin.Pack(pad, piece.Position);

            // A blend of all its channels, which changes whenever one of them does.
            var pose = 0.0;

            for (var m = 0; m < piece.Motions.Length; m++) {

                pose += pad.Value(piece.Motions[m].Channel) * (m + 1.37);

            }

            if (Math.Abs(pose - _shown[i]) < 1e-9) {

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
            var moved = (target - anchor.Position).Length() + (piece.Motions.Length > 0 ? 0.05 : 0);

            anchor.Position = target;
            anchor.Rotation = doubleQuat.Normalize(piece.Ring * carrier * rotation);
            models.Get(piece.Entity).Stretch = (float)stretch;

            if (moved > Still) {

                _moving.Add((_system.BodyFixedToWorld(pad.Body, target, time.UniversalTime).Position, moved));

            }

        }

    }

}
