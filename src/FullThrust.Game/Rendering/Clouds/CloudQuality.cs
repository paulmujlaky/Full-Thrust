namespace FullThrust.Game.Rendering.Clouds;

// What clouds may cost: rays cast each frame, whatever the size of the screen; most steps along each and towards the sun from where it meets cloud; and texels across each cloud shadow map.
public readonly record struct CloudQuality(int Rays, int Steps, int SunSteps, int ShadowSize) {

    public static CloudQuality For(string? name) => name?.ToLowerInvariant() switch {

        "high" => new(300_000, 240, 5, 768),
        "low" => new(80_000, 128, 4, 384),
        _ => new(120_000, 176, 4, 512),

    };

}
