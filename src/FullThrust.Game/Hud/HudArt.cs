using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// Outlines of one stage: from the front, with finer lines for where there is room, what of it is light, what faces the eye in the larger drawings, and the nozzle that hangs into the stage under it; and from the side with its belly to the right.
public sealed record StageArt(UiPath Front, UiPath? Details, UiPath? Body, UiPath? Facing, UiPath? Nozzle, UiPath? Side, UiPath? SideParts) {

    // Wings of solar cells, for what is drawn too small for lines and so is filled; and how it looks from its nose, docked by its side.
    public UiPath? Panels { get; init; }
    public UiPath? End { get; init; }

    // Metres it reaches to either side, and under its foot with its legs and nozzle.
    public double Half { get; } = Front.Contours.SelectMany(c => c.Points).Max(p => Math.Abs(p.X));
    public double Under { get; } = Math.Max(Front.Contours.Concat(Nozzle?.Contours ?? []).SelectMany(c => c.Points).Max(p => p.Y), 0);

    // Metres from its middle to its hull so high over its foot, without fins and legs where those are told apart; more than any tank where there is no hull.
    public double Wide(double height) => Body is { } body && Across(body, height) is >= 0 and var inner ? inner : Across(Front, height) is >= 0 and var outer ? outer : double.MaxValue;

    private static double Across(UiPath path, double height) {

        var outline = path.Contours[0].Points;
        var y = (float)-height;
        var wide = -1.0;

        for (int i = 0, j = outline.Length - 1; i < outline.Length; j = i++) {

            var (a, b) = (outline[i], outline[j]);

            if (a.Y > y != b.Y > y) {

                wide = Math.Max(wide, Math.Abs(a.X + (b.X - a.X) * (y - a.Y) / (b.Y - a.Y)));

            }

        }

        return wide;

    }

}

// The launch tower and mount from the south, and one of its arms from above.
public sealed record PadArt(UiPath Tower, UiPath Bracing, UiPath Arms, UiPath Mount, UiPath Arm, double HingeX, double HingeY, double CloseDeg, double Back);

// The display's drawings, read from data/hud and made as wide and as long as the stage. One without any gets a plain outline from its dimensions.
public sealed class HudArt {

    private sealed class StageFile {

        // What it was drawn for, and the heights between which it only grows longer.
        public double Length { get; set; }
        public double Diameter { get; set; }
        public double[] Straight { get; set; } = [];

        public string[] Front { get; set; } = [];
        public string[]? Details { get; set; }
        public string[]? Body { get; set; }
        public string[]? Nozzle { get; set; }
        public string[]? Side { get; set; }
        public string[]? SideParts { get; set; }
        public string[]? Panels { get; set; }
        public string[]? End { get; set; }

        // Shapes for what a stage may go without, by the option's name.
        public Dictionary<string, string[]> Options { get; set; } = [];
        public Dictionary<string, string[]> Facing { get; set; } = [];

    }

    private sealed class PadFile {

        public string Tower { get; set; } = "";
        public string Bracing { get; set; } = "";
        public string Arms { get; set; } = "";
        public string Mount { get; set; } = "";

        public string Arm { get; set; } = "";
        public double[] Hinge { get; set; } = [0, 0];
        public double CloseDeg { get; set; }
        public double Back { get; set; }

    }

    private static readonly JsonSerializerOptions Options = new() {

        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,

    };

    private readonly string _directory;
    private readonly ConditionalWeakTable<VehicleDefinition, StageArt[]> _vehicles = [];
    private readonly Dictionary<string, StageFile?> _stages = [];
    private readonly Dictionary<string, PadArt?> _pads = [];
    private readonly Dictionary<(string Name, double Length, double Diameter), StageArt?> _fairings = [];

    public HudArt(string directory) {

        _directory = directory;

    }

    public StageArt[] For(VehicleDefinition vehicle) => _vehicles.GetValue(vehicle, v => [.. v.Stages.Select(Draw)]);

    // A closed fairing of any size, or null where there is no drawing of one.
    public StageArt? Fairing(string? name, double length, double diameter) {

        if (name is null) {

            return null;

        }

        if (!_fairings.TryGetValue((name, length, diameter), out var art)) {

            _fairings[(name, length, diameter)] = art = Read(name) is { } file ? Shape(file, length, diameter, [], []) : null;

        }

        return art;

    }

    public PadArt? Pad(string? name) {

        if (name is null) {

            return null;

        }

        if (!_pads.TryGetValue(name, out var art)) {

            var path = Path.Combine(_directory, name);
            var file = File.Exists(path) ? JsonSerializer.Deserialize<PadFile>(File.ReadAllText(path), Options) : null;

            art = file is null ? null : new PadArt(new UiPath(file.Tower), new UiPath(file.Bracing), new UiPath(file.Arms), new UiPath(file.Mount), new UiPath(file.Arm), file.Hinge[0], file.Hinge[1], file.CloseDeg, file.Back);
            _pads[name] = art;

        }

        return art;

    }

    private StageArt Draw(StageDefinition stage) {

        if (stage.Data.Outline is not { } name) {

            return Plain(stage);

        }

        if (Read(name) is not { } file) {

            return Plain(stage);

        }

        string[] Fitted(Dictionary<string, string[]> shapes) => [.. shapes.Where(o => stage.Data.Parts.Exists(p => p.Option == o.Key)).SelectMany(o => o.Value)];

        return Shape(file, stage.Data.Length, stage.Data.Diameter, Fitted(file.Options), Fitted(file.Facing));

    }

    private StageFile? Read(string name) {

        if (!_stages.TryGetValue(name, out var file)) {

            var path = Path.Combine(_directory, name);

            _stages[name] = file = File.Exists(path) ? JsonSerializer.Deserialize<StageFile>(File.ReadAllText(path), Options) : null;

        }

        return file;

    }

    private static StageArt Shape(StageFile file, double length, double diameter, string[] options, string[] facing) {

        var wide = diameter / file.Diameter;
        var (foot, shoulder) = (file.Straight[0], file.Straight[1]);
        var barrel = (length - (file.Length - shoulder + foot) * wide) / (shoulder - foot);

        // Too short for the ends to keep their shape.
        var even = barrel < 0.05 ? length / file.Length : 0;

        float2 Move(float2 point) {

            var height = -point.Y;
            var to = height <= 0 ? height * wide : even > 0 ? height * even : height <= foot ? height * wide : height <= shoulder ? foot * wide + (height - foot) * barrel : length - (file.Length - height) * wide;

            return new float2((float)(point.X * wide), (float)-to);

        }

        UiPath? Draw(string[]? shapes) => shapes is null ? null : new UiPath(shapes).Moved(Move);

        return new StageArt(Draw([.. file.Front, .. options])!, Draw(file.Details), Draw(file.Body), facing.Length > 0 ? Draw(facing) : null, Draw(file.Nozzle), Draw(file.Side), Draw(file.SideParts)) { Panels = Draw(file.Panels), End = file.End is null ? null : new UiPath(file.End) };

    }

    private static StageArt Plain(StageDefinition stage) {

        var r = stage.Radius.ToString(CultureInfo.InvariantCulture);
        var shoulder = (stage.Data.Length - stage.Data.NoseLength).ToString(CultureInfo.InvariantCulture);
        var top = stage.Data.Length.ToString(CultureInfo.InvariantCulture);
        var nose = stage.Data.NoseLength > 0 ? $"L-{r} -{shoulder}C-{r} -{top} 0 -{top} 0 -{top}C0 -{top} {r} -{top} {r} -{shoulder}" : $"L-{r} -{top}L{r} -{top}";
        var path = new UiPath($"M-{r} 0{nose}L{r} 0Z");

        return new StageArt(path, null, path, null, null, path, null);

    }

}
