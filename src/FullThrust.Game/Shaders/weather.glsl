// Weather state, biome fog, overcast lighting, and airglow shared across scene shaders (included via atmosphere.glsl).

const int MaxLightningBolts = 8;
const int LightningKnots = 12;

// Mirrors WeatherState in Rendering/Weather/WeatherState.cs.
#ifdef WEATHER_WRITE
layout(std430, set = 0, binding = 30) buffer WeatherBlock {
#else
layout(std430, set = 0, binding = 30) readonly buffer WeatherBlock {
#endif

    vec4 local;
    vec4 nearby;
    vec4 localStorm;
    vec4 localClimate;

    vec4 wind;
    vec4 upperWind;
    vec4 fog;
    vec4 fogTint;
    vec4 surface;

    vec4 region;
    vec4 regionWeather;
    vec4 regionStorm;
    vec4 regionExtra;

    vec4 keyframe;

    vec4 shapeDrift;
    vec4 detailDrift;

    vec4 moonDirection;
    vec4 moonIlluminance;

    vec4 lightningState[MaxLightningBolts];
    vec4 lightningColor[MaxLightningBolts];
    vec4 lightningBounds[MaxLightningBolts];
    vec4 lightningKnots[MaxLightningBolts * LightningKnots];

} weather;

// How light diffuses from a channel through cloud, d in glow radii: a core that light scattered a few times keeps, under a broad halo that many-times-scattered light spreads kilometres wide.
float LightningFalloff(float d) {

    return 0.55 * exp(-1.4 * d) + 0.45 / pow(1.0 + 0.12 * d * d, 1.5);

}

// Light the flashing channels throw to p through cloud, rain and mist. Each stretch the leader has reached diffuses outwards from the channel itself, brightest round the advancing tip, and each return stroke relights the forks differently, so the glow travels and changes shape instead of blooming from a point. spread widens the diffusion, as optically thin ice and haze carry light further.
vec3 LightningGlowAt(vec3 p, float spread) {

    vec3 glow = vec3(0.0);
    int count = int(weather.keyframe.w + 0.5);

    for (int i = 0; i < MaxLightningBolts && i < count; i++) {

        vec4 bounds = weather.lightningBounds[i];
        vec3 offset = p - bounds.xyz;

        float reachSquared = bounds.w * bounds.w * spread * spread;

        if (dot(offset, offset) > reachSquared) {

            continue;

        }

        vec4 state = weather.lightningState[i];
        vec4 color = weather.lightningColor[i];
        int knots = int(color.w + 0.5);
        int first = i * LightningKnots;
        float radius = state.z * spread;
        float growing = 1.0 - step(0.999, state.y);
        vec4 from = weather.lightningKnots[first];
        float weight = 1.0;
        float forks = 0.0;
        float best = 0.0;

        for (int k = 1; k < LightningKnots && k < knots; k++) {

            vec4 to = weather.lightningKnots[first + k];

            if (to.w < 0.0) {

                forks += 1.0;
                weight = 0.25 + 0.75 * fract(sin(forks * 17.13 + floor(state.w) * 5.71 + fract(state.w) * 91.7) * 43758.55);
                from = vec4(to.xyz, -to.w - 1.0);

                continue;

            }

            float reached = clamp((state.y - from.w) / max(to.w - from.w, 1e-4), 0.0, 1.0);

            if (reached > 0.0) {

                vec3 stretch = (to.xyz - from.xyz) * reached;
                vec3 rel = p - from.xyz;
                float h = clamp(dot(rel, stretch) / max(dot(stretch, stretch), 1.0), 0.0, 1.0);
                float d = length(rel - stretch * h) / radius;
                float tip = exp(-abs(state.y - mix(from.w, to.w, h * reached)) * 9.0);
                float lit = weight * mix(1.0, 0.45 + 1.6 * tip, growing);

                best = max(best, lit * LightningFalloff(d));

            }

            from = to;

        }

        // Faded out well inside the bolt's bounds, so the halo never ends on an edge.
        glow += color.rgb * best * (1.0 - smoothstep(0.35, 1.0, dot(offset, offset) / reachSquared));

    }

    return glow;

}

// Precipitation rate 0..1 combining storm-map rain cores and general cloud depth.
float WeatherPrecipitation(vec4 systems, vec4 storm) {

    float coreRain = smoothstep(0.18, 0.85, storm.a) * (0.45 + 0.55 * storm.g);
    float anvilRain = smoothstep(0.45, 0.9, storm.r) * smoothstep(0.3, 0.8, storm.a) * 0.45;
    float convective = smoothstep(0.55, 0.88, systems.r) * smoothstep(0.35, 0.8, systems.a);
    float stratiform = smoothstep(0.38, 0.68, systems.r) * smoothstep(0.84, 1.0, systems.a) * (1.0 - systems.b);

    return clamp(max(max(coreRain, anvilRain), max(convective * 0.85, stratiform * 0.65)), 0.0, 1.0);

}

vec4 LocalWeather() {

    return weather.local;

}

vec4 LocalStorm() {

    return weather.localStorm;

}

vec3 WeatherWind() {

    return weather.wind.xyz;

}

float WeatherWetness() {

    return weather.surface.x;

}

float WeatherPuddleFill() {

    return weather.surface.y;

}

float WeatherSnowCover() {

    return weather.surface.z;

}

float WeatherDustFilm() {

    return weather.surface.w;

}

float WeatherSnowFraction() {

    return weather.fogTint.w;

}

float WeatherDustFraction() {

    return weather.fog.w;

}

vec3 WeatherWetAlbedo(vec3 albedo, float porosity) {

    float wet = WeatherWetness();

    return albedo * mix(1.0, mix(0.84, 0.42, porosity), wet);

}

float WeatherWetRoughness(float roughness) {

    return mix(roughness, min(roughness, 0.14), WeatherWetness() * 0.82);

}

float OvercastAmount(vec4 systems, vec4 storm) {

    float base = smoothstep(0.52, 0.96, systems.a) * mix(1.0, 0.58, systems.b);
    float canopy = smoothstep(0.25, 0.85, max(storm.r * 0.85, storm.g));

    return clamp(max(base, canopy * 0.92), 0.0, 1.0);

}

float OvercastDiffuse(vec4 systems, vec4 storm) {

    float depth = max(systems.r, max(storm.g, storm.r * 0.85));
    float tau = mix(8.0, 56.0, depth * depth);

    return 1.0 / (1.0 + 0.75 * (1.0 - 0.85) * tau);

}

vec3 OvercastSky(vec3 sky, vec3 direct, vec4 systems, vec4 storm, float under) {

    vec3 global = sky + direct;
    float stormTint = clamp(storm.g * 0.55 + storm.b * 0.4, 0.0, 1.0);
    vec3 cloudTone = mix(vec3(0.97, 1.0, 1.03), vec3(0.84, 0.90, 0.96), stormTint);
    vec3 grey = vec3(dot(global, vec3(0.2126, 0.7152, 0.0722))) * cloudTone;

    return mix(sky, grey * OvercastDiffuse(systems, storm), OvercastAmount(systems, storm) * under);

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

// Multiple scattering's lift on the skylight the fog scatters.
const float FogSkyScattering = 1.35;

// Spherical boundary-layer fog supporting biome tints: coastal mist, rain haze, blizzard whiteout, and desert dust storms.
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
    float b = dot(origin, direction);
    float c = dot(origin, origin) - top * top;
    float disc = b * b - c;

    if (disc <= 0.0) {

        return radiance;

    }

    float s = sqrt(disc);
    float a = max(-b - s, 0.0);
    float end = min(-b + s, distance);
    float groundC = dot(origin, origin) - bottom * bottom;
    float groundDisc = b * b - groundC;

    if (groundDisc > 0.0) {

        float groundNear = -b - sqrt(groundDisc);

        if (groundNear > 0.0) {

            end = min(end, groundNear);

        }

    }

    if (end <= a) {

        return radiance;

    }

    const int Steps = 8;

    float span = end - a;
    float depth = 0.0;
    float previous = 0.0;
    bool fromAbove = a > 0.0;

    for (int i = 1; i <= Steps; i++) {

        float u = float(i) / float(Steps);
        float next = fromAbove ? 1.0 - (1.0 - u) * (1.0 - u) : u * u;
        float t0 = a + previous * span;
        float t1 = a + next * span;
        float h = max(length(origin + direction * (0.5 * (t0 + t1))) - bottom, 0.0);

        depth += exp(-h / scale) * (t1 - t0);
        previous = next;

    }

    depth *= density;
    float transmittance = exp(-depth);

    float dust = weather.fog.w;
    float cosTheta = dot(direction, frame.sunDirection.xyz);
    float g = mix(0.76, 0.62, dust);
    float phase = (1.0 - g * g) / (4.0 * PI * pow(max(1.0 + g * g - 2.0 * g * cosTheta, 1e-4), 1.5));
    // Skylight reaches the fog from the upper half of the sphere only, so its irradiance spreads over 2 pi, and haze this thick scatters it again before it leaves. Spread over 4 pi, the fog under an overcast held a quarter of the deck's brightness, and distant cloud sank into a dark band along the horizon.
    vec3 inscatter = skyIrradiance * (FogSkyScattering / (2.0 * PI)) + sunIlluminance * (0.35 * phase + 0.65 / (4.0 * PI));

    // Active lightning flashes illuminate nearby rain/mist fog.
    if (weather.keyframe.w > 0.5) {

        inscatter += LightningGlowAt(camera + direction * (0.5 * (a + end)), 1.4) * (0.04 / PI);

    }

    float neutralBlend = mix(0.7, 0.25, dust);

    inscatter = mix(inscatter, vec3(dot(inscatter, vec3(0.2126, 0.7152, 0.0722))), neutralBlend);
    inscatter *= weather.fogTint.rgb;

    return radiance * transmittance + inscatter * (1.0 - transmittance) * opacity;

}

vec3 Airglow(vec3 origin, vec3 direction, float bottomRadius) {

    const float ZenithLuminance = 7.0e-5;
    const float Thickness = 15000.0;

    float inner = bottomRadius + 85000.0;
    float outer = inner + Thickness;

    float b = dot(origin, direction);
    float r2 = dot(origin, origin);
    float outerDisc = b * b - r2 + outer * outer;

    if (outerDisc <= 0.0) {

        return vec3(0.0);

    }

    float outerNear = -b - sqrt(outerDisc);
    float outerFar = -b + sqrt(outerDisc);
    float innerDisc = b * b - r2 + inner * inner;
    float chord = 0.0;

    if (innerDisc <= 0.0) {

        chord = max(outerFar, 0.0) - max(outerNear, 0.0);

    } else {

        float innerNear = -b - sqrt(innerDisc);
        float innerFar = -b + sqrt(innerDisc);

        chord = max(min(innerNear, outerFar), 0.0) - max(outerNear, 0.0);
        chord += max(outerFar, 0.0) - max(innerFar, 0.0);

    }

    float groundDisc = b * b - r2 + bottomRadius * bottomRadius;

    if (groundDisc > 0.0 && -b - sqrt(groundDisc) > 0.0) {

        float ground = -b - sqrt(groundDisc);

        chord = min(chord, max(ground - max(outerNear, 0.0), 0.0));

    }

    return vec3(0.75, 1.0, 0.55) * ZenithLuminance * max(chord, 0.0) / Thickness;

}
