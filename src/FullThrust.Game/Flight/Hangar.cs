using System.Text.Json;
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

    // The flight as it was last set up, kept between runs.
    private sealed record Setup(VehicleDesign Vehicle, MissionDesign Mission);

    // A vehicle whose models are being got ready.
    private sealed record Dressing(VehicleDefinition Vehicle, VehicleModels Models, Task<ModelLibrary.Batch> Batch);

    private sealed record Rehearsing(Task<MissionPlan> Task, CancellationTokenSource Cancel) {

        public double Progress;

    }

    private readonly CelestialSystem _system;
    private readonly GameSettings _settings;
    private readonly PlanCache _plans;
    private readonly Dictionary<string, VehicleDefinition?> _sketches = [];

    private Dressing? _dressing;

    // One that looks like the vehicle on the pad already, and is only put there to fly.
    private Dressing? _spare;

    private Rehearsing? _rehearsing;
    private double _quiet = double.PositiveInfinity;

    public Hangar(CelestialSystem system, GameSettings settings, string data, string systemFile) {

        var designs = Path.Combine(data, "design");

        _system = system;
        _settings = settings;

        Library = DesignLibrary.Load(designs);
        Outlines = Task.Run(() => MapOutlines.Load(Path.Combine(data, "maps")));
        Catalog = DesignCatalog.Load(Path.Combine(data, "designs"), Path.Combine(GameSettings.Folder, "designs"));
        _plans = new PlanCache(Path.Combine(GameSettings.Folder, "plans"), Library, [.. Directory.GetFiles(designs, "*.json", SearchOption.AllDirectories), systemFile]);

        // Designs from an older game may not hold together any more.
        foreach (var mission in Catalog.Missions.Where(m => !Holds(Catalog.Vehicles[0], m)).ToList()) {

            Catalog.Forget(mission.Id);

        }

        foreach (var vehicle in Catalog.Vehicles.Where(v => v.Own ? !RocketEditor.Knows(v, Library) : !Holds(v, Usual(v))).ToList()) {

            Catalog.Forget(vehicle.Id);

        }

        var asked = Catalog.Vehicle(settings.Vehicle);

        // Only a script gets to see one that is not offered.
        var chosen = settings.Scripted && asked is not null ? asked : Vehicles.FirstOrDefault(v => v.Id == asked?.Id || v.Id == asked?.Variant) ?? Vehicles[0];

        Vehicle = StageBuilder.Copy(chosen);
        Mission = StageBuilder.Copy(Planned(chosen).Find(m => m.Id == settings.Mission) ?? Usual(chosen));

        if (!settings.Scripted && Remembered() is { } last && last.Vehicle.Id == Vehicle.Id && last.Mission.Id == Mission.Id) {

            (Vehicle, Mission) = (last.Vehicle, last.Mission);

        }

        Reckon();

    }

    public DesignLibrary Library { get; }

    // Read on the side, for the map of launch sites.
    public Task<MapOutlines> Outlines { get; }

    public DesignCatalog Catalog { get; }

    // What there is to choose from; the player's own come last, once they are finished.
    public IReadOnlyList<VehicleDesign> Vehicles => [.. Catalog.Vehicles.Where(v => (Catalog.IsPreset(v.Id) || v.Own && v.Capacity > 0) && v.Variant.Length == 0)];

    // What there is to go on building from: the player's own, and those of the others that the bench has all parts of.
    public IEnumerable<VehicleDesign> Own => Catalog.Vehicles.Where(v => v.Own);

    public IEnumerable<VehicleDesign> Models => Vehicles.Where(v => !v.Own && RocketEditor.Knows(v, Library));

    // The player's own copies of the two that were chosen, to change.
    public VehicleDesign Vehicle { get; private set; }

    public MissionDesign Mission { get; private set; }

    // The two as they are now, before any rehearsal.
    public CompiledVehicle Made { get; private set; } = null!;

    // Null while it cannot be put together.
    public VehicleDefinition? Drawn { get; private set; }

    // Where the vehicle could leave from.
    public IReadOnlyList<SiteChoice> Sites { get; private set; } = [];

    // Those it could fly from the site that was chosen.
    public IReadOnlyList<MissionDesign> Missions { get; private set; } = [];

    // How the mission will be flown, once it has been rehearsed.
    public MissionPlan? Plan { get; private set; }

    // Of the rehearsal under way, from 0 to 1.
    public double Progress => _rehearsing?.Progress ?? (Plan is null ? 0 : 1);

    public IReadOnlyList<string> Problems => Made.Problems.Count > 0 ? Made.Problems : Plan?.Problems ?? [];

    // Whether it can leave the pad at all; a rehearsal that ended badly does not stop anyone from trying.
    public bool Ready => Made.Problems.Count == 0 && Plan is not null && _dressing is null && double.IsInfinity(_quiet);

    // Puts a vehicle on the pad once its models are ready.
    public Action<VehicleDefinition, VehicleModels, ModelLibrary.Batch>? Stand { get; set; }

    // Whether what stands on the pad looks the same already.
    public Func<VehicleDefinition, VehicleModels, bool>? Shows { get; set; }

    // The vehicle that is ready to be put on the pad, if there is one.
    public VehicleDefinition? Waiting => _dressing is { Batch.IsCompleted: true } ready && !Shows!(ready.Vehicle, ready.Models) ? ready.Vehicle : null;

    public Func<VehicleDefinition, VehicleModels>? Register { get; set; }

    public Func<VehicleModels, ModelLibrary.Batch>? Prepare { get; set; }

    public void Choose(VehicleDesign vehicle) {

        Vehicle = StageBuilder.Copy(vehicle);
        Mission = StageBuilder.Copy(Usual(vehicle));
        Changed();

    }

    public void Choose(MissionDesign mission) {

        Mission = StageBuilder.Copy(mission);

        if (Vehicle.Cargo is { } cargo && Preset.Cargo is { } usual) {

            (cargo.Payload, cargo.Mass) = (usual.Payload, mission.Payload > 0 ? mission.Payload : usual.Mass);

        }

        Changed();

    }

    // The mission moves along if it can be flown from there.
    public void Choose(SiteChoice site) {

        if (MissionChoices.From(site, Vehicle, Mission, Library) is not { } moved) {

            Choose(Offered(site)[0]);

            return;

        }

        Mission = moved;
        Changed();

    }

    public void Change(Action<VehicleDesign, MissionDesign> change) {

        change(Vehicle, Mission);
        Changed();

    }

    // Saves one the player has built, as it is now.
    public void Save(VehicleDesign design) {

        _sketches.Remove(design.Id);
        Catalog.Save(StageBuilder.Copy(design));

    }

    // The same once it is done, with what it can lift; an empty bench is nothing to keep.
    public void Keep(VehicleDesign design) {

        if (design.Stages.Count == 0) {

            return;

        }

        design.Capacity = Finished(design) ? new RocketEditor(Library, StageBuilder.Copy(design)).Capacity() : 0;
        Save(design);

    }

    // Waits until no models are being read.
    public void Rest() => _dressing?.Batch.Wait();

    public void Delete(VehicleDesign design) {

        _sketches.Remove(design.Id);
        Catalog.Delete(design.Id);
        Refresh();

    }

    // The one that is chosen may have been rebuilt meanwhile, or be there no more.
    public void Refresh() {

        if (Vehicle.Own) {

            Choose(Vehicles.FirstOrDefault(v => v.Id == Vehicle.Id) ?? Vehicles[0]);

        }

    }

    // Whether nothing is missing from it; those that came with the game are whole.
    public bool Finished(VehicleDesign vehicle) => !vehicle.Own || new RocketEditor(Library, StageBuilder.Copy(vehicle)).Trouble().What.Length == 0;

    // The vehicle as it was chosen, before any change for this flight.
    public VehicleDesign Preset => Catalog.Vehicle(Vehicle.Id)!;

    // Something about the vehicle or the mission is different from before.
    private void Changed() {

        Fit();

        _quiet = 0;
        _rehearsing?.Cancel.Cancel();
        _rehearsing = null;
        Plan = null;

        Reckon();
        (_settings.Vehicle, _settings.Mission) = (Vehicle.Id, Mission.Id);

    }

    // Whether it is written for a vehicle with side boosters if this one has any, and for one without if not.
    private bool Concerns(MissionDesign mission) => mission.Endings.Exists(e => e.Stage == "side") == (Preset.Side is { Count: > 0 });

    // A stage that is not to come back goes without its legs and fins.
    private void Fit() {

        for (var i = 0; i < Vehicle.Stages.Count - 1; i++) {

            Fit(Vehicle.Stages[i], Preset.Stages[i], Vehicle.Stages[i].Id);

        }

        if (Vehicle.Side is { } side) {

            Fit(side.Stage, Preset.Side!.Stage, "side");

        }

    }

    private void Fit(StageDesign stage, StageDesign usual, string id) => stage.Options = Mission.Ending(id).Do == Endings.Expend ? [] : [.. usual.Options];

    // A vehicle of the catalog to draw beside the others, or null if it cannot be put together.
    public VehicleDefinition? Sketch(VehicleDesign vehicle) {

        if (!_sketches.TryGetValue(vehicle.Id, out var sketch)) {

            _sketches[vehicle.Id] = sketch = vehicle.Own ? new RocketEditor(Library, StageBuilder.Copy(vehicle)).Built : Build(VehicleCompiler.Compile(vehicle, Usual(vehicle), Library));

        }

        return sketch;

    }

    // Whether everything a design names is still there; what else is wrong with it the player can put right.
    private bool Holds(VehicleDesign vehicle, MissionDesign mission) {

        try {

            MissionOutline.Read(vehicle, mission, Library);
            VehicleCompiler.Compile(vehicle, mission, Library);

            return true;

        } catch (Exception error) when (error is InvalidDataException or KeyNotFoundException or InvalidOperationException or ArgumentException) {

            Log.Info($"{vehicle.Name} on {mission.Name} cannot be put together: {error.Message}");

            return false;

        }

    }

    // The missions that came with the game and that the vehicle can fly, from wherever they usually leave.
    private List<MissionDesign> _suited = [];

    private List<MissionDesign> Offered(SiteChoice site) {

        var offered = _suited.Select(m => MissionChoices.From(site, Preset, m, Library)).OfType<MissionDesign>().ToList();

        // One that a script asked for need not be among them.
        return offered.Exists(m => m.Id == Mission.Id) || Mission.Site != site.Id ? offered : [Mission, .. offered];

    }

    // Those that came with the game, or for one of the player's own those made for it.
    private List<MissionDesign> Planned(VehicleDesign vehicle) => !vehicle.Own ? [.. Catalog.Missions.Where(m => Catalog.IsPreset(m.Id))] : Finished(vehicle) ? OwnMissions.For(vehicle, Library) : [];

    private void Reckon() {

        if (!Finished(Preset)) {

            (Made, Drawn) = (new CompiledVehicle(new VehicleData(), ["The rocket is not finished."]), null);
            (_suited, Sites, Missions) = ([], [], []);

            return;

        }

        Made = VehicleCompiler.Compile(Vehicle, Mission, Library);
        _suited = Planned(Preset).FindAll(m => (Preset.Own || Concerns(m)) && MissionChoices.Suits(Preset, m, Library));
        Sites = MissionChoices.Sites(Preset, _suited, Library);
        Missions = Offered(Library.Site(Mission.Site));
        Drawn = Build(Made);

    }

    // Puts the vehicle that waits on the pad.
    public void Swap() {

        if (_dressing is { Batch.IsCompleted: true } ready) {

            (_dressing, _spare) = (null, null);
            Stand!(ready.Vehicle, ready.Models, ready.Batch.Result);

        }

    }

    // Has the vehicle exactly as designed on the pad, whatever can be seen of it.
    public void Equip() {

        if (_spare is { } spare) {

            _spare = null;
            Stand!(spare.Vehicle, spare.Models, spare.Batch.Result);

        }

    }

    // Once a frame while it is open.
    public void Update(double realSeconds) {

        if (_dressing is { Batch.IsCompletedSuccessfully: true } ready && Shows!(ready.Vehicle, ready.Models)) {

            (_dressing, _spare) = (null, ready);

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

    // A vehicle as designed, or null while it cannot be put together.
    private static VehicleDefinition? Build(CompiledVehicle made) {

        try {

            return VehicleDefinition.Build(made.Data);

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

    private MissionDesign Usual(VehicleDesign vehicle) => (vehicle.Own ? Planned(vehicle).FirstOrDefault() : Catalog.Mission(vehicle.Mission)) ?? Catalog.Missions[0];

    private static string SetupPath => Path.Combine(GameSettings.Folder, "flight.json");

    // Null if there is none, or it is from an older game and does not hold together any more.
    private Setup? Remembered() {

        try {

            return JsonSerializer.Deserialize<Setup>(File.ReadAllText(SetupPath), DesignLibrary.Options) is { } setup && Holds(setup.Vehicle, setup.Mission) ? setup : null;

        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) {

            return null;

        }

    }

    private void Save() {

        if (_settings.Scripted) {

            return;

        }

        try {

            Directory.CreateDirectory(GameSettings.Folder);
            File.WriteAllText(SetupPath, JsonSerializer.Serialize(new Setup(Vehicle, Mission), DesignLibrary.Options));

        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {

            Log.Info($"The flight could not be saved: {error.Message}");

        }

    }

    private void Dress() {

        if (Drawn is not { } vehicle) {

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
