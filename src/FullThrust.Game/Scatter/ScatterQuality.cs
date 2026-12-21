namespace FullThrust.Game.Scatter;

public enum ScatterQuality {

    Low,
    Medium,
    High,

}

// Ground scatter's cost by quality: how far each mesh level reaches before the next coarser one, and how far grass and small plants cast shadows.
public static class ScatterPresets {

    public static ScatterQuality Parse(string? value) {

        return Enum.TryParse<ScatterQuality>(value, true, out var quality) ? quality : ScatterQuality.High;

    }

    public static void Apply(ScatterQuality quality, ScatterRenderer scatter) {

        scatter.LodScale = quality switch {

            ScatterQuality.High => 1.0f,
            ScatterQuality.Medium => 0.75f,
            _ => 0.5f,

        };

        scatter.SmallShadowDistance = quality == ScatterQuality.Low ? 12 : quality == ScatterQuality.Medium ? 20 : 30;

    }

}
