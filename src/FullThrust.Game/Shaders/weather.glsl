// Weather any shader can read (via atmosphere.glsl): the state round the camera, derived map fields, fog, overcast light and airglow.

// Mirrors WeatherState in Rendering/Weather/WeatherState.cs.
#ifdef WEATHER_WRITE
layout(std430, set = 0, binding = 27) buffer WeatherBlock {
#else
layout(std430, set = 0, binding = 27) readonly buffer WeatherBlock {
#endif

    vec4 local;
    vec4 nearby;

    vec4 wind;
    vec4 fog;
    vec4 lightning;

    vec4 region;
    vec4 regionWeather;
    vec4 regionExtra;

    vec4 keyframe;

    vec4 shapeDrift;
    vec4 detailDrift;

    vec4 moonDirection;
    vec4 moonIlluminance;

} weather;

// Rain rate from 0 to 1 for a weather map texel: showers under deep convection, steady rain from thick stratiform decks.
float WeatherPrecipitation(vec4 systems) {

    float convective = smoothstep(0.58, 0.9, systems.r) * smoothstep(0.35, 0.8, systems.a);
    float stratiform = smoothstep(0.42, 0.7, systems.r) * smoothstep(0.88, 1.0, systems.a) * (1.0 - systems.b);

    return clamp(max(convective, 0.6 * stratiform), 0.0, 1.0);

}

// Precipitation, cover, cumuliform share and depth at the camera, from weather_local.comp.
vec4 LocalWeather() {

    return weather.local;

}

vec3 WeatherWind() {

    return weather.wind.xyz;

}

// 0 dry to 1 soaked, for surfaces that darken and gloss when wet.
float WeatherWetness() {

    return weather.fog.w;

}

// Wet ground absorbs more and reflects as a film: darker albedo, smoother surface (Lagarde 2013, simplified).
vec3 WeatherWetAlbedo(vec3 albedo, float porosity) {

    float wet = WeatherWetness();

    return albedo * mix(1.0, mix(0.85, 0.45, porosity), wet);

}

float WeatherWetRoughness(float roughness) {

    return mix(roughness, min(roughness, 0.12), WeatherWetness() * 0.85);

}

// How much of the sky a weather map texel's cloud hides from below: broken cumulus leaves most of it, a deck all of it.
float OvercastAmount(vec4 systems) {

    return smoothstep(0.55, 0.97, systems.a) * mix(1.0, 0.55, systems.b);

}

// Share of the global (sun plus sky) light a deck passes on as diffuse light: a conservative slab with g = 0.85 (Bohren 1987).
float OvercastDiffuse(vec4 systems) {

    float tau = mix(10.0, 140.0, systems.r * systems.r);

    return 1.0 / (1.0 + 0.75 * (1.0 - 0.85) * tau);

}

// Sky irradiance under the cloud of a weather map texel; direct is the clear-sky sunlight on a level surface, which a deck turns into diffuse light.
vec3 OvercastSky(vec3 sky, vec3 direct, vec4 systems, float under) {

    vec3 global = sky + direct;
    vec3 grey = vec3(dot(global, vec3(0.2126, 0.7152, 0.0722))) * vec3(0.97, 1.0, 1.04);

    return mix(sky, grey * OvercastDiffuse(systems), OvercastAmount(systems) * under);

}

// The point on the camera's ray to worldPosition with half the fog's optical depth on each side: from high above, the fog lies down by the ground.
vec3 FogCentre(vec3 worldPosition) {

    vec3 camera = frame.cameraPosition.xyz;
    float scale = max(weather.fog.y, 1.0);
    float near = max(length(camera - frame.atmosphereCenter.xyz) - frame.atmosphereCenter.w, 0.0);
    float far = max(length(worldPosition - frame.atmosphereCenter.xyz) - frame.atmosphereCenter.w, 0.0);
    float rise = far - near;

    if (abs(rise) < 1e-2) {

        return mix(camera, worldPosition, 0.5);

    }

    // Density falls as exp(-h / scale); the height with equal fog above and below, taken from the lower end so nothing overflows.
    float middle = min(near, far) - scale * log(0.5 * (1.0 + exp(-abs(rise) / scale)));

    return mix(camera, worldPosition, clamp((middle - near) / rise, 0.0, 1.0));

}

// Height fog of the boundary layer around the camera; radiance is before exposure, positions render-local.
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
    float height = length(origin) - bottom;
    float scale = max(weather.fog.y, 1.0);

    // Spherical fog shell so grazing horizon rays curve out of the layer instead of integrating across a flat slab.
    float top = bottom + 12.0 * scale;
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

    // Droplets scatter forward strongly, so fog glows towards the sun.
    float cosTheta = dot(direction, frame.sunDirection.xyz);
    float g = 0.75;
    float phase = (1.0 - g * g) / (4.0 * PI * pow(max(1.0 + g * g - 2.0 * g * cosTheta, 1e-4), 1.5));
    vec3 inscatter = skyIrradiance / (4.0 * PI) + sunIlluminance * (0.35 * phase + 0.65 / (4.0 * PI));

    // Many scatterings inside the fog mix sun and sky into an almost neutral white.
    inscatter = mix(inscatter, vec3(dot(inscatter, vec3(0.2126, 0.7152, 0.0722))), 0.7);

    return radiance * transmittance + inscatter * (1.0 - transmittance) * opacity;

}

// Natural airglow of the mesopause (OI 557.7 nm, Na and OH bands): a faint shell 85 to 100 km up, brightest where a ray runs along it (van Rhijn).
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

    // Rays that meet the ground stop there and see only the near part of the shell.
    float groundDisc = b * b - r2 + bottomRadius * bottomRadius;

    if (groundDisc > 0.0 && -b - sqrt(groundDisc) > 0.0) {

        float ground = -b - sqrt(groundDisc);

        chord = min(chord, max(ground - max(outerNear, 0.0), 0.0));

    }

    return vec3(0.75, 1.0, 0.55) * ZenithLuminance * max(chord, 0.0) / Thickness;

}
