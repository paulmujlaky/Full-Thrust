// Atmospheric scattering after Hillaire 2020; positions are metres relative to the planet centre.

const vec2 TransmittanceLutSize = vec2(256.0, 64.0);
const vec2 MultiScatterLutSize = vec2(32.0, 32.0);
const vec2 SkyViewLutSize = vec2(192.0, 108.0);
const vec2 IrradianceLutSize = vec2(64.0, 16.0);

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

vec4 WeatherSystems(vec3 body);
float CloudShadow(vec3 worldPosition, float footprint);
float CloudShadow(vec3 worldPosition);
vec3 QuaternionRotate(vec4 q, vec3 v);

// The boundary layer's aerosol at one place and hour.
struct Haze {

    // Hygroscopic growth of its scattering (Hanel 1976), one at the climatological humidity.
    float growth;

    // 1 lets the layer deepen through the day and settle at night; 0 holds the daily mean, for the static tables.
    float diurnal;

};

Haze MeanHaze() {

    return Haze(1.0, 0.0);

}

// Relative humidity of the air mass round the camera, from the mean cover within tens of kilometres; fog and rain raise it.
float Humidity() {

    return frame.cloudShell.w <= 0.0 ? 0.7 : max(clamp(0.45 + 0.42 * sqrt(weather.nearby.y), 0.35, 0.85), weather.fog.z);

}

// One haze a frame for every table and ray: sky and ground then agree at the horizon, and it drifts only as the camera crosses air masses.
Haze CameraHaze() {

    // Scattering grows as (1 - RH)^-gamma with gamma near one half, normalised to one at 70 % humidity.
    float growth = pow((1.0 - Humidity()) / 0.3, -0.5);

    // From above the weather a view takes in many air masses, so the haze goes to its mean.
    float altitude = length(frame.cameraPosition.xyz - frame.atmosphereCenter.xyz) - frame.atmosphereCenter.w;

    return Haze(mix(growth, 1.0, smoothstep(2.0 * frame.rayleighScattering.w, frame.atmosphereShape.x - frame.atmosphereCenter.w, altitude)), 1.0);

}

// sunCos is the sun's elevation cosine at the sample, which sets how deep the mixed layer has grown.
Medium SampleMedium(float height, float sunCos, Haze haze) {

    height = max(height, 0.0);

    float rayleighDensity = exp(-height / frame.rayleighScattering.w);

    // The mixed layer (groundAlbedo.w deep on average) is shallow at dawn and grows through the day; a shallow layer packs much the same aerosol nearer the ground.
    float depth = max(frame.groundAlbedo.w, 1.0) * mix(1.0, mix(0.4, 1.3, smoothstep(-0.05, 0.6, sunCos)), haze.diurnal);
    float packed = pow(max(frame.groundAlbedo.w, 1.0) / depth, 0.6);

    // Extra boundary-layer aerosol (mieExtinction.w times sea level) thins out over the top half of the layer.
    float background = exp(-height / frame.mieScattering.w);
    float boundary = frame.mieExtinction.w * packed * (1.0 - smoothstep(0.5, 1.0, height / depth));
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
    float c = dot(origin, origin) - radius * radius;
    float discriminant = b * b - c;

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

vec3 MultipleScattering(float radius, float sunZenithCos) {

    vec2 uv = clamp(vec2(sunZenithCos * 0.5 + 0.5, (radius - BottomRadius()) / (TopRadius() - BottomRadius())), 0.0, 1.0);

    return texture(multiScatterLut, vec2(UnitToSubUv(uv.x, MultiScatterLutSize.x), UnitToSubUv(uv.y, MultiScatterLutSize.y))).rgb;

}

vec2 IrradianceUv(float radius, float sunZenithCos) {

    vec2 uv = clamp(vec2(sunZenithCos * 0.5 + 0.5, (radius - BottomRadius()) / (TopRadius() - BottomRadius())), 0.0, 1.0);

    return vec2(UnitToSubUv(uv.x, IrradianceLutSize.x), UnitToSubUv(uv.y, IrradianceLutSize.y));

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

// One segment added to a running integral: visibility dims direct sun (what it removes goes to lost), skylight the multiply scattered light an eclipse takes.
void ShadowedScatterStep(vec3 p, float dt, vec3 sunDirection, float rayleighPhase, float miePhase, float visibility, vec3 skylight, Haze haze, inout ScatteringResult result, inout vec3 lost) {

    float r = length(p);
    float sunCos = dot(sunDirection, p / r);

    Medium m = SampleMedium(r - BottomRadius(), sunCos, haze);
    vec3 stepTransmittance = exp(-m.extinction * dt);
    vec3 weight = result.transmittance * (1.0 - stepTransmittance) / max(m.extinction, vec3(1e-12));

    vec3 single = Transmittance(r, sunCos) * SunVisibility(r, sunCos) * (m.rayleighScattering * rayleighPhase + m.mieScattering * miePhase);

    result.luminance += weight * (single * visibility + MultipleScattering(r, sunCos) * m.scattering * skylight);
    result.transmittance *= stepTransmittance;
    lost += weight * single * (1.0 - visibility);

}

void ScatterStep(vec3 p, float dt, vec3 sunDirection, float rayleighPhase, float miePhase, Haze haze, inout ScatteringResult result) {

    vec3 lost = vec3(0.0);

    ShadowedScatterStep(p, dt, sunDirection, rayleighPhase, miePhase, 1.0, vec3(1.0), haze, result, lost);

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

    if (RaySphere(origin, direction, BottomRadius(), groundNear, groundFar) && groundNear > 0.0) {

        end = min(end, groundNear);

    }

    end = min(end, maxDistance);

    if (end <= start) {

        return result;

    }

    float cosTheta = dot(direction, sunDirection);
    float rayleighPhase = RayleighPhase(cosTheta);
    float miePhase = MiePhase(cosTheta, haze);
    float dt = (end - start) / float(samples);

    for (int i = 0; i < samples; i++) {

        ScatterStep(origin + direction * (start + (float(i) + 0.3) * dt), dt, sunDirection, rayleighPhase, miePhase, haze, result);

    }

    return result;

}

ScatteringResult IntegrateScattering(vec3 origin, vec3 direction, vec3 sunDirection, int samples, float maxDistance) {

    return IntegrateScattering(origin, direction, sunDirection, samples, maxDistance, MeanHaze());

}

// Zenith angle where the sky starts: straight up inside the air, the atmosphere's limb from outside it, so the table spends no rows on empty space.
float SkyViewStart(float viewHeight) {

    return viewHeight > TopRadius() ? PI - asin(TopRadius() / viewHeight) : 0.0;

}

// Hillaire's sky-view mapping: latitude packed towards the horizon, azimuth relative to the sun.
vec2 SkyViewUv(bool groundHit, float viewZenithCos, float lightViewCos, float viewHeight) {

    float horizon = sqrt(max(viewHeight * viewHeight - BottomRadius() * BottomRadius(), 0.0));
    float beta = acos(clamp(horizon / viewHeight, -1.0, 1.0));
    float zenithHorizonAngle = PI - beta;
    float zenith = acos(clamp(viewZenithCos, -1.0, 1.0));
    float start = SkyViewStart(viewHeight);

    vec2 uv;

    if (!groundHit) {

        float coord = 1.0 - sqrt(clamp(1.0 - (zenith - start) / (zenithHorizonAngle - start), 0.0, 1.0));

        uv.y = coord * 0.5;

    } else {

        float coord = sqrt(max((zenith - zenithHorizonAngle) / beta, 0.0));

        uv.y = coord * 0.5 + 0.5;

    }

    uv.x = sqrt(clamp(-lightViewCos * 0.5 + 0.5, 0.0, 1.0));

    return vec2(UnitToSubUv(uv.x, SkyViewLutSize.x), UnitToSubUv(uv.y, SkyViewLutSize.y));

}

void SkyViewParams(vec2 uv, float viewHeight, out float viewZenithCos, out float lightViewCos) {

    float horizon = sqrt(max(viewHeight * viewHeight - BottomRadius() * BottomRadius(), 0.0));
    float beta = acos(clamp(horizon / viewHeight, -1.0, 1.0));
    float zenithHorizonAngle = PI - beta;
    float zenith;

    if (uv.y < 0.5) {

        float coord = 1.0 - uv.y * 2.0;

        zenith = mix(zenithHorizonAngle, SkyViewStart(viewHeight), coord * coord);

    } else {

        float coord = uv.y * 2.0 - 1.0;

        zenith = zenithHorizonAngle + beta * coord * coord;

    }

    viewZenithCos = cos(zenith);
    lightViewCos = -(uv.x * uv.x * 2.0 - 1.0);

}

// Sky luminance per unit sun illuminance from the sky-view LUT, for a camera at any height.
vec3 SkyViewLuminance(vec3 origin, vec3 direction, vec3 sunDirection) {

    float viewHeight = length(origin);
    vec3 up = origin / viewHeight;
    float viewZenithCos = dot(direction, up);

    vec3 sunFlat = sunDirection - up * dot(sunDirection, up);
    vec3 viewFlat = direction - up * viewZenithCos;
    float lightViewCos = dot(normalize(sunFlat + vec3(1e-7)), normalize(viewFlat + vec3(1e-7)));

    return texture(skyViewLut, SkyViewUv(HitsGround(origin, direction), viewZenithCos, lightViewCos, viewHeight)).rgb;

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

        float bodyRadius = asin(occluder.w / distance);
        float separation = 2.0 * asin(min(length(toBody / distance - frame.sunDirection.xyz) * 0.5, 1.0));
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

// Sky light above and light reflected by the ground below, blended by how much the normal faces up.
vec3 AtmosphereIrradiance(vec3 worldPosition, vec3 n) {

    vec3 p = PlanetRelative(worldPosition);
    float r = length(p);
    vec3 up = p / r;
    float sunCos = dot(up, frame.sunDirection.xyz);
    vec3 sun = frame.sunIlluminance.rgb;

    vec3 sky = texture(irradianceLut, IrradianceUv(r, sunCos)).rgb * sun;
    vec3 groundSky = texture(irradianceLut, IrradianceUv(BottomRadius(), sunCos)).rgb * sun;
    vec3 groundSun = Transmittance(BottomRadius(), sunCos) * SunVisibility(BottomRadius(), sunCos) * max(sunCos, 0.0) * sun;

    float view = BottomRadius() / max(r, BottomRadius());
    vec3 albedo = frame.groundAlbedo.rgb;

    // Under a deck the sky dims and greys; above it the deck itself is a bright floor.
    if (frame.cloudShell.w > 0.0) {

        vec3 relative = worldPosition - frame.cloudShell.xyz;
        float shell = length(relative);
        vec4 systems = WeatherSystems(QuaternionRotate(frame.cloudRotation, relative));
        float under = 1.0 - smoothstep(frame.cloudShell.w, mix(frame.cloudShell.w, frame.cloudWeather.x, 0.5), shell);
        vec3 direct = Transmittance(r, sunCos) * SunVisibility(r, sunCos) * max(sunCos, 0.0) * sun;

        sky = OvercastSky(sky, direct, systems, under);
        groundSky = OvercastSky(groundSky, groundSun, systems, under);
        groundSun *= 1.0 - OvercastAmount(systems) * under;
        albedo = mix(albedo, vec3(0.72), systems.a * frame.cloudWeather.y * (1.0 - under));

    }

    vec3 below = (groundSun + groundSky) * albedo * view * view;
    float t = dot(n, up) * 0.5 + 0.5;

    return sky * t + below * (1.0 - t);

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

// Froxel slices start where a view ray first dips into the dense air, within two Rayleigh scale heights of the ground, and lengthen geometrically from there: the same slices serve from the ground and from orbit.
const float AerialCurve = 7.0;

float AerialStart(vec3 origin, vec3 direction) {

    float near;
    float far;
    bool hit = RaySphere(origin, direction, BottomRadius() + 2.0 * frame.rayleighScattering.w, near, far);

    // A ray that misses the dense air starts at its lowest point, which is where one that grazes it starts too.
    return max(hit ? near : -dot(origin, direction), 0.0);

}

// Distance past the start at which slice k of the froxels ends.
float AerialSliceEnd(float k) {

    return frame.aerialPerspective.x * (exp(AerialCurve * k / (frame.aerialPerspective.y - 1.0)) - 1.0) / (exp(AerialCurve) - 1.0);

}

vec3 FroxelAerialPerspective(vec3 radiance, vec3 direction, float distance, vec2 fragCoord, float opacity) {

    float slices = frame.aerialPerspective.y;
    float start = AerialStart(PlanetRelative(frame.cameraPosition.xyz), direction);
    float past = max(distance - start, 0.0);
    float k = log(1.0 + past / frame.aerialPerspective.x * (exp(AerialCurve) - 1.0)) / AerialCurve * (slices - 1.0);
    vec3 coord = vec3(fragCoord * frame.viewport.zw, (k + 0.5) / slices);

    // Short of the start only the thin high air lies behind, which the first slice holds.
    float fade = min(distance / max(start, 1e-3), 1.0);

    // Transmittance per channel, so distant ground and cloud redden through the haze instead of greying.
    return radiance * mix(vec3(1.0), texture(aerialTransmittance, coord).rgb, fade) + texture(aerialPerspective, coord).rgb * (fade * opacity) * frame.sunIlluminance.rgb;

}

// Ground fog and rain haze around the camera, lit by the camera's own sky and the sunlight its clouds let through.
vec3 ApplyFog(vec3 radiance, vec3 worldPosition, float opacity) {

    if (weather.fog.x <= 0.0 || !AtmosphereEnabled()) {

        return radiance;

    }

    vec3 camera = frame.cameraPosition.xyz;
    vec3 up = normalize(PlanetRelative(camera));
    vec3 sky = AtmosphereIrradiance(camera, up);
    vec3 sun = SunIlluminanceAt(camera) * CloudShadow(camera);

    return ApplyWeatherFog(radiance, worldPosition, opacity, sky, sun);

}

// Aerial perspective between the camera and a surface; radiance is before exposure.
vec3 ApplyAerialPerspective(vec3 radiance, vec3 worldPosition, vec2 fragCoord, float opacity) {

    if (!AtmosphereEnabled() || frame.aerialPerspective.z < 0.5) {

        return radiance;

    }

    vec3 offset = worldPosition - frame.cameraPosition.xyz;
    float distance = length(offset);

    return ApplyFog(FroxelAerialPerspective(radiance, offset / max(distance, 1e-5), distance, fragCoord, opacity), worldPosition, opacity);

}

vec3 ApplyAerialPerspective(vec3 radiance, vec3 worldPosition, vec2 fragCoord) {

    return ApplyAerialPerspective(radiance, worldPosition, fragCoord, 1.0);

}
