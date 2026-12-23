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

        clouds.SunSteps = quality == CloudQuality.High ? 5 : 3;

    }

    // Texels sharing one march a frame: low's quarter of the cost leaves cloud edges moving with the wind jagged and soft, while medium's checkerboard always has four fresh texels round a missing one.
    public static int Interleave(CloudQuality quality) => quality switch {

        CloudQuality.High => 1,
        CloudQuality.Medium => 2,
        _ => 4,

    };

    // Rays a full march may cast: past this, large screens march at a third or a quarter of their resolution instead of half, so the cost stops growing with the pixels.
    public static int MarchRays(CloudQuality quality) => quality switch {

        CloudQuality.High => 600_000,
        CloudQuality.Medium => 120_000,
        _ => 260_000,

    };

    // Points across each grid of cloud columns the march reads its wide fields from: 75 m apart in the finest at medium.
    public static int ColumnSize(CloudQuality quality) => quality switch {

        CloudQuality.High => 640,
        CloudQuality.Medium => 512,
        _ => 320,

    };

    // Texels across the cloud shadow map, in whole strips of CloudShadowMap: 125 m apart at medium.
    public static int ShadowSize(CloudQuality quality) {

        return quality switch {

            CloudQuality.High => 768,
            CloudQuality.Medium => 512,
            _ => 384,

        };

    }

}
