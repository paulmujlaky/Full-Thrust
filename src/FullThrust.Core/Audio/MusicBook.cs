using System.Text.Json;

namespace FullThrust.Core.Audio;

public sealed class TrackData {

    // Name of its file, without what comes after the dot.
    public string File { get; set; } = "";

    public double Bpm { get; set; } = 120;

    // Seconds at which it can be come in at, those at which what it has built up to breaks, and that at which it is over.
    public double[] Starts { get; set; } = [0];

    public double[] Rises { get; set; } = [];

    public double End { get; set; } = double.MaxValue;

}

// What is played at one kind of moment. Pairs are the least and the most of something drawn by lot, in seconds.
public sealed class MomentData {

    public string[] Tracks { get; set; } = [];

    // Silence before the first piece, and between two.
    public double[] Delay { get; set; } = [0, 0];

    public double[] Gap { get; set; } = [20, 40];

    public double FadeIn { get; set; } = 2;

    // How long what played before this moment may go on, and how long it then takes to go.
    public double[] Linger { get; set; } = [0, 0];

    public double Cut { get; set; } = 4;

    // Over how many seconds the music dies away towards the end of the moment, if that is known ahead.
    public double Hush { get; set; }

    // Decibels under full, and those that engines at their loudest take off as well.
    public double Level { get; set; }

    public double Duck { get; set; }

    // Timed so that a rise falls on what the moment leads up to, after so many seconds of build-up.
    public bool Aimed { get; set; }

    public double[] Within { get; set; } = [0, 1000];

    // Seconds ahead of a rise at which it comes in, or none for the start of a piece.
    public double Lead { get; set; }

}

// Which music goes with what, from data/audio/music.json.
public sealed class MusicBook {

    private static readonly JsonSerializerOptions Options = new() {

        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,

    };

    public List<TrackData> Tracks { get; set; } = [];

    public Dictionary<string, MomentData> Moments { get; set; } = [];

    public static MusicBook LoadFile(string path) => Parse(File.ReadAllText(path));

    public static MusicBook Parse(string json) {

        var book = JsonSerializer.Deserialize<MusicBook>(json, Options) ?? new MusicBook();

        foreach (var (name, moment) in book.Moments) {

            foreach (var track in moment.Tracks) {

                if (book.Find(track) is null) {

                    throw new InvalidDataException($"Music for '{name}' names a track '{track}' that is not listed.");

                }

            }

        }

        return book;

    }

    public TrackData? Find(string file) => Tracks.Find(t => t.File == file);

    // Leaves out pieces that are not there to be played.
    public void Keep(Predicate<string> there) {

        Tracks.RemoveAll(t => !there(t.File));

        foreach (var moment in Moments.Values) {

            moment.Tracks = [.. moment.Tracks.Where(t => there(t))];

        }

    }

}
