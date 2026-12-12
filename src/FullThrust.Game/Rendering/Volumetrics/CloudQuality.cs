namespace FullThrust.Game.Rendering.Volumetrics;

public enum CloudQuality {

    Low,
    Medium,
    High,

}

// The cloud layer's cost by quality: lit samples along each view ray (which also sets its search budget), steps towards the sun from each, and the cloud shadow map's resolution.
public static class CloudPresets {

    public static CloudQuality Parse(string? value) {

        return Enum.TryParse<CloudQuality>(value, true, out var quality) ? quality : CloudQuality.High;

    }

    public static void Apply(CloudQuality quality, CloudSource clouds) {

        clouds.MarchSteps = quality switch {

            CloudQuality.High => 112,
            CloudQuality.Medium => 80,
            _ => 56,

        };

        clouds.SunSteps = quality == CloudQuality.Low ? 3 : quality == CloudQuality.Medium ? 4 : 5;

    }

    public static int ShadowSize(CloudQuality quality) {

        return quality switch {

            CloudQuality.High => 512,
            CloudQuality.Medium => 384,
            _ => 256,

        };

    }

}
