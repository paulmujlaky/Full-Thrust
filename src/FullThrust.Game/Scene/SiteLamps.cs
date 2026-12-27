using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Terrain;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Scene;

// The lamps of one structure, in its own frame, fixed to its body.
public sealed record LampSet(int Body, double3 Position, doubleQuat Rotation, List<StripLamp> Lamps);

// What lights runways in the dark: which sets of lamps show, and the floodlights at the end that is landed on.
public sealed class SiteLamps {

    // Metres from which lamps no longer show, and floodlights no longer light anything seen.
    private const double Reach = 80_000;
    private const double FloodReach = 25_000;

    // Sines of the sun's height at which lamps come on and are all lit.
    private const double Dusk = 0.035;
    private const double Dark = -0.02;

    // The arc of a xenon lamp, bluer than any other here.
    private static readonly float3 Xenon = new(0.95f, 0.98f, 1.05f);

    private sealed class Strip {

        public required Runway Near;
        public required Runway Far;

        public bool Reversed;

    }

    private readonly CelestialSystem _bodies;
    private readonly FloatingOrigin _origin;
    private readonly SceneLighting _lighting;

    private readonly List<LampSet> _sets;
    private readonly List<Strip> _strips = [];
    private readonly List<(int Set, float3 Center, doubleQuat Turn, float Share)> _lit = [];

    public SiteLamps(CelestialSystem bodies, FloatingOrigin origin, SceneLighting lighting, List<LampSet> sets) {

        _bodies = bodies;
        _origin = origin;
        _lighting = lighting;
        _sets = sets;

        foreach (var body in bodies.Bodies) {

            for (var s = 0; body.Terrain is { } terrain && body.TerrainData is { } data && s < Math.Min(terrain.Sites.Count, data.Sites.Count); s++) {

                if (data.Sites[s].Runway is { Floodlights.Count: > 0 } strip) {

                    _strips.Add(new Strip { Near = new Runway(body, terrain.Sites[s], strip, false), Far = new Runway(body, terrain.Sites[s], strip, true) });

                }

            }

        }

    }

    public IReadOnlyList<LampSet> Sets => _sets;

    // The sets to draw this frame: their place relative to the render origin, how they are turned, and the share they are lit by.
    public IReadOnlyList<(int Set, float3 Center, doubleQuat Turn, float Share)> Lit => _lit;

    public void Update(double3 camera, double time) {

        _lit.Clear();

        for (var i = 0; i < _sets.Count; i++) {

            var set = _sets[i];

            if (Shown(set.Body, set.Position, camera, time, Reach) is var (place, share) && share > 0) {

                _lit.Add((i, _origin.ToLocal(place), doubleQuat.Normalize(_bodies.Bodies[set.Body].RotationAt(time) * set.Rotation), share));

            }

        }

        foreach (var strip in _strips) {

            if (Shown(strip.Near.Body, strip.Near.Center, camera, time, FloodReach) is var (_, share) && share > 0) {

                Flood(strip, camera, time, share);

            }

        }

    }

    private (double3 Place, float Share) Shown(int body, double3 bodyFixed, double3 camera, double time, double reach) {

        var place = _bodies.BodyFixedToWorld(body, bodyFixed, time).Position;

        if ((place - camera).LengthSquared() > reach * reach) {

            return (place, 0);

        }

        var up = _bodies.Bodies[body].RotationAt(time) * double3.Normalize(bodyFixed);
        var share = Math.Clamp((Dusk - double3.Dot(up, SpaceMath.ToDouble(_lighting.SunDirection))) / (Dusk - Dark), 0, 1);

        return (place, (float)share);

    }

    private void Flood(Strip strip, double3 camera, double time, float share) {

        var along = strip.Near.Along(_bodies.WorldToBodyFixed(strip.Near.Body, camera, time)).X;

        // Whoever is over the strip has already come in over one end of it.
        strip.Reversed = along > strip.Near.Length || along > 0 && strip.Reversed;

        var end = strip.Reversed ? strip.Far : strip.Near;

        foreach (var light in strip.Near.Data.Floodlights) {

            var from = Place(end, light.Position, time);
            var beam = SpaceMath.ToFloat(double3.Normalize(Place(end, light.Target, time) - from));

            _lighting.SiteLights.Add(_origin.ToLocal(from), (float)light.Soften, Xenon * ((float)light.Candela * share), new float4(beam, (float)light.Beam), shadowless: true);

        }

    }

    private double3 Place(Runway end, double[] at, double time) => _bodies.BodyFixedToWorld(end.Body, end.At(at[0], at[1], at[2]), time).Position;

}
