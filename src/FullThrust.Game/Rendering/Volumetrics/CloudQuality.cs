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

    // Texels sharing one march a frame: low's quarter of the cost leaves cloud edges moving with the wind jagged and soft, while medium's checkerboard always has four fresh texels round a missing one.
    public static int Interleave(CloudQuality quality) => quality switch {

        CloudQuality.High => 1,
        CloudQuality.Medium => 2,
        _ => 4,

    };

    // GPU milliseconds past which medium and high shed sun steps until the view gets cheaper: storm tops and anvils from inside cost several times a fair sky.
    public static double MarchBudgetMs(CloudQuality quality) => quality switch {

        CloudQuality.High => 4.0,
        CloudQuality.Medium => 2.4,
        _ => 0,

    };

    // Rays a full march may cast: past this, large screens march at a third or a quarter of their resolution instead of half, so the cost stops growing with the pixels.
    public static int MarchRays(CloudQuality quality) => quality switch {

        CloudQuality.High => 600_000,
        CloudQuality.Medium => 120_000,
        _ => 260_000,

    };

    // Points across the map of cloud columns the march reads its wide fields from.
    public static int ColumnSize(CloudQuality quality) => quality switch {

        CloudQuality.High => 1024,
        CloudQuality.Medium => 512,
        _ => 384,

    };

    public static int ShadowSize(CloudQuality quality) {

        return quality switch {

            CloudQuality.High => 512,
            CloudQuality.Medium => 384,
            _ => 256,

        };

    }

}
