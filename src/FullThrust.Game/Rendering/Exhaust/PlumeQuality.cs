using FullThrust.Game.Flight.Exhaust;

namespace FullThrust.Game.Rendering.Exhaust;

public enum PlumeQuality {

    Low,
    Medium,
    High,

}

// Scales raymarch step counts cleanly with --quality.
public static class PlumePresets {

    public static PlumeQuality Parse(string? value) {

        return Enum.TryParse<PlumeQuality>(value, true, out var quality) ? quality : PlumeQuality.Medium;

    }

    public static void Apply(PlumeQuality quality, ExhaustSystem exhaust) {

        exhaust.EngineStepCount = quality switch {

            PlumeQuality.High => 20,
            PlumeQuality.Medium => 16,
            _ => 10,

        };

        exhaust.ClusterStepCount = quality switch {

            PlumeQuality.High => 48,
            PlumeQuality.Medium => 36,
            _ => 24,

        };

        exhaust.WallJetStepCount = quality switch {

            PlumeQuality.High => 14,
            PlumeQuality.Medium => 12,
            _ => 8,

        };

        exhaust.ContactStepCount = quality switch {

            PlumeQuality.High => 36,
            PlumeQuality.Medium => 28,
            _ => 18,

        };

        exhaust.SharpContacts = quality != PlumeQuality.Low;

        exhaust.JetStepCount = quality switch {

            PlumeQuality.High => 14,
            PlumeQuality.Medium => 10,
            _ => 7,

        };

        exhaust.FanStepCount = quality switch {

            PlumeQuality.High => 28,
            PlumeQuality.Medium => 20,
            _ => 12,

        };

    }

}
