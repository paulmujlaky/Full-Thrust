using System.Globalization;
using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Core.Design;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// The hangar's page for an engine: its nozzle to pull into shape, what it burns, and how hard it is driven.
public sealed partial class FlightHud {

    // Of the nozzle's drawing: its middle, the top of the chamber, and the most it may take up.
    private const double NozzleX = 230;
    private const double NozzleY = 180;
    private const double NozzleHeight = 440;
    private const double NozzleWidth = 300;

    // How far under the top of the chamber its throat is, by the throat's width.
    private const double NeckShare = 2.4;

    // Exit area over throat area.
    private const double LeastExpansion = 6;
    private const double MostExpansion = 200;

    // Whose engine it is: the stage's place, -1 for the side boosters, and which of its kinds.
    private int _engineStage;
    private int _engineKind;

    private void DrawEnginePage() {

        var library = Shed.Library;
        var vehicle = Shed.Vehicle;

        // The stage it belonged to may be gone.
        if (_engineStage >= vehicle.Stages.Count || _engineStage < 0 && vehicle.Side is null || _engineKind >= StageOf(vehicle, _engineStage).Engines.Count) {

            Turn(HangarPage.Vehicle);

            return;

        }

        var id = StageOf(vehicle, _engineStage).Engines[_engineKind].Engine;
        var engine = vehicle.Engines.Find(e => e.Id == id) ?? library.Engine(id).Design;
        var standard = library.Engine(engine.Base).Design;

        if (Heading(Margin, 96, engine.Name) is { } name) {

            Redesign(e => e with { Name = name });

        }

        _inside = true;
        BeginItems();
        DrawNozzle(engine, standard);

        var mixtures = library.Mixtures;
        var mixture = library.Mixture(engine.Mixture);
        var cycles = library.Cycles.FindAll(c => c.Runs(engine.Mixture));
        var cycle = library.Cycle(engine.Cycle);

        if (Tabs(PageX, 190, [.. mixtures.Select(m => m.Name)], mixtures.IndexOf(mixture)) is { } fuel) {

            var next = mixtures[fuel];

            // Not every way of driving the pumps suits every fuel.
            Redesign(e => Within(e with { Mixture = next.Id, MixtureRatio = next.Ratio, Cycle = library.Cycle(e.Cycle).Runs(next.Id) ? e.Cycle : library.Cycles.First(c => c.Runs(next.Id)).Id }, library));

        }

        if (Split(PageX, 222, 320, mixture.Oxidizer, mixture.Fuel, engine.MixtureRatio, new Limits(mixture.LeastRatio, mixture.MostRatio, 0.05)) is { } ratio) {

            Redesign(e => e with { MixtureRatio = ratio });

        }

        if (Tabs(PageX, 330, [.. cycles.Select(c => c.Name)], cycles.IndexOf(cycle)) is { } pumps) {

            Redesign(e => Within(e with { Cycle = cycles[pumps].Id }, library));

        }

        if (Dial(PageX + DialRadius, 430, "Chamber pressure", engine.ChamberPressure / 1e5, new Limits(20, cycle.MaxPressure / 1e5, 1), "bar") is { } pressure) {

            Redesign(e => e with { ChamberPressure = pressure * 1e5 });

        }

        if (Dial(PageX + DialRadius + 150, 430, "Minimum throttle", engine.MinThrottle * 100, new Limits(10, 100, 5), "%") is { } throttle) {

            Redesign(e => e with { MinThrottle = throttle / 100 });

        }

        if (Dial(PageX + DialRadius + 300, 430, "Gimbal angle", engine.GimbalDeg, new Limits(0, 20, 0.5), "deg", "0.#", zero: "Fixed") is { } swivel) {

            Redesign(e => e with { GimbalDeg = swivel });

        }

        DrawEngineFigures(engine);
        DrawProblems();

        if (_typing is not null) {

            PromptName();

            return;

        }

        var reset = -1;

        if (engine.Id != engine.Base) {

            reset = _prompts;
            Prompt("Bksp", $"Reset to {Named(standard.Name)}");

        }

        var rename = _prompts;

        Prompt("R", "Rename");
        Prompt("Esc", "Back");
        PlacePrompts(PromptLine);

        if (reset >= 0 && Answered(reset, GlfwKey.Backspace, PromptLine)) {

            Redesign(_ => standard);

        } else if (Answered(rename, GlfwKey.R, PromptLine)) {

            _typing = engine.Name;

        } else if (Answered(rename + 1, GlfwKey.Escape, PromptLine)) {

            Turn(HangarPage.Vehicle);

        }

    }

    // No harder than its pumps can manage.
    private static EngineDesign Within(EngineDesign engine, DesignLibrary library) => engine with { ChamberPressure = Math.Min(engine.ChamberPressure, library.Cycle(engine.Cycle).MaxPressure) };

    // Changes the engine for this stage: a library engine becomes one of the vehicle's own, and one changed back is the library's again.
    private void Redesign(Func<EngineDesign, EngineDesign> change) {

        var library = Shed.Library;

        Remake(v => {

            var choice = StageOf(v, _engineStage).Engines[_engineKind];
            var place = v.Engines.FindIndex(e => e.Id == choice.Engine);
            var now = place >= 0 ? v.Engines[place] : library.Engine(choice.Engine).Design;
            var next = change(now);
            var standard = library.Engine(now.Base).Design;

            if (next.Same(standard) && next.Name is var called && (called == standard.Name || called == now.Name && place >= 0)) {

                if (place >= 0) {

                    v.Engines.RemoveAt(place);

                    foreach (var other in v.Stages.Append(v.Side?.Stage).OfType<StageDesign>().SelectMany(s => s.Engines).Where(e => e.Engine == now.Id)) {

                        other.Engine = standard.Id;

                    }

                }

                return;

            }

            if (place >= 0) {

                v.Engines[place] = next;

                return;

            }

            var n = 1;

            while (v.Engines.Exists(e => e.Id == $"{now.Id}-{n}")) {

                n++;

            }

            next = next with { Id = $"{now.Id}-{n}", Name = next.Name == now.Name ? $"{now.Name}*" : next.Name };
            v.Engines.Add(next);
            choice.Engine = next.Id;

        });

    }

    // Its chamber, throat and bell to scale, with the engine it was made from behind it.
    private void DrawNozzle(EngineDesign engine, EngineDesign standard) {

        var (now, before) = (EngineSolver.Solve(engine, Shed.Library), EngineSolver.Solve(standard, Shed.Library));
        var tall = Math.Max(now.Length, before.Length);
        var wide = Math.Max(now.ExitDiameter, before.ExitDiameter);
        var scale = Math.Min(NozzleHeight / tall, NozzleWidth / wide);

        if (engine.Id != engine.Base) {

            Nozzle(standard.Throat, before.ExitDiameter, before.Length, scale, UiColor.White.Fade(0.28), 1.1);

        }

        Nozzle(engine.Throat, now.ExitDiameter, now.Length, scale, UiColor.White, 1.6);

        var least = Math.Sqrt(LeastExpansion);
        var most = Math.Sqrt(MostExpansion);

        if (Width(NozzleX, NozzleY + engine.Throat * NeckShare * scale, engine.Throat * scale / 2, engine.Throat, new Limits(0.06, 0.6, 0.005), Measured(engine.Throat * 1000, "mm", "N0", 3), beside: 96) is { } throat) {

            Redesign(e => e with { Throat = throat });

        }

        if (Width(NozzleX, NozzleY + now.Length * scale + 22, now.ExitDiameter * scale / 2, now.ExitDiameter, new Limits(engine.Throat * least, engine.Throat * most, 0.01), Measured(now.ExitDiameter, "m", "N2", 4)) is { } exit) {

            Redesign(e => e with { Expansion = Math.Clamp(exit * exit / (e.Throat * e.Throat), LeastExpansion, MostExpansion) });

        }

    }

    private void Nozzle(double throat, double exit, double length, double scale, UiColor color, double line) {

        const int Steps = 18;

        var neck = throat * NeckShare;
        var count = 0;

        void Add(double half, double down) => _points[count++] = new float2((float)half, (float)down);

        // The right wall from the injector down: a chamber twice as wide as the throat, then a bell that opens fast and straightens out.
        Add(throat * 0.95, 0);
        Add(throat * 0.95, neck * 0.55);
        Add(throat * 0.5, neck);

        for (var i = 1; i <= Steps; i++) {

            var along = Math.Pow(i / (double)Steps, 1.7);

            Add(throat / 2 + (exit - throat) / 2 * Math.Pow(along, 0.62), neck + (length - neck) * along);

        }

        // Mirrored for the left one.
        for (var i = 0; i < count; i++) {

            var point = _points[count - 1 - i];

            _points[count + i] = new float2((float)(NozzleX - point.X * scale), (float)(NozzleY + point.Y * scale));

        }

        for (var i = 0; i < count; i++) {

            _points[i] = new float2((float)(NozzleX + _points[i].X * scale), (float)(NozzleY + _points[i].Y * scale));

        }

        _ui.Polyline(_points.AsSpan(0, count * 2), line, color, closed: true);

    }

    // What it gives, as it will fly.
    private void DrawEngineFigures(EngineDesign design) {

        var engine = EngineSolver.Build(design, Shed.Library);
        var runs = EngineSolver.Solve(design, Shed.Library).SeaLevel;

        Span<char> text = stackalloc char[24];

        var y = PromptLine - 192;

        Figure(y, runs ? Write(text, engine.ThrustSeaLevel / 1000, 0) : "−", runs ? "kN at sea level" : "nozzle too wide for sea level", !runs && _engineStage <= 0);
        Figure(y + 37, Write(text, engine.ThrustVacuum / 1000, 0), "kN in vacuum");

        if (runs) {

            text.TryWrite(CultureInfo.InvariantCulture, $"{engine.IspSeaLevel:N0} / {engine.IspVacuum:N0}", out var length);
            Figure(y + 74, text[..length], "s specific impulse");

        } else {

            Figure(y + 74, Write(text, engine.IspVacuum, 0), "s specific impulse");

        }

        Figure(y + 111, Write(text, engine.Mass, 0), "kg");
        Figure(y + 148, Write(text, engine.ThrustVacuum / engine.Mass / 9.80665, 0), "thrust-to-weight ratio");

    }

}
