using System.Text.Json;
using System.Text.Json.Serialization;
using Brutal.GlfwApi;
using FullThrust.Core.Flight;

namespace FullThrust.Game.Platform;

// What the player has chosen, kept between runs.
public sealed class GameSettings {

    private static readonly JsonSerializerOptions Format = new() {

        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },

    };

    public FailureRate Failures { get; set; } = FailureRate.Realistic;

    // Over the whole screen, without a frame.
    public bool FullScreen { get; set; }

    // In pixels; 0 for the usual window, or for all the screen has.
    public int Width { get; set; }

    public int Height { get; set; }

    // Share of the HUD's designed size.
    public double HudScale { get; set; } = 1;

    public double MouseSpeed { get; set; } = 1;

    // Shares of full loudness: of everything, and of each kind of sound in it.
    public double Volume { get; set; } = 0.8;

    public double MusicVolume { get; set; } = 0.8;

    public double EffectsVolume { get; set; } = 1;

    public double InterfaceVolume { get; set; } = 0.7;

    // What stood in the hangar last.
    public string Vehicle { get; set; } = "starship-v3";

    public string Mission { get; set; } = "";

    // Only the keys moved from where they start out.
    public Dictionary<GameAction, GlfwKey> Keys { get; set; } = [];

    // A scripted run leaves the player's file alone.
    [JsonIgnore]
    public bool Scripted { get; init; }

    // Where everything of the player's is kept.
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Full Thrust");

    private static string FilePath => Path.Combine(Folder, "settings.json");

    public static GameSettings Load() {

        try {

            return JsonSerializer.Deserialize<GameSettings>(File.ReadAllText(FilePath), Format) ?? new GameSettings();

        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) {

            return new GameSettings();

        }

    }

    public void Apply(ActionMap actions) {

        foreach (var (action, key) in Keys) {

            actions.Bind(action, key);

        }

    }

    public void Save(ActionMap actions) {

        if (Scripted) {

            return;

        }

        Keys.Clear();

        foreach (var action in Enum.GetValues<GameAction>()) {

            if (!actions.IsDefault(action)) {

                Keys[action] = actions.Key(action);

            }

        }

        try {

            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Format));

        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {

            // Playing on matters more than remembering this.

        }

    }

}
