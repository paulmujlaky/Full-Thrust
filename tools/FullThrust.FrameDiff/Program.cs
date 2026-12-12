using Brutal.StbApi;

// Measures capture sequences (README, Captures), in 8-bit display levels of luma:
//   flicker <dir>              how much each pixel varies over a still camera's frames
//   compare <moving> <settled> how far each frame of a moving run is from the settled frame of the same pose
//   wobble <dir>               how far each frame is from the mean of its two neighbours: smooth motion leaves little, crawling and flicker a lot
//   steps <dir>                how much each frame differs from the one before, and its mean level: a jump in a smooth sweep is a pop
// --rect x0,y0,x1,y1 limits either to a part of the frame, in fractions of it; --map <png> writes the per-pixel result, 16 times brighter.
var commands = new List<string>();
double[] rect = [0, 0, 1, 1];
string? map = null;

for (var i = 0; i < args.Length; i++) {

    switch (args[i]) {

        case "--rect":
            rect = args[++i].Split(',').Select(double.Parse).ToArray();
            break;

        case "--map":
            map = args[++i];
            break;

        default:
            commands.Add(args[i]);
            break;

    }

}

switch (commands) {

    case ["flicker", var directory]:
        Flicker(Load(directory));
        break;

    case ["compare", var moving, var settled]:
        Compare(Load(moving), Load(settled));
        break;

    case ["wobble", var directory]:
        Wobble(Load(directory));
        break;

    case ["steps", var directory]:
        Steps(Load(directory));
        break;

    default:
        Console.WriteLine("Usage: flicker <dir> | compare <moving dir> <settled dir> | wobble <dir> | steps <dir> [--rect x0,y0,x1,y1] [--map <png>]");
        break;

}

List<Frame> Load(string directory) {

    var frames = new List<Frame>();

    foreach (var path in Directory.GetFiles(directory, "view-*.png").Order()) {

        using var image = Stb.Load(path, 3);

        var pixels = image.AsSpan();
        var x0 = (int)(rect[0] * image.Width);
        var y0 = (int)(rect[1] * image.Height);
        var width = (int)(rect[2] * image.Width) - x0;
        var height = (int)(rect[3] * image.Height) - y0;
        var luma = new float[width * height];

        for (var y = 0; y < height; y++) {

            for (var x = 0; x < width; x++) {

                var p = ((y0 + y) * image.Width + x0 + x) * 3;

                luma[y * width + x] = 0.2126f * pixels[p] + 0.7152f * pixels[p + 1] + 0.0722f * pixels[p + 2];

            }

        }

        frames.Add(new Frame(Path.GetFileName(path), width, height, luma));

    }

    if (frames.Count == 0) {

        throw new FileNotFoundException($"No view-*.png in {directory}.");

    }

    return frames;

}

// Standard deviation of each pixel over the frames, and the mean change between consecutive frames.
void Flicker(List<Frame> frames) {

    var count = frames[0].Luma.Length;
    var deviation = new float[count];
    var step = 0.0;

    for (var p = 0; p < count; p++) {

        var sum = 0.0;
        var squares = 0.0;

        for (var f = 0; f < frames.Count; f++) {

            var v = frames[f].Luma[p];

            sum += v;
            squares += v * v;
            step += f > 0 ? Math.Abs(v - frames[f - 1].Luma[p]) : 0;

        }

        var mean = sum / frames.Count;

        deviation[p] = (float)Math.Sqrt(Math.Max(squares / frames.Count - mean * mean, 0));

    }

    Console.WriteLine($"{frames.Count} frames: deviation {Describe(deviation)}, frame-to-frame change {step / (count * Math.Max(frames.Count - 1, 1)):F3}");
    Write(deviation, frames[0]);

}

// Absolute difference of each pair of frames with the same name.
void Compare(List<Frame> moving, List<Frame> settled) {

    var worst = new float[moving[0].Luma.Length];
    var total = 0.0;
    var pairs = 0;

    foreach (var frame in moving) {

        if (settled.Find(f => f.Name == frame.Name) is not { } reference) {

            continue;

        }

        var difference = new float[worst.Length];

        for (var p = 0; p < worst.Length; p++) {

            difference[p] = Math.Abs(frame.Luma[p] - reference.Luma[p]);
            worst[p] = Math.Max(worst[p], difference[p]);

        }

        total += difference.Average();
        pairs++;

        Console.WriteLine($"{frame.Name}: {Describe(difference)}");

    }

    Console.WriteLine($"{pairs} pairs: mean error {total / Math.Max(pairs, 1):F3}, worst per pixel {Describe(worst)}");
    Write(worst, moving[0]);

}

void Wobble(List<Frame> frames) {

    var worst = new float[frames[0].Luma.Length];
    var total = 0.0;

    for (var f = 1; f < frames.Count - 1; f++) {

        for (var p = 0; p < worst.Length; p++) {

            var difference = Math.Abs(frames[f].Luma[p] - 0.5f * (frames[f - 1].Luma[p] + frames[f + 1].Luma[p]));

            worst[p] = Math.Max(worst[p], difference);
            total += difference;

        }

    }

    Console.WriteLine($"{frames.Count} frames: mean wobble {total / (worst.Length * Math.Max(frames.Count - 2, 1)):F3}, worst per pixel {Describe(worst)}");
    Write(worst, frames[0]);

}

void Steps(List<Frame> frames) {

    var steps = new List<double>();

    for (var f = 1; f < frames.Count; f++) {

        var difference = frames[f].Luma.Zip(frames[f - 1].Luma, (a, b) => Math.Abs(a - b)).ToArray();

        steps.Add(difference.Average());
        Console.WriteLine($"{frames[f].Name}: level {frames[f].Luma.Average():F2}, step {Describe(difference)}");

    }

    var sorted = steps.Order().ToArray();

    Console.WriteLine($"{steps.Count} steps: median {sorted[sorted.Length / 2]:F3}, largest {sorted[^1]:F3} ({sorted[^1] / Math.Max(sorted[sorted.Length / 2], 1e-6):F1} times the median)");

}

string Describe(float[] values) {

    var sorted = (float[])values.Clone();

    Array.Sort(sorted);

    return $"mean {values.Average():F3}, p90 {sorted[(int)(0.9 * (sorted.Length - 1))]:F2}, p99 {sorted[(int)(0.99 * (sorted.Length - 1))]:F2}, max {sorted[^1]:F1}, over 2 levels {100.0 * values.Count(v => v > 2) / values.Length:F2} %";

}

void Write(float[] values, Frame shape) {

    if (map is not null) {

        Stb.WritePng(map, shape.Width, shape.Height, 1, values.Select(v => (byte)Math.Clamp(v * 16, 0, 255)).ToArray());

    }

}

record Frame(string Name, int Width, int Height, float[] Luma);
