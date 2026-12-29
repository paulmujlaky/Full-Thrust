// Atmospheric scattering after Hillaire 2020; positions are metres relative to the planet centre.

const vec2 TransmittanceLutSize = vec2(256.0, 64.0);
const vec2 MultiScatterLutSize = vec2(32.0, 32.0);
const vec2 SkyViewLutSize = vec2(192.0, 108.0);
const vec2 IrradianceLutSize = vec2(64.0, 16.0);

#include "sky_cover.glsl"
#include "weather.glsl"

bool AtmosphereEnabled() {

    return frame.atmosphereShape.z > 0.5;

}

float BottomRadius() {

    return frame.atmosphereCenter.w;

}

float TopRadius() {

    return frame.atmosphereShape.x;

}

vec3 PlanetRelative(vec3 worldPosition) {

    return worldPosition - frame.atmosphereCenter.xyz;

}

struct Medium {

    vec3 rayleighScattering;
    vec3 mieScattering;
    vec3 scattering;
    vec3 extinction;

};

float CloudShadow(vec3 worldPosition, float blur);
float CloudShadow(vec3 worldPosition);
vec3 QuaternionRotate(vec4 q, vec3 v);

// The boundary layer's aerosol at one place and hour.
struct Haze {

    // Hygroscopic growth of its scattering (Hanel 1976), one at the climatological humidity.
    float growth;

    // 1 lets the layer deepen through the day and settle at night; 0 holds the daily mean, for the static tables.
    float diurnal;

    // Share of the boundary layer's aerosol that is there.
    float load;

};

Haze MeanHaze() {

    return Haze(1.0, 0.0, 1.0);

}

// Relative humidity from the climate of the ground and the cloud over it: deserts stay crisp and dry, rainy air is nearly full.
float Humidity(vec3 worldPosition) {

    if (frame.cloudShell.w <= 0.0) {

        return 0.65;

    }

    vec3 body = QuaternionRotate(frame.cloudRotation, worldPosition - frame.cloudShell.xyz);
    vec4 above = textureLod(weatherMap, body, 0.0);
    float cover = max(above.r * (1.0 - 0.6 * min(above.g, 1.0)), above.b);
    float moisture = textureLod(surfaceClimate, body, 0.0).a;
    float ground = mix(0.24, 0.62, moisture);
    float climate = clamp(ground + 0.34 * sqrt(cover), 0.16, 0.88);
    float near = 1.0 - smoothstep(50000.0, 200000.0, length(worldPosition - frame.cameraPosition.xyz));

    return mix(climate, weather.fog.z, near * 0.85);

}

Haze HazeAt(vec3 worldPosition) {

    // Scattering grows as (1 - RH)^-gamma with gamma near one half, normalised to one at 70 % humidity.
    float growth = pow((1.0 - Humidity(worldPosition)) / 0.3, -0.5);

    return Haze(growth, 1.0, 1.0);

}

// The camera's own haze, used along every ray it sees: the sky tables and the ground haze then agree at the horizon.
Haze CameraHaze() {

    return HazeAt(frame.cameraPosition.xyz);

}

// sunCos is the sun's elevation cosine at the sample, which sets how deep the mixed layer has grown.
Medium SampleMedium(float height, float sunCos, Haze haze) {

    height = max(height, 0.0);

    float rayleighDensity = exp(-height / frame.rayleighScattering.w);

    // The mixed layer (groundAlbedo.w deep on average) is shallow at dawn and grows through the day; a shallow layer packs much the same aerosol nearer the ground.
    float depth = max(frame.groundAlbedo.w, 1.0) * mix(1.0, mix(0.4, 1.3, smoothstep(-0.05, 0.6, sunCos)), haze.diurnal);
    float packed = pow(max(frame.groundAlbedo.w, 1.0) / depth, 0.6);

    // Extra boundary-layer aerosol decays smoothly with altitude instead of cutting off at a hard lid.
    float background = exp(-height / frame.mieScattering.w);
    float boundary = haze.load * frame.mieExtinction.w * packed * exp(-height / (depth * 0.65));
    float dry = background + boundary;

    // Water taken up by the particles scatters; it does not absorb, and the free troposphere above the layer grows less.
    float wet = background * mix(1.0, haze.growth, 0.5) + boundary * haze.growth;
    float ozoneDensity = max(0.0, 1.0 - abs(height - frame.ozoneAbsorption.w) / frame.atmosphereShape.w);

    Medium m;

    m.rayleighScattering = frame.rayleighScattering.rgb * rayleighDensity;
    m.mieScattering = frame.mieScattering.rgb * wet;
    m.scattering = m.rayleighScattering + m.mieScattering;
    m.extinction = m.rayleighScattering + m.mieScattering + (frame.mieExtinction.rgb - frame.mieScattering.rgb) * dry + frame.ozoneAbsorption.rgb * ozoneDensity;

    return m;

}

Medium SampleMedium(float height) {

    return SampleMedium(height, 0.0, MeanHaze());

}

float RayleighPhase(float cosTheta) {

    return 3.0 / (16.0 * PI) * (1.0 + cosTheta * cosTheta);

}

// Cornette-Shanks; swollen, moist particles throw more of their light forward, round the sun.
float MiePhase(float cosTheta, Haze haze) {

    float g = clamp(frame.atmosphereShape.y + 0.05 * (haze.growth - 1.0), 0.6, 0.9);
    float g2 = g * g;

    return 3.0 / (8.0 * PI) * (1.0 - g2) * (1.0 + cosTheta * cosTheta) / ((2.0 + g2) * pow(1.0 + g2 - 2.0 * g * cosTheta, 1.5));

}

float MiePhase(float cosTheta) {

    return MiePhase(cosTheta, MeanHaze());

}

// Both intersections of a ray with a sphere about the origin; false when it misses.
bool RaySphere(vec3 origin, vec3 direction, float radius, out float near, out float far) {

    float b = dot(origin, direction);
    vec3 perp = origin - direction * b;
    float perpLength = length(perp);
    float discriminant = (radius - perpLength) * (radius + perpLength);

    if (discriminant < 0.0) {

        near = -1.0;
        far = -1.0;

        return false;

    }

    float s = sqrt(discriminant);

    near = -b - s;
    far = -b + s;

    return true;

}

bool HitsGround(vec3 origin, vec3 direction) {

    float near;
    float far;

    return RaySphere(origin, direction, BottomRadius(), near, far) && far > 0.0;

}

// Keeps LUT lookups on texel centres so the edges are not filtered against the clamp border.
float UnitToSubUv(float u, float size) {

    return (u + 0.5 / size) * (size / (size + 1.0));

}

float SubUvToUnit(float u, float size) {

    return (u - 0.5 / size) * (size / (size - 1.0));

}

vec2 TransmittanceUv(float viewHeight, float viewZenithCos) {

    float bottom = BottomRadius();
    float top = TopRadius();
    float h = sqrt(max(top * top - bottom * bottom, 0.0));
    float rho = sqrt(max(viewHeight * viewHeight - bottom * bottom, 0.0));

    float discriminant = viewHeight * viewHeight * (viewZenithCos * viewZenithCos - 1.0) + top * top;
    float d = max(0.0, -viewHeight * viewZenithCos + sqrt(max(discriminant, 0.0)));
    float dMin = top - viewHeight;
    float dMax = rho + h;

    return vec2((d - dMin) / max(dMax - dMin, 1e-3), rho / h);

}

void TransmittanceParams(vec2 uv, out float viewHeight, out float viewZenithCos) {

    float bottom = BottomRadius();
    float top = TopRadius();
    float h = sqrt(max(top * top - bottom * bottom, 0.0));
    float rho = h * uv.y;

    viewHeight = sqrt(rho * rho + bottom * bottom);

    float dMin = top - viewHeight;
    float dMax = rho + h;
    float d = dMin + uv.x * (dMax - dMin);

    viewZenithCos = d == 0.0 ? 1.0 : clamp((h * h - rho * rho - d * d) / (2.0 * viewHeight * d), -1.0, 1.0);

}

// Transmittance from a point to the top of the atmosphere; ignores the ground, which callers test for.
vec3 Transmittance(float radius, float zenithCos) {

    if (radius >= TopRadius()) {

        return vec3(1.0);

    }

    return texture(transmittanceLut, TransmittanceUv(max(radius, BottomRadius() + 1.0), zenithCos)).rgb;

}

vec2 MultiScatterUv(float radius, float sunZenithCos) {

    vec2 uv = clamp(vec2(sunZenithCos * 0.5 + 0.5, (radius - BottomRadius()) / (TopRadius() - BottomRadius())), 0.0, 1.0);

    return vec2(UnitToSubUv(uv.x, MultiScatterLutSize.x), 0.5 * UnitToSubUv(uv.y, MultiScatterLutSize.y));

}

vec3 MultipleScattering(float radius, float sunZenithCos) {

    return texture(multiScatterLut, MultiScatterUv(radius, sunZenithCos)).rgb;

}

// Share of light the open sea sends back, and what fields of cloud do over it.
const float SeaAlbedo = 0.06;
const float CloudFieldAlbedo = 0.45;

// Share of the aerosol over land that sea air holds, for an optical depth just under 0.1 (Smirnov et al. 2009).
const float SeaAerosol = 0.33;

// Share of the ground round a point that is sea.
float SeaShare(vec3 worldPosition) {

    if (frame.cloudShell.w <= 0.0) {

        return 0.0;

    }

    return 1.0 - textureLod(surfaceClimate, QuaternionRotate(frame.cloudRotation, worldPosition - frame.cloudShell.xyz), 0.0).g;

}

// What is left over the sea of light scattered more than once, a share of which the ground threw up: that share, mirrored above the light itself in the table, hardly changes from one kilometre up to forty.
vec3 SeaScattering(vec3 worldPosition, float sunZenithCos) {

    vec2 uv = MultiScatterUv(BottomRadius() + 3000.0, sunZenithCos);
    vec3 bounce = textureLod(multiScatterLut, vec2(uv.x, 1.0 - uv.y), 0.0).rgb;
    float albedo = mix(SeaAlbedo, CloudFieldAlbedo, CloudCoverAt(worldPosition));

    return 1.0 - bounce * (1.0 - min(albedo / max(frame.groundAlbedo.rgb, vec3(1e-3)), vec3(1.0)));

}

vec2 IrradianceUv(float radius, float sunZenithCos) {

    vec2 uv = clamp(vec2(sunZenithCos * 0.5 + 0.5, (radius - BottomRadius()) / (TopRadius() - BottomRadius())), 0.0, 1.0);

    return vec2(UnitToSubUv(uv.x, IrradianceLutSize.x), 0.5 * UnitToSubUv(uv.y, IrradianceLutSize.y));

}

// How much more of a clear sky's light comes from the light's side than from the other, per unit illuminance: what faces d gets the irradiance plus this times the cosine between d and the light's side. Nothing by day. It mirrors the irradiance in the upper half of that table.
vec3 SkyTilt(float radius, float sunZenithCos) {

    vec2 uv = IrradianceUv(radius, sunZenithCos);

    return textureLod(irradianceLut, vec2(uv.x, 1.0 - uv.y), 0.0).rgb;

}

// Fraction of the solar disc above the geometric horizon at this radius.
float SunVisibility(float radius, float sunZenithCos) {

    float sinHorizon = BottomRadius() / max(radius, BottomRadius());
    float cosHorizon = -sqrt(max(1.0 - sinHorizon * sinHorizon, 0.0));
    float angularRadius = acos(frame.sunDirection.w);

    return smoothstep(-angularRadius, angularRadius, sunZenithCos - cosHorizon);

}

struct ScatteringResult {

    vec3 luminance;
    vec3 transmittance;

};

// Where a planet-relative ray runs through the body's shadow, the cylinder of its radius down-sun of it: [enter, exit], or both 1e30 when it misses.
vec2 BodyShadow(vec3 origin, vec3 direction, vec3 sunDirection) {

    const vec2 Missed = vec2(1e30);

    vec3 o = origin - sunDirection * dot(origin, sunDirection);
    vec3 d = direction - sunDirection * dot(direction, sunDirection);
    float a = dot(d, d);
    float b = dot(o, d);
    float c = dot(o, o) - BottomRadius() * BottomRadius();
    float enter = -1e30;
    float exit = 1e30;

    if (a > 1e-12) {

        float h = b * b - a * c;

        if (h <= 0.0) {

            return Missed;

        }

        // The root that does not cancel, then the other from their product: both stay exact for a ray from orbit.
        float q = -(b + (b < 0.0 ? -sqrt(h) : sqrt(h)));

        enter = min(q / a, c / q);
        exit = max(q / a, c / q);

    } else if (c >= 0.0) {

        return Missed;

    }

    float along = dot(direction, sunDirection);
    float plane = -dot(origin, sunDirection) / (abs(along) > 1e-9 ? along : 1e-9);

    if (along > 0.0) {

        exit = min(exit, plane);

    } else {

        enter = max(enter, plane);

    }

    return enter < exit ? vec2(enter, exit) : Missed;

}

// The share of the stretch [t0, t1] outside the shadow BodyShadow found, and the middle of that part.
float LitShare(float t0, float t1, vec2 shadow, out float middle) {

    float before = max(min(t1, shadow.x) - t0, 0.0);
    float after = max(t1 - max(t0, shadow.y), 0.0);
    float lit = before + after;

    middle = lit > 0.0 ? (before * (t0 + min(t1, shadow.x)) + after * (max(t0, shadow.y) + t1)) * 0.5 / lit : 0.5 * (t0 + t1);

    return lit / max(t1 - t0, 1e-6);

}

// One segment added to a running integral, sunlit for its share outside the body's shadow as seen from lightPoint, that share's middle: from the segment's middle alone, long steps snapped the shadow's edge in the air to a hard line. Visibility dims direct sun (what it removes goes to lost), skylight the multiply scattered light an eclipse takes.
void ShadowedScatterStep(vec3 p, float dt, vec3 lightPoint, float lit, vec3 sunDirection, float rayleighPhase, float miePhase, float visibility, vec3 skylight, Haze haze, inout ScatteringResult result, inout vec3 lost) {

    float r = length(p);
    float sunCos = dot(sunDirection, p / r);

    Medium m = SampleMedium(r - BottomRadius(), sunCos, haze);
    vec3 stepTransmittance = exp(-m.extinction * dt);
    vec3 weight = result.transmittance * (1.0 - stepTransmittance) / max(m.extinction, vec3(1e-12));

    float lightRadius = length(lightPoint);
    float lightCos = dot(sunDirection, lightPoint / lightRadius);
    vec3 single = lit > 0.0 ? Transmittance(lightRadius, lightCos) * SunVisibility(lightRadius, lightCos) * lit * (m.rayleighScattering * rayleighPhase + m.mieScattering * miePhase) : vec3(0.0);

    result.luminance += weight * (single * visibility + MultipleScattering(r, sunCos) * m.scattering * skylight);
    result.transmittance *= stepTransmittance;
    lost += weight * single * (1.0 - visibility);

}

// In-scattered light along a ray, per unit of sun illuminance, with multiple scattering from the LUT.
ScatteringResult IntegrateScattering(vec3 origin, vec3 direction, vec3 sunDirection, int samples, float maxDistance, Haze haze) {

    ScatteringResult result;

    result.luminance = vec3(0.0);
    result.transmittance = vec3(1.0);

    float topNear;
    float topFar;

    if (!RaySphere(origin, direction, TopRadius(), topNear, topFar) || topFar < 0.0) {

        return result;

    }

    float start = max(topNear, 0.0);
    float end = topFar;
    float groundNear;
    float groundFar;
    bool hitGround = false;

    if (RaySphere(origin, direction, BottomRadius(), groundNear, groundFar) && groundNear > 0.0) {

        end = min(end, groundNear);
        hitGround = true;

    }

    end = min(end, maxDistance);

    if (end <= start) {

        return result;

    }

    float cosTheta = dot(direction, sunDirection);
    float rayleighPhase = RayleighPhase(cosTheta);
    float miePhase = MiePhase(cosTheta, haze);
    float span = end - start;
    vec2 shadow = BodyShadow(origin, direction, sunDirection);
    vec3 lost = vec3(0.0);
    bool crowdNear = start <= 0.0 && !hitGround;
    float previous = 0.0;

    for (int i = 0; i < samples; i++) {

        float u = float(i + 1) / float(samples);
        float next = crowdNear ? u * u : u;
        float t0 = start + previous * span;
        float t1 = start + next * span;
        float dt = t1 - t0;
        float middle;
        float lit = LitShare(t0, t1, shadow, middle);

        ShadowedScatterStep(origin + direction * (t0 + (crowdNear ? 0.5 : 0.3) * dt), dt, origin + direction * middle, lit, sunDirection, rayleighPhase, miePhase, 1.0, vec3(1.0), haze, result, lost);

        previous = next;

    }

    return result;

}

ScatteringResult IntegrateScattering(vec3 origin, vec3 direction, vec3 sunDirection, int samples, float maxDistance) {

    return IntegrateScattering(origin, direction, sunDirection, samples, maxDistance, MeanHaze());

}

// Sky luminance per unit sun illuminance seen from a planet-relative point, marched from the point itself with steps crowding towards it, where the air is densest.
vec3 SkyLuminanceFrom(vec3 origin, vec3 direction, vec3 sunDirection, int samples, Haze haze) {

    ScatteringResult result;

    result.luminance = vec3(0.0);
    result.transmittance = vec3(1.0);

    float near;
    float far;

    if (!RaySphere(origin, direction, TopRadius(), near, far) || far <= 0.0) {

        return result.luminance;

    }

    float start = max(near, 0.0);
    float end = far;
    float groundNear;
    float groundFar;
    bool hitGround = false;

    if (RaySphere(origin, direction, BottomRadius(), groundNear, groundFar) && groundNear > 0.0) {

        end = min(end, groundNear);
        hitGround = true;

    }

    float span = end - start;

    if (span <= 0.0) {

        return result.luminance;

    }

    float cosTheta = dot(direction, sunDirection);
    float rayleighPhase = RayleighPhase(cosTheta);
    float miePhase = MiePhase(cosTheta, haze);
    vec2 shadow = BodyShadow(origin, direction, sunDirection);
    vec3 lost = vec3(0.0);
    float power = hitGround ? 2.0 : 2.5;
    float previous = 0.0;

    for (int i = 1; i <= samples; i++) {

        float u = float(i) / float(samples);
        float next = pow(u, power);
        float t0 = start + previous * span;
        float t1 = start + next * span;
        float middle;
        float lit = LitShare(t0, t1, shadow, middle);

        ShadowedScatterStep(origin + direction * (0.5 * (t0 + t1)), t1 - t0, origin + direction * middle, lit, sunDirection, rayleighPhase, miePhase, 1.0, vec3(1.0), haze, result, lost);

        previous = next;

    }

    return result.luminance;

}

// Hillaire's sky-view mapping: latitude packed towards the horizon, azimuth relative to the sun.
vec2 SkyViewUnit(bool groundHit, float viewZenithCos, float lightViewCos, float viewHeight) {

    float horizon = sqrt(max(viewHeight * viewHeight - BottomRadius() * BottomRadius(), 0.0));
    float beta = acos(clamp(horizon / viewHeight, -1.0, 1.0));
    float zenithHorizonAngle = PI - beta;
    float zenith = acos(clamp(viewZenithCos, -1.0, 1.0));

    vec2 uv;

    if (!groundHit) {

        float coord = 1.0 - sqrt(max(1.0 - zenith / zenithHorizonAngle, 0.0));

        uv.y = coord * 0.5;

    } else {

        float coord = sqrt(max((zenith - zenithHorizonAngle) / beta, 0.0));

        uv.y = coord * 0.5 + 0.5;

    }

    uv.x = sqrt(clamp(-lightViewCos * 0.5 + 0.5, 0.0, 1.0));

    return uv;

}

vec2 SkyViewUv(bool groundHit, float viewZenithCos, float lightViewCos, float viewHeight) {

    vec2 uv = SkyViewUnit(groundHit, viewZenithCos, lightViewCos, viewHeight);

    return vec2(UnitToSubUv(uv.x, SkyViewLutSize.x), UnitToSubUv(uv.y, SkyViewLutSize.y));

}

void SkyViewParams(vec2 uv, float viewHeight, out float viewZenithCos, out float lightViewCos) {

    float horizon = sqrt(max(viewHeight * viewHeight - BottomRadius() * BottomRadius(), 0.0));
    float beta = acos(clamp(horizon / viewHeight, -1.0, 1.0));
    float zenithHorizonAngle = PI - beta;
    float zenith;

    if (uv.y < 0.5) {

        float coord = 1.0 - uv.y * 2.0;

        zenith = zenithHorizonAngle * (1.0 - coord * coord);

    } else {

        float coord = uv.y * 2.0 - 1.0;

        zenith = zenithHorizonAngle + beta * coord * coord;

    }

    viewZenithCos = cos(zenith);
    lightViewCos = -(uv.x * uv.x * 2.0 - 1.0);

}

// Sky luminance per unit sun illuminance from the sky-view LUT, for a camera inside the atmosphere.
vec3 SkyViewLuminance(vec3 origin, vec3 direction, vec3 sunDirection) {

    float viewHeight = length(origin);
    vec3 up = origin / viewHeight;
    float viewZenithCos = dot(direction, up);

    vec3 sunFlat = sunDirection - up * dot(sunDirection, up);
    vec3 viewFlat = direction - up * viewZenithCos;
    float lightViewCos = dot(normalize(sunFlat + vec3(1e-7)), normalize(viewFlat + vec3(1e-7)));

    return texture(skyViewLut, SkyViewUv(HitsGround(origin, direction), viewZenithCos, lightViewCos, viewHeight)).rgb;

}

// The surface sky table: the sky-view mapping at a viewpoint this high over the ground, for every height of the sun down to SurfaceSkyNight, below which no sunlit air is left to see.
const vec3 SurfaceSkyLutSize = vec3(64.0, 48.0, 32.0);
const float SurfaceSkyHeight = 2.0;
const float SurfaceSkyNight = -0.35;

float SurfaceSkyRadius() {

    return BottomRadius() + SurfaceSkyHeight;

}

// Sky luminance per unit sun illuminance as seen from the ground at a point with this up, along direction.
vec3 SurfaceSkyLuminance(vec3 up, vec3 direction, vec3 sunDirection) {

    float sunCos = dot(up, sunDirection);

    if (sunCos <= SurfaceSkyNight) {

        return vec3(0.0);

    }

    float viewHeight = SurfaceSkyRadius();
    float viewZenithCos = dot(direction, up);
    float horizon = -sqrt(max(1.0 - BottomRadius() * BottomRadius() / (viewHeight * viewHeight), 0.0));
    vec3 sunFlat = sunDirection - up * sunCos;
    vec3 viewFlat = direction - up * viewZenithCos;
    float lightViewCos = dot(normalize(sunFlat + vec3(1e-7)), normalize(viewFlat + vec3(1e-7)));
    vec2 uv = SkyViewUnit(viewZenithCos < horizon, viewZenithCos, lightViewCos, viewHeight);
    float w = (sunCos - SurfaceSkyNight) / (1.0 - SurfaceSkyNight);

    return texture(surfaceSkyLut, vec3(UnitToSubUv(uv.x, SurfaceSkyLutSize.x), UnitToSubUv(uv.y, SurfaceSkyLutSize.y), UnitToSubUv(w, SurfaceSkyLutSize.z))).rgb;

}

// Sunlight left at a point once bodies in frame.occluders cover part of the sun's disc; a body with air leaks reddened light into its umbra.
vec3 EclipseLight(vec3 worldPosition) {

    vec3 light = vec3(1.0);
    float sunRadius = acos(frame.sunDirection.w);

    for (int i = 0; i < 2; i++) {

        vec4 occluder = frame.occluders[i];

        if (occluder.w <= 0.0) {

            continue;

        }

        vec3 toBody = frame.cameraPosition.xyz + occluder.xyz - worldPosition;
        float distance = length(toBody);

        // A body shades what stands on it or flies just above through its own horizon instead.
        if (distance < occluder.w * 1.02) {

            continue;

        }

        float chord = length(toBody / distance - frame.sunDirection.xyz);

        // Nearly always the body is nowhere near the sun, and an angle is at most half pi times its sine.
        if (chord > 0.5 * PI * occluder.w / distance + sunRadius) {

            continue;

        }

        float bodyRadius = asin(occluder.w / distance);
        float separation = 2.0 * asin(min(chord * 0.5, 1.0));
        float overlap = 1.0 - smoothstep(abs(bodyRadius - sunRadius), bodyRadius + sunRadius, separation);
        float covered = overlap * min(1.0, bodyRadius * bodyRadius / (sunRadius * sunRadius));

        light *= mix(vec3(1.0), frame.occluderGlow[i].rgb, covered);

    }

    return light;

}

// Sunlight reaching a point through the atmosphere, in lux.
vec3 SunIlluminanceAt(vec3 worldPosition) {

    if (!AtmosphereEnabled()) {

        return frame.sunIlluminance.rgb * EclipseLight(worldPosition);

    }

    vec3 p = PlanetRelative(worldPosition);
    float r = length(p);
    float sunCos = dot(p / r, frame.sunDirection.xyz);

    return frame.sunIlluminance.rgb * Transmittance(r, sunCos) * SunVisibility(r, sunCos) * EclipseLight(worldPosition);

}

// Sky light above and light reflected by the ground below, blended by how much the normal faces up, for a light above the air of this illuminance and direction: the sun's, or the moon's at night.
vec3 AtmosphereIrradianceFrom(vec3 worldPosition, vec3 n, vec3 lightDirection, vec3 sun) {

    vec3 p = PlanetRelative(worldPosition);
    float r = length(p);
    vec3 up = p / r;
    float sunCos = dot(up, lightDirection);

    vec3 sky = texture(irradianceLut, IrradianceUv(r, sunCos)).rgb * sun;
    vec3 groundSky = texture(irradianceLut, IrradianceUv(BottomRadius(), sunCos)).rgb * sun;
    vec3 groundSun = Transmittance(BottomRadius(), sunCos) * SunVisibility(BottomRadius(), sunCos) * max(sunCos, 0.0) * sun;

    float view = BottomRadius() / max(r, BottomRadius());
    vec3 albedo = frame.groundAlbedo.rgb;

    // Under a deck or storm anvil the sky dims and greys; above it the cloud tops are a bright floor.
    if (frame.cloudShell.w > 0.0) {

        Overcast deck = OvercastOver(worldPosition);
        float under = UnderClouds(length(worldPosition - frame.cloudShell.xyz));
        vec3 direct = Transmittance(r, sunCos) * SunVisibility(r, sunCos) * max(sunCos, 0.0) * sun;

        sky = OvercastSky(sky, direct, deck, under);
        groundSky = OvercastSky(groundSky, groundSun, deck, under);
        groundSun *= 1.0 - deck.amount * under;
        albedo = mix(albedo, vec3(0.74), deck.ceiling * (1.0 - under));

    }

    vec3 below = (groundSun + groundSky) * albedo * view * view;
    float t = dot(n, up) * 0.5 + 0.5;

    return sky * t + below * (1.0 - t);

}

vec3 AtmosphereIrradiance(vec3 worldPosition, vec3 n) {

    return AtmosphereIrradianceFrom(worldPosition, n, frame.sunDirection.xyz, frame.sunIlluminance.rgb);

}

// Clear-sky irradiance above the cloud deck, preventing overcast ground attenuation from double-darkening cloud tops and horizon bases.
vec3 AtmosphereClearSkyIrradiance(vec3 worldPosition, vec3 lightDirection, vec3 lightIlluminance) {

    vec3 p = PlanetRelative(worldPosition);
    float r = length(p);
    vec3 up = p / r;
    float sunCos = dot(up, lightDirection);

    return texture(irradianceLut, IrradianceUv(r, sunCos)).rgb * lightIlluminance;

}

// How much the atmosphere model, rather than the camera's hemisphere, should light a point.
float AtmosphereWeight(vec3 worldPosition) {

    if (!AtmosphereEnabled()) {

        return 0.0;

    }

    return 1.0 - smoothstep(3.0, 6.0, length(PlanetRelative(worldPosition)) / TopRadius());

}

// Share of a clear sky's light that still arrives in a total eclipse (a few lux against about 15 klux): the horizon band, lit beyond the shadow and reddened on its way in.
const vec3 EclipseHorizonGlow = vec3(0.0012, 0.0008, 0.00045);

// Skylight left at a point under an eclipse: the sky overhead follows the shadow there, while in air the horizon still glows.
vec3 EclipseSkylight(vec3 worldPosition) {

    vec3 local = EclipseLight(worldPosition);

    return local + (1.0 - local) * EclipseHorizonGlow * AtmosphereWeight(worldPosition);

}

// Whether a body sits close enough to the sun, seen from the camera, that its shadow could cross a long view ray.
bool EclipseNear() {

    float sunRadius = acos(frame.sunDirection.w);

    for (int i = 0; i < 2; i++) {

        vec4 occluder = frame.occluders[i];
        float distance = length(occluder.xyz);

        if (occluder.w <= 0.0 || distance < occluder.w * 1.02) {

            continue;

        }

        // A ray a thousand kilometres long sees the body shift by about that much over its distance.
        float margin = 1.0e6 / distance;

        if (acos(clamp(dot(occluder.xyz / distance, frame.sunDirection.xyz), -1.0, 1.0)) < asin(occluder.w / distance) + sunRadius + margin) {

            return true;

        }

    }

    return false;

}

// Per channel, the share of the light scattered towards the camera along a view ray that came from sunlit air; origin is planet-relative.
vec3 EclipseSky(vec3 origin, vec3 direction) {

    const int Steps = 12;

    float near;
    float far;
    float span = RaySphere(origin, direction, TopRadius(), near, far) ? far : 0.0;

    if (HitsGround(origin, direction) && RaySphere(origin, direction, BottomRadius(), near, far) && near > 0.0) {

        span = near;

    }

    span = min(span, 1.0e6);

    vec3 depth = vec3(0.0);
    vec3 total = vec3(0.0);
    vec3 lit = vec3(0.0);
    float previous = 0.0;

    for (int i = 0; i < Steps; i++) {

        // Steps crowd towards the camera, where the air is densest along most rays.
        float t = span * pow((float(i) + 1.0) / float(Steps), 2.0);
        float dt = t - previous;
        vec3 p = origin + direction * (previous + dt * 0.5);
        Medium m = SampleMedium(length(p) - BottomRadius());
        vec3 weight = m.scattering * exp(-depth) * dt;

        total += weight;
        lit += weight * EclipseLight(p + frame.atmosphereCenter.xyz);
        depth += m.extinction * dt;
        previous = t;

    }

    vec3 share = lit / max(total, vec3(1e-20));

    // Light scattered more than once still reaches the shadowed sky overhead, faintly.
    return share + (1.0 - share) * EclipseHorizonGlow * 0.1;

}

// Light scattered in front of a surface from high above, marched per pixel with steps crowding towards the dense air below.
ScatteringResult MarchToSurface(vec3 origin, vec3 direction, float distance) {

    const int Samples = 24;

    ScatteringResult result;

    result.luminance = vec3(0.0);
    result.transmittance = vec3(1.0);

    float near;
    float far;

    if (!RaySphere(origin, direction, TopRadius(), near, far) || far < 0.0) {

        return result;

    }

    float start = max(near, 0.0);
    float span = min(distance, far) - start;

    if (span <= 0.0) {

        return result;

    }

    // From high above, the air over the surface below is what hazes it, whatever the weather under the camera.
    vec3 target = origin + direction * min(distance, far);
    vec3 world = target + frame.atmosphereCenter.xyz;
    vec3 up = normalize(target);
    Haze haze = HazeAt(world);

    // The tables were worked out over land. Not towards the horizon, where the haze has to meet a sky that knows no sea.
    float sea = SeaShare(world) * smoothstep(0.1, 0.35, -dot(direction, up));
    vec3 scattered = sea > 0.0 ? mix(vec3(1.0), SeaScattering(world, dot(up, frame.sunDirection.xyz)), sea) : vec3(1.0);

    haze.load = mix(1.0, SeaAerosol, sea);

    float cosTheta = dot(direction, frame.sunDirection.xyz);
    float rayleighPhase = RayleighPhase(cosTheta);
    float miePhase = MiePhase(cosTheta, haze);
    float previous = 0.0;
    vec3 lost = vec3(0.0);
    vec2 shadow = BodyShadow(origin, direction, frame.sunDirection.xyz);

    for (int i = 1; i <= Samples; i++) {

        float u = 1.0 - float(Samples - i) / float(Samples);
        float t = 1.0 - (1.0 - u) * (1.0 - u) * (1.0 - u);
        float t0 = start + previous * span;
        float t1 = start + t * span;
        float middle;
        float lit = LitShare(t0, t1, shadow, middle);

        vec3 p = origin + direction * (0.5 * (t0 + t1));
        vec3 eclipse = EclipseLight(p + frame.atmosphereCenter.xyz);

        ShadowedScatterStep(p, t1 - t0, origin + direction * middle, lit, frame.sunDirection.xyz, rayleighPhase, miePhase, dot(eclipse, vec3(1.0 / 3.0)), (eclipse + (1.0 - eclipse) * EclipseHorizonGlow) * scattered, haze, result, lost);

        previous = t;

    }

    return result;

}

// MarchToSurface run once per block of pixels after the depth prepass (Rendering/SurfaceHaze.cs): rgb light, a distance in kilometres; and transmittance.
layout(set = 0, binding = 28) uniform sampler2D surfaceHaze;
layout(set = 0, binding = 29) uniform sampler2D surfaceHazeTransmittance;

// Render pixels per haze texel across; Rendering/SurfaceHaze.cs matches.
const int SurfaceHazeScale = 4;

// The haze in front of a surface pixel from the blocks round it whose distance matches its own, bilinear among those. Haze changes slowly with distance where the eye looks down, so a few percent apart still agree; where none match, as along a silhouette or the grazing rows at the horizon, the pixel marches for itself.
bool SurfaceHazeAt(vec2 fragCoord, float distance, out ScatteringResult result) {

    result.luminance = vec3(0.0);
    result.transmittance = vec3(1.0);

    vec2 t = (fragCoord - (float(SurfaceHazeScale / 2) - 0.5)) / float(SurfaceHazeScale);
    vec2 base = floor(t);
    vec2 f = t - base;
    ivec2 size = textureSize(surfaceHaze, 0);
    vec3 light = vec3(0.0);
    vec3 transmittance = vec3(0.0);
    float total = 0.0;

    for (int k = 0; k < 4; k++) {

        ivec2 offset = ivec2(k & 1, k >> 1);
        ivec2 texel = clamp(ivec2(base) + offset, ivec2(0), size - 1);
        vec4 haze = texelFetch(surfaceHaze, texel, 0);
        float marched = haze.a * 1e3;
        vec2 share = mix(1.0 - f, f, vec2(offset));
        float match = marched > 0.0 ? 1.0 - smoothstep(0.03, 0.08, abs(distance - marched) / marched) : 0.0;
        float w = share.x * share.y * match;

        // Blocks whose ray met nothing hold no transmittance: whatever lies there may not even be a number.
        if (w <= 0.0) {

            continue;

        }

        light += haze.rgb * w;
        transmittance += texelFetch(surfaceHazeTransmittance, texel, 0).rgb * w;
        total += w;

    }

    if (total < 0.1) {

        return false;

    }

    result.luminance = light / total;
    result.transmittance = transmittance / total;

    return true;

}

vec3 FroxelAerialPerspective(vec3 radiance, float distance, vec2 fragCoord, float opacity) {

    float maxDistance = frame.aerialPerspective.x;
    float slices = frame.aerialPerspective.y;

    // Slice k ends at maxDistance * ((k + 1) / slices)^2, which puts its texel centre here.
    float depth = sqrt(distance / maxDistance) - 0.5 / slices;
    vec3 coord = vec3(fragCoord * frame.viewport.zw, max(depth, 0.5 / slices));
    vec4 ap = texture(aerialPerspective, coord);

    // Per channel, so distant ground and cloud redden through the haze instead of greying.
    vec3 transmittance = texture(aerialTransmittance, coord).rgb;

    float first = maxDistance / (slices * slices);
    float fade = clamp(distance / first, 0.0, 1.0);

    return radiance * mix(vec3(1.0), transmittance, fade) + ap.rgb * (fade * opacity) * frame.sunIlluminance.rgb;

}

vec3 NightIrradiance(vec3 p, vec3 n);

// Ground fog and rain haze, lit consistently within the local boundary layer so terrain, ocean, horizon sky, and distant clouds converge to one seamless horizon color.
vec3 ApplyFog(vec3 radiance, vec3 worldPosition, float opacity) {

    if (weather.fog.x <= 0.0 || !AtmosphereEnabled()) {

        return radiance;

    }

    vec3 camera = frame.cameraPosition.xyz;
    vec3 toTarget = worldPosition - camera;
    float dist = length(toTarget);
    float near;
    float far;

    // Lit where the ray meets the fog: beside a high camera the sun still shines over a night below.
    bool entered = RaySphere(PlanetRelative(camera), toTarget / max(dist, 1e-3), BottomRadius() + FogTop * max(weather.fog.y, 1.0), near, far);
    float reach = (entered ? max(near, 0.0) : 0.0) + 12000.0;

    vec3 clampedTarget = camera + toTarget * (min(dist, reach) / max(dist, 1e-3));
    vec3 lit = FogCentre(clampedTarget);
    vec3 up = normalize(PlanetRelative(lit));
    vec3 sky = AtmosphereIrradiance(lit, up) + NightIrradiance(lit, up);
    vec3 sun = SunIlluminanceAt(lit) * CloudShadow(lit, 0.85);

    return ApplyWeatherFog(radiance, worldPosition, opacity, sky, sun);

}

// The moon lights the air before far things as it does the sky behind them, or they would stand black against it.
vec3 MoonHaze(vec3 offset, float distance) {

    vec3 origin = PlanetRelative(frame.cameraPosition.xyz);

    if (distance < 1000.0 || dot(normalize(origin), frame.sunDirection.xyz) >= 0.1 || dot(weather.moonIlluminance.rgb, vec3(1.0)) <= 0.0) {

        return vec3(0.0);

    }

    // The same steps as the sky takes in background.frag, so that the two meet.
    return IntegrateScattering(origin, offset / distance, weather.moonDirection.xyz, 10, distance, CameraHaze()).luminance * weather.moonIlluminance.rgb * smoothstep(1000.0, 4000.0, distance);

}

// Aerial perspective between the camera and a surface; radiance is before exposure. aerialPerspective.w picks the method.
// What floats well above the ground is not grounded: near the limb the last few percent of the way down hold most of the haze.
vec3 ApplyAerialPerspective(vec3 radiance, vec3 worldPosition, vec2 fragCoord, float opacity, bool grounded) {

    if (!AtmosphereEnabled() || frame.aerialPerspective.z < 0.5) {

        return radiance;

    }

    vec3 offset = worldPosition - frame.cameraPosition.xyz;
    float distance = length(offset);
    // The haze volume's cells along the horizon end at the sea a few kilometres off, and hold next to none of the haze before a far cloud.
    float marched = grounded ? frame.aerialPerspective.w : max(frame.aerialPerspective.w, smoothstep(15000.0, 35000.0, distance));

    vec3 froxel = marched < 1.0 ? FroxelAerialPerspective(radiance, distance, fragCoord, opacity) : radiance;
    vec3 moon = MoonHaze(offset, distance) * opacity;

    if (marched <= 0.0) {

        return ApplyFog(froxel + moon, worldPosition, opacity);

    }

    ScatteringResult r;

    if (!grounded || !SurfaceHazeAt(fragCoord, distance, r)) {

        r = MarchToSurface(PlanetRelative(frame.cameraPosition.xyz), offset / max(distance, 1e-5), distance);

    }
    // Seen from above, the air over bright cloud scatters the light of the cloud all round as well, which keeps far cloud white.
    float filled = grounded ? 0.0 : 0.4 * smoothstep(8000.0, 40000.0, length(PlanetRelative(frame.cameraPosition.xyz)) - BottomRadius());
    vec3 direct = radiance * mix(r.transmittance, vec3(1.0), filled * sqrt(r.transmittance.g)) + r.luminance * opacity * frame.sunIlluminance.rgb;

    return ApplyFog(mix(froxel, direct, marched) + moon, worldPosition, opacity);

}

vec3 ApplyAerialPerspective(vec3 radiance, vec3 worldPosition, vec2 fragCoord, float opacity) {

    return ApplyAerialPerspective(radiance, worldPosition, fragCoord, opacity, true);

}

vec3 ApplyAerialPerspective(vec3 radiance, vec3 worldPosition, vec2 fragCoord) {

    return ApplyAerialPerspective(radiance, worldPosition, fragCoord, 1.0);

}
