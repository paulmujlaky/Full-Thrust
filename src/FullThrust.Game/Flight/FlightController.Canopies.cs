using Brutal.Numerics;
using FullThrust.Core.Ecs;
using FullThrust.Core.Flight;
using FullThrust.Core.Rendering;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;

namespace FullThrust.Game.Flight;

// Draws parachutes where Core/Flight/Parachutes.cs has them: lines as they are drawn out and go slack, and the cloth as it fills, presses on its neighbours and falls in.
public sealed partial class FlightController {

    // Metres across of cloth and lines still bundled up.
    private const double Bundle = 0.5;

    // Ripples in steady air, and what filling and falling in add to them.
    private const double Rippling = 0.22;
    private const double Filling = 2.5;
    private const double Falling = 0.8;

    // Share of its slack that a line hangs down by, and the least of its thickness that cloth on the ground keeps.
    private const double Sag = 0.3;
    private const double Thinnest = 0.05;

    private Entity[] _canopies = [];
    private Entity[] _risers = [];

    private void DressCanopies(VehicleDefinition vehicle) {

        _canopies = new Entity[vehicle.Parts.Length];
        _risers = new Entity[vehicle.Parts.Length];

    }

    private void SyncCanopy(Vessel vessel, int part) {

        if (vessel.Vehicle.Parts[part].Data.Parachute is not { } data) {

            return;

        }

        ref readonly var canopy = ref vessel.Canopies[part];

        if (canopy.Phase == CanopyPhase.Packed) {

            Destroy(ref _canopies[part]);
            Destroy(ref _risers[part]);
            return;

        }

        if (_canopies[part].IsNull) {

            _canopies[part] = Create($"{vessel.Vehicle.Parts[part].Name} canopy", _models!.Canopies[part]);
            _risers[part] = Create($"{vessel.Vehicle.Parts[part].Name} riser", _models.Risers[part]);

        }

        var center = vessel.CenterOfMass;
        var up = double3.Normalize(-vessel.Environment.Gravity);
        var span = canopy.Place - canopy.Foot;
        var whole = data.Lines * Parachutes.Middle;
        var riser = data.RiserLength / whole;

        // Where the riser ends and the lines fan out: it hangs through once they are slack, down to the ground at the most.
        var slack = canopy.Taut ? Math.Sqrt(Math.Max(whole * whole - span.LengthSquared(), 0)) * Sag : 0;
        var fan = canopy.Foot + span * riser;

        if (canopy.Phase == CanopyPhase.Gone) {

            var clear = canopy.Height + double3.Dot(fan - canopy.Place, up) - 0.1;

            fan -= up * (clear > 0 ? Math.Min(slack, clear) : clear);

        }

        var rise = canopy.Place - fan;
        var length = Math.Max(rise.Length(), 0.1);
        var turn = SpaceMath.FromTo(double3.UnitY, rise / length);
        var width = Math.Max(Parachutes.Radius(data, canopy) * 2, Bundle);
        var strap = fan - canopy.Foot;

        Shape(_risers[part], center + canopy.Foot, SpaceMath.FromTo(double3.UnitY, double3.Normalize(strap)), Math.Max(strap.Length(), 0.05), 1);
        Shape(_canopies[part], center + fan, turn, length * (data.Lines - data.RiserLength) / (whole - data.RiserLength), width);

        ref var model = ref _world.Get<ModelInstance>(_canopies[part]);

        var flutter = Rippling + Filling * Math.Abs(canopy.Swell) + Falling * canopy.Limp * (1 - canopy.Limp) * 4;
        var seed = part * 0.381966;

        model.Skin = ClothSkin.Pack(canopy.Down ? 0 : canopy.Age + part * 7, canopy.Down ? 0 : flutter, canopy.Limp, doubleQuat.Conjugate(turn) * canopy.Press, seed - Math.Floor(seed));

        var flat = canopy.Phase == CanopyPhase.Gone ? Math.Clamp(canopy.Height / (width / 2), Thinnest, 1) : 1;

        model.Squeeze = new float4(SpaceMath.ToFloat(up), (float)(1 - flat));

    }

    private void Shape(Entity entity, double3 position, doubleQuat rotation, double length, double width) {

        if (entity.IsNull) {

            return;

        }

        _world.Get<Transform>(entity) = new Transform(position, rotation);

        ref var model = ref _world.Get<ModelInstance>(entity);

        model.Stretch = (float)length - 1;
        model.Width = (float)width;

    }

}
