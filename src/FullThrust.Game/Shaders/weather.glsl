// The weather round the eye, fog, flashes and airglow, shared across scene shaders (included via atmosphere.glsl).

const int MaxFlashes = 8;
const int FlashKnots = 12;
const int WakeNodes = 96;

// Mirrors WeatherState in Rendering/Weather/WeatherState.cs. What weather_probe.comp writes comes first.
#ifdef WEATHER_WRITE
layout(std430, set = 0, binding = 44) buffer WeatherBlock {
#else
layout(std430, set = 0, binding = 44) readonly buffer WeatherBlock {
#endif

    // Over the eye: x share of sky under cloud, y rain 0..1, z height of the cloud base in metres, w of the highest cloud.
    vec4 overhead;

    // Within 25 km: x heaviest rain, y mean cloud, z strongest storm; w height of the ground.
    vec4 nearby;

    // x temperature at the ground in Celsius, y relative humidity 0..1, z land share, w moisture of the climate.
    vec4 air;

    // Winds on the turning body in m/s, low and high.
    vec4 lowWind;
    vec4 highWind;

    // Where the strongest storms in view stand: xyz unit direction on the body, w strength.
    vec4 stormSpots[4];

    // xyz wind at the ground in render-local axes, w gustiness 0..1.
    vec4 wind;

    // x fog extinction per metre, y scale height, z humidity, w share of dust.
    vec4 fog;

    // rgb tint of the fog, w share of precipitation that falls as snow.
    vec4 fogTint;

    // x wetness of the ground, y how full its puddles are, z fresh snow, w dust.
    vec4 surface;

    // x seconds, wrapped; y flashes alight; z nodes of the wake; w weather seconds since the last frame.
    vec4 clock;

    vec4 moonDirection;
    vec4 moonIlluminance;

    // Tunnels craft have cut through the clouds, in render-local space: xyz a point of the path and w its radius, negative where a new path starts.
    vec4 wake[WakeNodes];

    // The ice exhaust left along that path: x radius, y extinction per metre in the middle, 0 for none, z metres along the way, w of the first 1 if any path has ice.
    vec4 trail[WakeNodes];

    // Each flash: x brightness, y how far its leader has grown, z metres its glow spreads, w stroke and seed; its colour and knots; its bounds; and its channel, a branch's first knot holding -(progress + 1).
    vec4 flashState[MaxFlashes];
    vec4 flashColor[MaxFlashes];
    vec4 flashBounds[MaxFlashes];
    vec4 flashKnots[MaxFlashes * FlashKnots];

} weather;

float WeatherRain() {

    return weather.overhead.y;

}

vec3 WeatherWind() {

    return weather.wind.xyz;

}

float WeatherWetness() {

    return weather.surface.x;

}

float WeatherSnowFraction() {

    return weather.fogTint.w;

}

vec3 WeatherWetAlbedo(vec3 albedo, float porosity) {

    return albedo * mix(1.0, mix(0.84, 0.42, porosity), WeatherWetness());

}

float WeatherWetRoughness(float roughness) {

    return mix(roughness, min(roughness, 0.14), WeatherWetness() * 0.82);

}

// Light a flashing channel throws to p through the cloud round it: photons scatter outward from every stretch the leader has reached, so their light falls off as a diffusion does, exp(-r / L) / r, from a line rather than a point.
vec3 LightningGlowAt(vec3 p) {

    vec3 glow = vec3(0.0);
    int count = int(weather.clock.y + 0.5);

    for (int i = 0; i < count; i++) {

        vec4 bounds = weather.flashBounds[i];
        vec3 offset = p - bounds.xyz;
        float outside = dot(offset, offset) / (bounds.w * bounds.w);

        if (outside > 1.0) {

            continue;

        }

        vec4 state = weather.flashState[i];
        vec4 color = weather.flashColor[i];
        vec4 from = weather.flashKnots[i * FlashKnots];
        float lit = 0.0;

        for (int k = 1; k < int(color.w + 0.5); k++) {

            vec4 to = weather.flashKnots[i * FlashKnots + k];

            if (to.w < 0.0) {

                from = vec4(to.xyz, -to.w - 1.0);

                continue;

            }

            float reached = clamp((state.y - from.w) / max(to.w - from.w, 1e-4), 0.0, 1.0);

            if (reached > 0.0) {

                vec3 stretch = (to.xyz - from.xyz) * reached;
                vec3 along = p - from.xyz;
                float d = length(along - stretch * clamp(dot(along, stretch) / max(dot(stretch, stretch), 1.0), 0.0, 1.0)) / state.z;

                // Until the leader lands only its growing tip burns bright.
                float tip = state.y < 0.999 ? 0.25 + 0.75 * exp(-8.0 * abs(state.y - to.w)) : 1.0;

                lit = max(lit, tip * exp(-d) / (0.15 + d));

            }

            from = to;

        }

        glow += color.rgb * lit * (1.0 - smoothstep(0.4, 1.0, outside));

    }

    return glow;

}

vec3 OvercastSky(vec3 sky, vec3 direct, Overcast deck, float under) {

    // Water droplets scatter every colour alike, so what comes through a deck is grey, a shade bluer where it is deep.
    float through = dot(sky + direct, vec3(0.2126, 0.7152, 0.0722)) * deck.diffuse;

    return mix(sky, through * mix(vec3(0.98, 1.0, 1.02), vec3(0.86, 0.92, 1.0), deck.storm), deck.amount * under);

}

vec3 FogCentre(vec3 worldPosition) {

    vec3 camera = frame.cameraPosition.xyz;
    float scale = max(weather.fog.y, 1.0);
    float near = max(length(camera - frame.atmosphereCenter.xyz) - frame.atmosphereCenter.w, 0.0);
    float far = max(length(worldPosition - frame.atmosphereCenter.xyz) - frame.atmosphereCenter.w, 0.0);
    float rise = far - near;

    if (abs(rise) < 1e-2) {

        return mix(camera, worldPosition, 0.5);

    }

    float middle = min(near, far) - scale * log(0.5 * (1.0 + exp(-abs(rise) / scale)));

    return mix(camera, worldPosition, clamp((middle - near) / rise, 0.0, 1.0));

}

// Height of the fog layer in its scale heights.
const float FogTop = 12.0;

// Fog, rain haze, blown snow and dust: extinction that thins exponentially with height above a round planet.
vec3 ApplyWeatherFog(vec3 radiance, vec3 worldPosition, float opacity, vec3 skyIrradiance, vec3 sunIlluminance) {

    float density = weather.fog.x;

    if (density <= 0.0) {

        return radiance;

    }

    vec3 camera = frame.cameraPosition.xyz;
    vec3 offset = worldPosition - camera;
    float distance = length(offset);
    vec3 direction = offset / max(distance, 1e-3);
    vec3 origin = camera - frame.atmosphereCenter.xyz;

    float bottom = frame.atmosphereCenter.w;
    float scale = max(weather.fog.y, 1.0);
    float top = bottom + FogTop * scale;
    float along = dot(origin, direction);
    float disc = along * along - dot(origin, origin) + top * top;

    if (disc <= 0.0) {

        return radiance;

    }

    float start = max(-along - sqrt(disc), 0.0);
    float end = min(-along + sqrt(disc), distance);
    float ground = along * along - dot(origin, origin) + bottom * bottom;

    if (ground > 0.0 && -along - sqrt(ground) > 0.0) {

        end = min(end, -along - sqrt(ground));

    }

    if (end <= start) {

        return radiance;

    }

    const int Steps = 8;
    float depth = 0.0;
    float previous = 0.0;

    for (int i = 1; i <= Steps; i++) {

        float u = float(i) / float(Steps);

        // Steps crowd towards the end of the ray that lies in the thick of it.
        float next = start > 0.0 ? 1.0 - (1.0 - u) * (1.0 - u) : u * u;
        float h = max(length(origin + direction * mix(start, end, 0.5 * (previous + next))) - bottom, 0.0);

        depth += exp(-h / scale) * (next - previous);
        previous = next;

    }

    float transmittance = exp(-depth * density * (end - start));
    float g = mix(0.76, 0.62, weather.fog.w);
    float phase = (1.0 - g * g) / (4.0 * PI * pow(max(1.0 + g * g - 2.0 * g * dot(direction, frame.sunDirection.xyz), 1e-4), 1.5));

    // Skylight comes from the upper half of the sphere alone, and fog this thick scatters it again before it leaves.
    vec3 light = skyIrradiance * (1.35 / (2.0 * PI)) + sunIlluminance * (0.35 * phase + 0.65 / (4.0 * PI));

    if (weather.clock.y > 0.5) {

        light += LightningGlowAt(camera + direction * (0.5 * (start + end))) * 0.03;

    }

    light = mix(light, vec3(dot(light, vec3(0.2126, 0.7152, 0.0722))), mix(0.7, 0.25, weather.fog.w)) * weather.fogTint.rgb;

    return radiance * transmittance + light * (1.0 - transmittance) * opacity;

}

// Oxygen glowing green in a shell some 90 km up, brightest edge on.
vec3 Airglow(vec3 origin, vec3 direction, float bottomRadius) {

    const float ZenithLuminance = 7.0e-5;
    const float Thickness = 15000.0;

    float inner = bottomRadius + 85000.0;
    float outer = inner + Thickness;
    float along = dot(origin, direction);
    float lowest = dot(origin, origin) - along * along;
    float outerHalf = sqrt(max(outer * outer - lowest, 0.0));
    float innerHalf = sqrt(max(inner * inner - lowest, 0.0));
    float groundHalf = lowest < bottomRadius * bottomRadius ? sqrt(bottomRadius * bottomRadius - lowest) : 0.0;

    float nearSide = max(-along - innerHalf, 0.0) - max(-along - outerHalf, 0.0);
    float farSide = max(-along + outerHalf, 0.0) - max(-along + innerHalf, 0.0);
    bool blocked = groundHalf > 0.0 && -along - groundHalf > 0.0;

    return vec3(0.75, 1.0, 0.55) * ZenithLuminance * (nearSide + (blocked ? 0.0 : farSide)) / Thickness;

}
