using System.Text.Json;

namespace FullThrust.Core.Audio;

// Which passages of the soundtrack were heard, and how much music ago, so that others get their turn.
public sealed class MusicMemory {

    // Seconds of a piece remembered as one.
    private const double Passage = 15;

    // Seconds of music after which something heard is as good as new.
    private const double Forgotten = 3600;

    // Seconds of music heard in all, and what that was when each passage was last heard.
    public double Clock { get; set; }

    public Dictionary<string, Dictionary<int, double>> Heard { get; set; } = [];

    public static MusicMemory LoadFile(string path) {

        try {

            return JsonSerializer.Deserialize<MusicMemory>(File.ReadAllText(path)) ?? new MusicMemory();

        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) {

            return new MusicMemory();

        }

    }

    public void SaveFile(string path) {

        try {

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this));

        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {

            // Playing on matters more than remembering this.

        }

    }

    public void Note(string track, double at, double seconds) {

        if (!Heard.TryGetValue(track, out var passages)) {

            Heard[track] = passages = [];

        }

        Clock += seconds;
        passages[(int)(at / Passage)] = Clock;

    }

    // From 0 for what was heard just now to 1 for what is new. The passage counts for more than the piece it is from.
    public double Freshness(string track, double from, double to) {

        if (!Heard.TryGetValue(track, out var passages)) {

            return 1;

        }

        var (piece, passage) = (1.0, 1.0);

        foreach (var (index, heard) in passages) {

            var age = Math.Clamp((Clock - heard) / Forgotten, 0, 1);

            // Never nothing, so that a piece with no other to follow it still goes on to another passage.
            piece = Math.Clamp(age, 1e-6, piece);

            if (index >= (int)(from / Passage) && index <= (int)(to / Passage)) {

                passage = Math.Min(passage, age);

            }

        }

        return piece * passage * passage;

    }

}
