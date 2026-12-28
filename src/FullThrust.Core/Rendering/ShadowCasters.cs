// After Overclock.js (MIT), shadow-casters.js.
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using FullThrust.Core.Ecs;

namespace FullThrust.Core.Rendering;

// Tells the objects that stand still, which a kept map holds, from those that move, which are drawn over it.
public sealed class ShadowCasters {

    // Frames an object rests before it is drawn as standing still.
    public const int Rest = 600;

    // Metres an object may stray before it counts as moved at all, and texels before a map shows it.
    private const double Least = 1e-3;
    private const double Seen = 0.1;

    // Texels a frame beyond which an object the view goes along with needs texels of its own.
    private const double Riding = 0.25;

    // Metres that stand for another shape.
    private const double Another = 1e6;

    [InlineArray(ShadowCache.MaxMaps)]
    private struct Ways {

        private double _way;

    }

    private struct Caster {

        public Entity Entity;
        public double3 Center;
        public double3 Last;
        public double3 Step;
        public doubleQuat Rotation;
        public double Radius;
        public double Pose;
        public int Model;

        // Metres moved so far, and what that was when each map last drew it.
        public double Way;
        public Ways Drawn;

        public long Moved;
        public long Changed;
        public long Met;

        // A bit for each map that holds it as standing still, or has it drawn over.
        public int Still;
        public int Over;

    }

    private readonly Dictionary<Entity, int> _places = new(512);
    private readonly ShadowRect[] _rects = new ShadowRect[ShadowCache.MaxMaps];

    private Caster[] _casters = new Caster[512];
    private int _count;
    private long _frame;

    public void Begin() => _frame++;

    public void Clear() {

        _places.Clear();
        _count = 0;

    }

    // The texels of a map its moving objects cover, once Commit has run.
    public ShadowRect Rect(int map) => _rects[map];

    // An object of this frame by its bounding ball in the ground's frame. Pose sums what else shapes it, in radii.
    public void Meet(Entity entity, double3 center, doubleQuat rotation, double radius, double pose, int model) {

        if (!_places.TryGetValue(entity, out var place)) {

            if (_count == _casters.Length) {

                Array.Resize(ref _casters, _count * 2);

            }

            _places[entity] = place = _count++;
            _casters[place] = new Caster { Entity = entity, Center = center, Last = center, Rotation = rotation, Radius = radius, Pose = pose, Model = model, Moved = _frame - Rest - 1, Changed = _frame, Met = _frame };

            return;

        }

        ref var caster = ref _casters[place];

        var turn = doubleQuat.Conjugate(caster.Rotation) * rotation;
        var moved = (center - caster.Center).Length() + (2 * new double3(turn.X, turn.Y, turn.Z).Length() + Math.Abs(pose - caster.Pose)) * radius + (model != caster.Model ? Another : 0);

        caster.Step = center - caster.Last;
        caster.Last = center;
        caster.Met = _frame;

        if (moved <= Least) {

            return;

        }

        caster.Way += moved;
        caster.Moved = _frame;
        caster.Changed = _frame;
        caster.Center = center;
        caster.Rotation = rotation;
        caster.Radius = radius;
        caster.Pose = pose;
        caster.Model = model;

    }

    // Tells the cache which kept maps this frame's movement has made untrue, before it settles what to draw.
    public void Judge(ShadowCache cache) {

        for (var c = _count - 1; c >= 0; c--) {

            ref var caster = ref _casters[c];

            var gone = caster.Met != _frame;
            var speed = caster.Step.Length();
            var along = !gone && (caster.Step - cache.EyeStep).Length() < speed / 2;

            for (var i = 0; i < cache.Count; i++) {

                var bit = 1 << i;

                if (along && speed > Riding * cache.WantedTexel(i) && cache.Shows(i, caster.Center, caster.Radius)) {

                    cache.Ride(i);

                }

                if (!cache.Kept(i)) {

                    continue;

                }

                var moved = gone || caster.Way - caster.Drawn[i] > Seen * cache.Texel(i);

                if ((caster.Still & bit) != 0) {

                    if (moved) {

                        cache.Break(i);

                    }

                } else if ((caster.Over & bit) != 0 ? moved : !gone && caster.Changed == _frame && cache.Touches(i, caster.Center, caster.Radius)) {

                    cache.Stir(i);

                }

            }

            if (gone) {

                Remove(c);

            }

        }

    }

    // Takes note of what each map drawn in this frame holds, once the cache has settled.
    public void Commit(ShadowCache cache) {

        for (var i = 0; i < cache.Count; i++) {

            var action = cache.Action(i);

            if (action is ShadowAction.Whole or ShadowAction.Movers) {

                Commit(cache, i, action == ShadowAction.Whole);

            }

        }

    }

    private void Commit(ShadowCache cache, int map, bool whole) {

        var bit = 1 << map;
        var rect = default(ShadowRect);

        for (var c = 0; c < _count; c++) {

            ref var caster = ref _casters[c];

            if (whole) {

                caster.Still &= ~bit;

            } else if ((caster.Still & bit) != 0) {

                continue;

            }

            caster.Over &= ~bit;

            if (!cache.Touches(map, caster.Center, caster.Radius)) {

                continue;

            }

            caster.Drawn[map] = caster.Way;

            if (whole && _frame - caster.Moved > Rest) {

                caster.Still |= bit;

                continue;

            }

            caster.Over |= bit;
            rect = rect.Union(cache.Footprint(map, caster.Center, caster.Radius));

        }

        _rects[map] = rect;

    }

    // Whether a map draws an object among those that stand still, or among those that move.
    public bool Draws(Entity entity, int map, bool moving) {

        return _places.TryGetValue(entity, out var place) && ((moving ? _casters[place].Over : _casters[place].Still) >> map & 1) != 0;

    }

    private void Remove(int place) {

        _places.Remove(_casters[place].Entity);
        _count--;

        if (place < _count) {

            _casters[place] = _casters[_count];
            _places[_casters[place].Entity] = place;

        }

    }

}
