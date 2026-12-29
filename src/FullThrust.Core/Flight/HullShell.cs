using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

// One piece a stage's hull tears into: a stretch of its length and of the way round it, from the stage's base and in radians.
public readonly record struct ShellCell(double Bottom, double Top, double From, double To, double Radius) {

    public bool Whole => To - From > 2 * Math.PI - 1e-6;

    public double Azimuth => Whole ? 0 : (From + To) / 2;

    public double3 Center => Whole ? new double3(0, (Bottom + Top) / 2, 0) : VehicleDefinition.OnRing(Radius * 0.92, Azimuth, (Bottom + Top) / 2);

    // Half its size away from the axis, up it and round it.
    public double3 Half {

        get {

            var half = Whole ? Math.PI : (To - From) / 2;
            var depth = Whole ? Radius : Radius * (1 - Math.Cos(Math.Min(half, Math.PI))) / 2;

            return new double3(Math.Max(depth, 0.15), (Top - Bottom) / 2, Radius * Math.Sin(Math.Min(half, Math.PI / 2)));

        }

    }

}

// How stages come apart, the same way every time so that the pieces drawn are the pieces that fly.
public static class HullShell {

    // As many as one word has bits for.
    public const int MostCells = 64;

    private const int MostRows = 12;

    // Cells of the lowest row, the engine skirt.
    public const int Skirt = 4;

    private static readonly int[] Around = [3, 1, 4, 2, 3, 5];

    public static ShellCell[] Cells(StageDefinition stage) {

        var length = stage.Data.Length;
        var rows = Math.Clamp((int)Math.Round(length / Math.Max(stage.Radius * 1.7, 2)), 2, MostRows);
        var cells = new List<ShellCell>();
        var bottom = 0.0;

        for (var row = 0; row < rows; row++) {

            // Rows are not all as high as one another.
            var top = row == rows - 1 ? length : length * (row + 1 + 0.5 * (Noise(row * 7 + 3) - 0.5)) / rows;
            var count = row == 0 ? Skirt : row == rows - 1 ? 2 : Around[(int)(Noise(row * 13 + rows) * Around.Length) % Around.Length];
            var turn = Noise(row * 31 + 5) * 2 * Math.PI;

            for (var i = 0; i < count; i++) {

                cells.Add(new ShellCell(bottom, top, turn + 2 * Math.PI * i / count, turn + 2 * Math.PI * (i + 1) / count, stage.Radius));

            }

            bottom = top;

        }

        return [.. cells.Take(MostCells)];

    }

    // 0 to 1, always the same for a number.
    public static double Noise(int n) {

        var x = (uint)n * 0x9E3779B9u ^ 0x5bd1e995u;

        x = (x ^ x >> 15) * 0x85ebca6bu;
        x = (x ^ x >> 13) * 0xc2b2ae35u;

        return ((x ^ x >> 16) & 0xffffff) / (double)0x1000000;

    }

}
