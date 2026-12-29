using Brutal.Numerics;
using FullThrust.Core.Ecs;
using FullThrust.Core.Flight;
using FullThrust.Core.Rendering;
using FullThrust.Core.Space;

namespace FullThrust.Game.Flight;

// One entity for each piece of wreckage, and for each piece of a hull that has lost some of itself and flies on.
public sealed partial class FlightController {

    private readonly Dictionary<int, Entity> _wrecks = [];
    private readonly Dictionary<(int Stage, int Cell), Entity> _cells = [];
    private readonly List<int> _swept = [];
    private readonly HashSet<int> _lying = [];

    // The model of a cell of a stage's hull, from the stage's own model; -1 without one.
    public Func<int, int, int>? Shards { get; set; }

    private void SyncWrecks() {

        _lying.Clear();

        foreach (var wreck in Simulation.Wrecks) {

            _lying.Add(wreck.Id);

            if (wreck.Vehicle != _vehicle) {

                continue;

            }

            if (!_wrecks.TryGetValue(wreck.Id, out var entity)) {

                _wrecks[wreck.Id] = entity = Create($"Wreck {wreck.Kind} {wreck.Id}", ModelOf(wreck));

            }

            if (entity.IsNull) {

                continue;

            }

            var place = _system.BodyFixedToWorld(wreck.Body, wreck.Position, Simulation.Time).Position;

            _world.Get<Transform>(entity) = new Transform(place, doubleQuat.Normalize(_system[wreck.Body].RotationAt(Simulation.Time) * wreck.Rotation));
            _world.Get<ModelInstance>(entity).Skin = WreckSkin.Pack(wreck, Simulation.Time);

        }

        _swept.Clear();

        foreach (var id in _wrecks.Keys) {

            if (!_lying.Contains(id)) {

                _swept.Add(id);

            }

        }

        foreach (var id in _swept) {

            _world.Destroy(_wrecks[id]);
            _wrecks.Remove(id);

        }

    }

    private int ModelOf(Wreck wreck) => wreck.Kind switch {

        WreckKind.Shell => Shards?.Invoke(_models!.Stages[wreck.Index], wreck.Cell) ?? -1,
        WreckKind.Engine => _models!.Engines[wreck.Index],
        _ => _models!.Parts[wreck.Index],

    };

    // A hull with holes in it is drawn cell by cell.
    private void SyncTorn(Vessel vessel, int stage, int3 skin) {

        var torn = vessel.Torn[stage];

        if (torn == 0 || Shards is null || _stages[stage].IsNull && !_cells.Keys.Any(k => k.Stage == stage)) {

            return;

        }

        var definition = vessel.Vehicle.Stages[stage];
        var shell = HullShell.Cells(definition);

        if (!_stages[stage].IsNull && Shards(_models!.Stages[stage], 0) >= 0) {

            Destroy(ref _stages[stage]);

        }

        for (var c = 0; c < shell.Length; c++) {

            var gone = (torn >> c & 1) != 0;

            if (!_cells.TryGetValue((stage, c), out var entity)) {

                _cells[(stage, c)] = entity = gone ? Entity.Null : Create($"{definition.Data.Name} hull {c}", Shards(_models!.Stages[stage], c));

            }

            if (entity.IsNull) {

                continue;

            }

            if (gone) {

                _world.Destroy(entity);
                _cells[(stage, c)] = Entity.Null;

                continue;

            }

            Place(_world.Store<Transform>(), entity, vessel, definition.Origin + shell[c].Center, Core.Vehicles.VehicleDefinition.AboutAxis(shell[c].Azimuth));
            _world.Get<ModelInstance>(entity).Skin = skin;

        }

    }

    private void DropCells(int stage) {

        foreach (var key in _cells.Keys.Where(k => k.Stage == stage || stage < 0).ToList()) {

            _world.Destroy(_cells[key]);
            _cells.Remove(key);

        }

    }

    private void DropWrecks() {

        foreach (var entity in _wrecks.Values) {

            _world.Destroy(entity);

        }

        _wrecks.Clear();
        DropCells(-1);

    }

}
