using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Flight;

namespace FullThrust.Game.Flight.Effects;

// Mirrors SteamCell in Shaders/steam_common.glsl: all but the density are sums weighted by it.
[StructLayout(LayoutKind.Sequential)]
public struct SteamCell {

    public float Density;
    public float Heat;
    public float Sun;
    public float Sky;

    // Metres a second in the pad's axes.
    public float3 Flow;
    public float Fire;

}

// The puffs near a launch pad laid into cells fixed to it, to be marched as one body of steam; farther out they are drawn as they are.
public sealed class SteamGrid {

    // Mirrored by SteamCells and SteamCell in Shaders/steam_common.glsl.
    public const int CellsX = 32;
    public const int CellsY = 24;
    public const int CellsZ = 72;
    public const int Count = CellsX * CellsY * CellsZ;

    public const float CellSize = 4;

    // Metres inside the grid's faces over which a puff goes over from one to the other.
    public const float Handover = 18;

    // Least metres across of what a cell can hold without beating against its neighbours.
    private const float Smallest = 1.35f * CellSize;

    public static readonly float3 Corner = new(-0.5f * CellsX * CellSize, -2, -0.5f * CellsZ * CellSize);
    public static readonly float3 Size = new float3(CellsX, CellsY, CellsZ) * CellSize;

    private readonly SteamCell[] _cells = new SteamCell[Count];

    private bool _dirty;

    public ReadOnlySpan<SteamCell> Cells => _cells;

    public LaunchPad? Pad { get; private set; }

    public bool Active { get; private set; }

    public void Begin(LaunchPad? pad) {

        if (_dirty) {

            Array.Clear(_cells);
            _dirty = false;

        }

        Pad = pad;
        Active = false;

    }

    // How far a puff belongs to the grid, 0 to 1. Places are the pad's.
    public static float Share(float3 place, float radius) {

        var low = place - Corner;
        var high = Corner + Size - place;
        var gap = Math.Min(Math.Min(Math.Min(low.X, high.X), Math.Min(low.Z, high.Z)), high.Y) - radius * 0.55f;

        return (float)AirPhysics.SmoothStep(0, Handover, gap);

    }

    public void Add(float3 place, float3 flow, float radius, float amount, float heat, float sun, float sky, float fire) {

        var reach = MathF.Max(radius, Smallest);
        var at = (place - Corner) / CellSize - new float3(0.5f, 0.5f, 0.5f);
        var span = reach / CellSize;
        var strength = amount * MathF.Min(radius / reach, 1);
        var value = Vector256.Create(1, heat, sun, sky, flow.X, flow.Y, flow.Z, fire) * strength;
        var cells = MemoryMarshal.Cast<SteamCell, Vector256<float>>(_cells.AsSpan());

        var y0 = Math.Max((int)MathF.Ceiling(at.Y - span), 0);
        var z0 = Math.Max((int)MathF.Ceiling(at.Z - span), 0);
        var y1 = Math.Min((int)(at.Y + span), CellsY - 1);
        var z1 = Math.Min((int)(at.Z + span), CellsZ - 1);
        var scale = 1 / (span * span);

        for (var z = z0; z <= z1; z++) {

            for (var y = y0; y <= y1; y++) {

                var row = (z * CellsY + y) * CellsX;
                var aside = (z - at.Z) * (z - at.Z) + (y - at.Y) * (y - at.Y);
                var half = MathF.Sqrt(MathF.Max(span * span - aside, 0));
                var x0 = Math.Max((int)MathF.Ceiling(at.X - half), 0);
                var x1 = Math.Min((int)MathF.Floor(at.X + half), CellsX - 1);

                for (var x = x0; x <= x1; x++) {

                    var weight = MathF.Max(1 - (aside + (x - at.X) * (x - at.X)) * scale, 0);

                    cells[row + x] += value * (weight * weight);

                }

            }

        }

        _dirty = true;
        Active = true;

    }

    // Whether the grid lies between the eye and a place at or past one of its faces.
    public static bool Hides(float3 eye, float3 place) {

        var low = Corner - place;
        var high = place - Corner - Size;
        var most = Math.Max(Math.Max(Math.Max(low.X, high.X), Math.Max(low.Z, high.Z)), high.Y);

        return most == low.X ? eye.X > Corner.X
            : most == high.X ? eye.X < Corner.X + Size.X
            : most == low.Z ? eye.Z > Corner.Z
            : most == high.Z ? eye.Z < Corner.Z + Size.Z
            : eye.Y < Corner.Y + Size.Y;

    }

    // Density at a place, by the nearest cell.
    public float DensityAt(float3 place) {

        var at = (place - Corner) / CellSize;

        if (!(at.X >= 0 && at.Y >= 0 && at.Z >= 0 && at.X < CellsX && at.Y < CellsY && at.Z < CellsZ)) {

            return 0;

        }

        return _cells[((int)at.Z * CellsY + (int)at.Y) * CellsX + (int)at.X].Density;

    }

}
