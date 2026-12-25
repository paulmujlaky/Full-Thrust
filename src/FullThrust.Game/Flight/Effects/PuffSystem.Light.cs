using Brutal.Numerics;

namespace FullThrust.Game.Flight.Effects;

// How much sun and sky reaches each puff through the others: they are laid, nearest the light first, on a grid square to it that adds up what they block.
public sealed partial class PuffSystem {

    private const int LightCells = 128;
    private const float LightCell = 8;

    // Light is scattered on through a cloud many times over, so its depths dim far more slowly than a single ray would and never go black.
    private const float SunDensity = 0.20f;
    private const float SunFloor = 0.50f;
    private const float SkyDensity = 0.13f;
    private const float SkyFloor = 0.68f;

    // Seconds over which a puff's light follows what drifts in front of it.
    private const double LightEase = 0.35;

    private readonly float3[] _places = new float3[Capacity];
    private readonly float[] _lightKeys = new float[Capacity];
    private readonly int[] _lightOrder = new int[Capacity];
    private readonly float[] _blocked = new float[LightCells * LightCells];

    // Towards whichever of the sun and moon lights the scene, in world axes.
    public float3 KeyDirection { get; set; } = float3.UnitY;

    private void LightPuffs(double deltaTime, float3 up) {

        var count = 0;
        var center = float3.Zero;

        for (var i = 0; i < _count; i++) {

            if (_puffs[i].Vessel is null) {

                _lightOrder[count++] = i;
                center += _places[i];

            }

        }

        if (count == 0) {

            return;

        }

        center /= count;

        var ease = (float)(1 - Math.Exp(-deltaTime / LightEase));

        CastThrough(KeyDirection, center, count);

        for (var n = 0; n < count; n++) {

            ref var puff = ref _puffs[_lightOrder[n]];
            var seen = SunFloor + (1 - SunFloor) * MathF.Exp(-_lightKeys[n] * SunDensity);

            puff.Sun = puff.Sun > 0 ? puff.Sun + (seen - puff.Sun) * ease : seen;

        }

        CastThrough(up, center, count);

        for (var n = 0; n < count; n++) {

            ref var puff = ref _puffs[_lightOrder[n]];
            var seen = SkyFloor + (1 - SkyFloor) * MathF.Exp(-_lightKeys[n] * SkyDensity);

            puff.Sky = puff.Sky > 0 ? puff.Sky + (seen - puff.Sky) * ease : seen;

        }

    }

    // Leaves in _lightKeys, by place in _lightOrder, how much lies between each puff and a far light.
    private void CastThrough(float3 toLight, float3 center, int count) {

        for (var n = 0; n < count; n++) {

            _lightKeys[n] = -float3.Dot(_places[_lightOrder[n]] - center, toLight);

        }

        Array.Sort(_lightKeys, _lightOrder, 0, count);
        Array.Clear(_blocked);

        var side = float3.Normalize(float3.Cross(MathF.Abs(toLight.Y) < 0.9f ? float3.UnitY : float3.UnitX, toLight));
        var rise = float3.Cross(toLight, side);

        for (var n = 0; n < count; n++) {

            ref readonly var puff = ref _puffs[_lightOrder[n]];
            var offset = _places[_lightOrder[n]] - center;
            var x = float3.Dot(offset, side) / LightCell + LightCells * 0.5f;
            var y = float3.Dot(offset, rise) / LightCell + LightCells * 0.5f;

            _lightKeys[n] = 0;

            if (!(x > 1 && y > 1 && x < LightCells - 2 && y < LightCells - 2)) {

                continue;

            }

            _lightKeys[n] = Blocked(x, y);

            // One smaller than a cell is spread over a whole one.
            var reach = Math.Max(puff.Radius / LightCell, 1);
            var share = puff.Radius / LightCell / reach;
            var amount = puff.Opacity * Fade(puff) * share * share;

            for (var cy = Math.Max((int)(y - reach) + 1, 0); cy <= Math.Min((int)(y + reach), LightCells - 1); cy++) {

                for (var cx = Math.Max((int)(x - reach) + 1, 0); cx <= Math.Min((int)(x + reach), LightCells - 1); cx++) {

                    var away = ((cx - x) * (cx - x) + (cy - y) * (cy - y)) / (reach * reach);

                    _blocked[cy * LightCells + cx] += amount * Math.Max(1 - away, 0);

                }

            }

        }

    }

    private float Blocked(float x, float y) {

        var cx = (int)x;
        var cy = (int)y;
        var at = cy * LightCells + cx;

        return float.Lerp(float.Lerp(_blocked[at], _blocked[at + 1], x - cx), float.Lerp(_blocked[at + LightCells], _blocked[at + LightCells + 1], x - cx), y - cy);

    }

}
