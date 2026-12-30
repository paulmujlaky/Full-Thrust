namespace FullThrust.Game.Scatter;

// Lends the sharp atlas's few layers to whichever plants fill most of the view.
public sealed class ImpostorPool {

    // Frames a plant keeps its layer unseen while nothing else needs it.
    private const int Linger = 180;

    // How much more of the view another plant has to fill to take the layer of one still seen: less, and two would trade it back and forth.
    private const float Margin = 2.5f;

    private readonly int[] _layers;
    private readonly int[] _holders;
    private readonly long[] _seen;
    private readonly float[] _fill;

    public ImpostorPool(int prototypes, int layers) {

        _layers = new int[prototypes];
        _holders = new int[layers];
        _seen = new long[prototypes];
        _fill = new float[prototypes];

        Array.Fill(_layers, -1);
        Array.Fill(_holders, -1);

    }

    // The layer each prototype holds, or -1.
    public ReadOnlySpan<int> Layers => _layers;

    // How much of the view a plant's impostors fill, in any unit.
    public void See(int prototype, float fill, long frame) {

        _fill[prototype] = fill;
        _seen[prototype] = fill > 0 ? frame : _seen[prototype];

    }

    // The next plant to give a layer, which it holds from now on.
    public bool TryLend(long frame, out int prototype, out int layer) {

        prototype = -1;
        layer = -1;

        for (var p = 0; p < _layers.Length; p++) {

            if (_layers[p] < 0 && _fill[p] > 0 && (prototype < 0 || _fill[p] > _fill[prototype])) {

                prototype = p;

            }

        }

        if (prototype < 0) {

            return false;

        }

        var least = float.MaxValue;

        for (var l = 0; l < _holders.Length; l++) {

            var holder = _holders[l];
            var worth = holder < 0 ? -2 : _fill[holder] <= 0 && frame - _seen[holder] > Linger ? -1 : MathF.Max(_fill[holder], 0) * Margin;

            // One just out of view may be back in a moment.
            if (holder >= 0 && worth == 0) {

                continue;

            }

            if (worth < least) {

                (least, layer) = (worth, l);

            }

        }

        if (layer < 0 || least > _fill[prototype]) {

            return false;

        }

        if (_holders[layer] >= 0) {

            _layers[_holders[layer]] = -1;

        }

        _holders[layer] = prototype;
        _layers[prototype] = layer;

        return true;

    }

}
