using Brutal.Logging;
using FullThrust.Core.Bodies;
using FullThrust.Core.Design;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Platform;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Flight;

// The vehicle and the mission that are being put together, and what follows from them: how it stands on the pad, and the flight plan rehearsed beside the game.
public sealed class Hangar {

    // Real seconds without a change before the pad follows and the mission is flown through.
    private const double Settle = 0.35;

    private static readonly LogCategory Log = LogCategory.Make("Hangar");

    // A vehicle whose models are being got ready.
    private sealed record Dressing(VehicleDefinition Vehicle, VehicleModels Models, Task<ModelLibrary.Batch> Batch);

    private sealed record Rehearsing(Task<MissionPlan> Task, CancellationTokenSource Cancel) {

        public double Progress;

    }

    private readonly CelestialSystem _system;
    private readonly GameSettings _settings;
    private readonly PlanCache _plans;

    private Dressing? _dressing;
    private Rehearsing? _rehearsing;
    private double _quiet = double.PositiveInfinity;

    public Hangar(CelestialSystem system, GameSettings settings, string data, string systemFile) {

        var designs = Path.Combine(data, "design");

        _system = system;
        _settings = settings;

        Library = DesignLibrary.Load(designs);
        Catalog = DesignCatalog.Load(Path.Combine(data, "designs"), Path.Combine(GameSettings.Folder, "designs"));
        _plans = new PlanCache(Path.Combine(GameSettings.Folder, "plans"), Library, [.. Directory.GetFiles(designs, "*.json", SearchOption.AllDirectories), systemFile]);

        Vehicle = Catalog.Vehicle(settings.Vehicle) ?? Catalog.Vehicles[0];
        Mission = Catalog.Mission(settings.Mission) ?? Usual(Vehicle);
        Made = VehicleCompiler.Compile(Vehicle, Mission, Library);

        // A design from an older game may not hold together any more.
        if (Build() is null) {

            Vehicle = Catalog.Vehicles[0];
            Mission = Usual(Vehicle);
            Made = VehicleCompiler.Compile(Vehicle, Mission, Library);

        }

    }

    public DesignLibrary Library { get; }

    public DesignCatalog Catalog { get; }

    public VehicleDesign Vehicle { get; private set; }

    public MissionDesign Mission { get; private set; }

    // The two as they are now, before any rehearsal.
    public CompiledVehicle Made { get; private set; }

    // How the mission will be flown, once it has been rehearsed.
    public MissionPlan? Plan { get; private set; }

    // Of the rehearsal under way, from 0 to 1.
    public double Progress => _rehearsing?.Progress ?? (Plan is null ? 0 : 1);

    public IReadOnlyList<string> Problems => Made.Problems.Count > 0 ? Made.Problems : Plan?.Problems ?? [];

    // Whether it can leave the pad at all; a rehearsal that ended badly does not stop anyone from trying.
    public bool Ready => Made.Problems.Count == 0 && Plan is not null && _dressing is null && double.IsInfinity(_quiet);

    // Puts a vehicle on the pad once its models are ready.
    public Action<VehicleDefinition, VehicleModels, ModelLibrary.Batch>? Stand { get; set; }

    public Func<VehicleDefinition, VehicleModels>? Register { get; set; }

    public Func<VehicleModels, ModelLibrary.Batch>? Prepare { get; set; }

    public void Choose(VehicleDesign vehicle) {

        Vehicle = vehicle;
        Mission = Usual(vehicle);
        Changed();

    }

    public void Choose(MissionDesign mission) {

        Mission = mission;
        Changed();

    }

    // The vehicle, to change: a copy of its own if it came with the game.
    public VehicleDesign Edit() {

        if (Catalog.IsPreset(Vehicle.Id)) {

            Vehicle = StageBuilder.Copy(Vehicle);
            Vehicle.Name = Fresh(Vehicle.Name, Catalog.Vehicles.Select(v => v.Name));
            Vehicle.Id = Catalog.NewId(Vehicle.Name);

        }

        return Vehicle;

    }

    public MissionDesign EditMission() {

        if (Catalog.IsPreset(Mission.Id)) {

            Mission = StageBuilder.Copy(Mission);
            Mission.Name = Fresh(Mission.Name, Catalog.Missions.Select(m => m.Name));
            Mission.Id = Catalog.NewId(Mission.Name);

        }

        return Mission;

    }

    // Something about the vehicle or the mission is different from before.
    public void Changed() {

        _quiet = 0;
        _rehearsing?.Cancel.Cancel();
        _rehearsing = null;
        Plan = null;

        Made = VehicleCompiler.Compile(Vehicle, Mission, Library);
        (_settings.Vehicle, _settings.Mission) = (Vehicle.Id, Mission.Id);

    }

    public void Delete() {

        if (Catalog.IsPreset(Vehicle.Id)) {

            return;

        }

        Catalog.Delete(Vehicle.Id);
        Choose(Catalog.Vehicles[0]);

    }

    public void DeleteMission() {

        if (Catalog.IsPreset(Mission.Id)) {

            return;

        }

        Catalog.Delete(Mission.Id);
        Choose(Usual(Vehicle));

    }

    // Once a frame while it is open.
    public void Update(double realSeconds) {

        if (_dressing is { Batch.IsCompleted: true } ready) {

            _dressing = null;
            Stand!(ready.Vehicle, ready.Models, ready.Batch.Result);

        }

        if (_rehearsing is { Task.IsCompleted: true } done) {

            _rehearsing = null;
            Take(done.Task);

        }

        _quiet += realSeconds;

        if (_quiet < Settle || double.IsInfinity(_quiet) || _dressing is not null) {

            return;

        }

        _quiet = double.PositiveInfinity;

        Save();
        Dress();
        Rehearse();

    }

    // Looks for the plan if there is none yet.
    public void Open() {

        if (Plan is null && _rehearsing is null) {

            Rehearse();

        }

    }

    // The vehicle as designed, or null while it cannot be put together.
    public VehicleDefinition? Build() {

        try {

            return VehicleDefinition.Build(Made.Data);

        } catch (InvalidDataException) {

            return null;

        }

    }

    // Plans the mission here and now, for a flight that is to start at once.
    public VehicleDefinition Ripen() {

        if (Plan is null) {

            Plan = _plans.Find(Vehicle, Mission);

            if (Plan is null) {

                Log.Info($"Rehearsing {Mission.Name} with {Vehicle.Name}");

                Plan = new MissionPlanner(_system, Library).Plan(Vehicle, Mission);
                _plans.Keep(Vehicle, Mission, Plan);

            }

        }

        foreach (var problem in Problems) {

            Log.Info(problem);

        }

        _quiet = double.PositiveInfinity;

        return VehicleDefinition.Build(Plan.Data);

    }

    private MissionDesign Usual(VehicleDesign vehicle) => Catalog.Mission(vehicle.Mission) ?? Catalog.Missions[0];

    private static string Fresh(string name, IEnumerable<string> taken) {

        for (var n = 2; ; n++) {

            if (!taken.Contains($"{name} {n}")) {

                return $"{name} {n}";

            }

        }

    }

    // The player's own designs are kept as they change; those of the game never do.
    private void Save() {

        if (_settings.Scripted) {

            return;

        }

        try {

            if (!Catalog.IsPreset(Vehicle.Id)) {

                Vehicle.Mission = Mission.Id;
                Catalog.Save(Vehicle);

            }

            if (!Catalog.IsPreset(Mission.Id)) {

                Catalog.Save(Mission);

            }

        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {

            Log.Info($"The design could not be saved: {error.Message}");

        }

    }

    private void Dress() {

        if (Build() is not { } vehicle) {

            return;

        }

        var models = Register!(vehicle);

        _dressing = new Dressing(vehicle, models, Task.Run(() => Prepare!(models)));

    }

    private void Rehearse() {

        if (Made.Problems.Count > 0) {

            return;

        }

        if (_plans.Find(Vehicle, Mission) is { } known) {

            Plan = known;

            return;

        }

        // Copies, as the player may go on changing theirs.
        var (vehicle, mission) = (StageBuilder.Copy(Vehicle), StageBuilder.Copy(Mission));
        var cancel = new CancellationTokenSource();
        var planner = new MissionPlanner(_system, Library) { Threads = Math.Max(Environment.ProcessorCount / 2, 1) };
        Rehearsing? rehearsing = null;
        var progress = new Teller(share => _ = rehearsing is { } r ? r.Progress = share : 0);

        var task = Task.Factory.StartNew(() => {

            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;

            var plan = planner.Plan(vehicle, mission, progress: progress, cancel: cancel.Token);

            _plans.Keep(vehicle, mission, plan);

            return plan;

        }, cancel.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        _rehearsing = rehearsing = new Rehearsing(task, cancel);

    }

    private void Take(Task<MissionPlan> task) {

        if (task.IsCompletedSuccessfully) {

            Plan = task.Result;

        } else if (task.Exception?.InnerException is { } error and not OperationCanceledException) {

            Log.Info($"The rehearsal failed: {error}");
            Plan = new MissionPlan(Made.Data, new MissionTuning(), new Rehearsal(), ["The mission could not be rehearsed."]);

        }

    }

    // Straight from the worker; Progress would go through a context the game does not have.
    private sealed class Teller(Action<double> tell) : IProgress<double> {

        public void Report(double value) => tell(value);

    }

}
