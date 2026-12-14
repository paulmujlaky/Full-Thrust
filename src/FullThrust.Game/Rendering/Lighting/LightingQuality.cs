namespace FullThrust.Game.Rendering.Lighting;

public enum LightingQuality {

    Low,
    Medium,
    High,

}

// The costlier lighting features by quality: screen-space reflections, contact-hardening and contact shadows, how often shadow cascades are redrawn, and lamp beams in the air.
public static class LightingPresets {

    public static LightingQuality Parse(string? value) {

        return Enum.TryParse<LightingQuality>(value, true, out var quality) ? quality : LightingQuality.High;

    }

    public static void Apply(LightingQuality quality, ShadowMaps shadows, LocalIllumination local, LightScattering? scattering) {

        local.ScreenReflections = quality >= LightingQuality.Medium;
        local.ReflectionSteps = quality == LightingQuality.High ? 48 : 28;
        local.ReflectionMaxRoughness = quality == LightingQuality.High ? 0.4f : 0.3f;

        shadows.SoftShadows = quality >= LightingQuality.Medium;

        // Below high the second cascade is kept between redraws too, as the farther ones always are.
        shadows.FirstCachedCascade = quality == LightingQuality.High ? 2 : 1;
        shadows.ContactShadowSteps = quality switch {

            LightingQuality.High => 10,
            LightingQuality.Medium => 6,
            _ => 0,

        };

        if (scattering is not null) {

            scattering.Steps = quality == LightingQuality.High ? 24 : 12;
            scattering.Enabled = quality >= LightingQuality.Medium;

        }

    }

}
