namespace FullThrust.Game.Rendering.Volumetrics;

public enum CloudQuality {

    Low,
    Medium,
    High,

}

// The cloud layer's cost by quality: lit samples along each view ray (which also sets its search budget), steps towards the sun from each, how many pixels are marched each frame, and the cloud shadow map's resolution.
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
        clouds.BudgetSunSteps = Math.Max(clouds.SunSteps - 2, 2);

    }

    // At low the march takes one pixel of each 2x2 block a frame and the resolve keeps the rest: a quarter of the cost, but cloud edges moving with the wind go jagged and soft.
    public static bool Interleaved(CloudQuality quality) => quality == CloudQuality.Low;

    // GPU milliseconds past which medium and high shed sun steps until the view gets cheaper: storm tops and anvils from inside cost several times a fair sky.
    public static double MarchBudgetMs(CloudQuality quality) => quality switch {

        CloudQuality.High => 4.0,
        CloudQuality.Medium => 2.4,
        _ => 0,

    };

    // Rays a full march may cast: past this, large screens march at a third or a quarter of their resolution instead of half, so the cost stops growing with the pixels.
    public static int MarchRays(CloudQuality quality) => quality switch {

        CloudQuality.High => 600_000,
        CloudQuality.Medium => 360_000,
        _ => 260_000,

    };

    public static int ShadowSize(CloudQuality quality) {

        return quality switch {

            CloudQuality.High => 512,
            CloudQuality.Medium => 384,
            _ => 256,

        };

    }

}
