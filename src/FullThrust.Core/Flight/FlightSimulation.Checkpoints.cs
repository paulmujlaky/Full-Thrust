namespace FullThrust.Core.Flight;

// The whole flight at one moment, to go back to.
public sealed class Checkpoint {

    public required string Name { get; init; }

    public required double Time { get; init; }

    public required List<Vessel> Vessels { get; init; }

    public required int Focus { get; init; }

    public required List<PadState> Pads { get; init; }

    public required List<FlightRecord> Records { get; init; }

    public required List<Delivery> Deliveries { get; init; }

    public required ulong Luck { get; init; }

    public required bool ArmsWorked { get; init; }

    public required Dictionary<int, double> WaterUntil { get; init; }

}

public sealed partial class FlightSimulation {

    private readonly List<Checkpoint> _checkpoints = [];

    private readonly List<(Vessel Vessel, string Name)> _checkpointsDue = [];
    private bool _armsWorked;

    // Oldest first.
    public IReadOnlyList<Checkpoint> Checkpoints => _checkpoints;

    // Counts the times the flight was put back, so whoever draws it knows to start over.
    public int Restores { get; private set; }

    // Kept at the end of a step, when it is settled which vessel the pilot goes on with.
    private void KeepDue() {

        foreach (var (vessel, name) in _checkpointsDue) {

            if (vessel == Focus) {

                Keep(name);

            }

        }

        _checkpointsDue.Clear();

    }

    public void Keep(string name) {

        _checkpoints.Add(new Checkpoint {

            Name = name,
            Time = Time,
            Vessels = [.. _vessels.Select(v => v.Copy())],
            Focus = Focus is null ? -1 : _vessels.IndexOf(Focus),
            Pads = [.. _pads.Select(p => p.Save())],
            Records = [.. _records],
            Deliveries = [.. _deliveries],
            Luck = Failures.State,
            ArmsWorked = _armsWorked,
            WaterUntil = new(_waterUntil),

        });

    }

    // Drops what is remembered of the last flight.
    public void Forget() {

        _records.Clear();
        _deliveries.Clear();
        _checkpoints.Clear();
        _checkpointsDue.Clear();
        _blasts.Clear();
        _scars.Clear();
        _wrecks.Clear();
        _why.Clear();
        _waterUntil.Clear();
        _armsWorked = false;

    }

    // Puts everything back as it was; checkpoints made since are forgotten. The caller sets the clock to the checkpoint's time.
    public void Restore(Checkpoint checkpoint) {

        foreach (var vessel in _vessels) {

            if (vessel.Body >= 0) {

                _bodies.Destroy(vessel.Body);

            }

        }

        ClearSurroundings();
        _vessels.Clear();
        _removed.Clear();
        _scars.RemoveAll(s => s.Time > checkpoint.Time);
        _wrecks.RemoveAll(w => w.Born > checkpoint.Time);
        _why.Clear();
        _blasts.Clear();
        _records.Clear();
        _records.AddRange(checkpoint.Records);
        _deliveries.Clear();
        _deliveries.AddRange(checkpoint.Deliveries);
        _checkpoints.RemoveRange(_checkpoints.IndexOf(checkpoint) + 1, _checkpoints.Count - _checkpoints.IndexOf(checkpoint) - 1);
        _checkpointsDue.Clear();

        foreach (var vessel in checkpoint.Vessels) {

            _vessels.Add(vessel.Copy());

        }

        for (var i = 0; i < _pads.Count; i++) {

            _pads[i].Restore(checkpoint.Pads[i]);

        }

        _waterUntil.Clear();

        foreach (var (pad, until) in checkpoint.WaterUntil) {

            _waterUntil[pad] = until;

        }

        Failures.State = checkpoint.Luck;
        _armsWorked = checkpoint.ArmsWorked;
        Focus = checkpoint.Focus >= 0 ? _vessels[checkpoint.Focus] : null;
        Time = checkpoint.Time;
        Restores++;

    }

    // The ground and pad bodies are laid anew round wherever the focus is next.
    private void ClearSurroundings() {

        if (_ground >= 0) {

            _bodies.Destroy(_ground);
            _ground = -1;

        }

        for (var i = 0; i < _padBodies.Length; i++) {

            DropPad(i);

        }

    }

}
