#version 450

#include "common.glsl"
#include "ocean.glsl"
#include "shore.glsl"

layout(location = 0) out vec2 vCorner;
layout(location = 1) out vec4 vLight;
layout(location = 2) out float vRange;
layout(location = 3) flat out float vSeed;
layout(location = 4) flat out float vSize;

// Must match SprayPass.Side.
const int Side = 72;
const float Cell = 4.0;
const float Life = 1.6;

const vec2 Corners[6] = vec2[](vec2(-1.0, -1.0), vec2(1.0, -1.0), vec2(1.0, 1.0), vec2(-1.0, -1.0), vec2(1.0, 1.0), vec2(-1.0, 1.0));

// Droplets torn off breaking crests and thrown up where waves hit rock. Each cell of sea round the eye sends up a puff whenever a crest breaks in it.
void main() {

    gl_Position = vec4(2.0, 2.0, 2.0, 1.0);
    vCorner = Corners[gl_VertexIndex];
    vLight = vec4(0.0);
    vRange = 0.0;
    vSeed = 0.0;
    vSize = 1.0;

    vec2 anchor = AnchoredPlane(vec2(0.0));
    vec2 eye = WavePlane(frame.cameraPosition.xyz);
    ivec2 cell = ivec2(floor((eye + anchor) / Cell)) + ivec2(gl_InstanceIndex % Side, gl_InstanceIndex / Side) - Side / 2;

    float random = ShoreHash2(cell);
    float time = frame.exposure.w + random * Life;
    float round = floor(time / Life);
    float age = time - round * Life;
    float born = frame.exposure.w - age;

    vec2 other = vec2(ShoreHash2(cell + ivec2(int(round) * 17, 91)), ShoreHash2(cell + ivec2(53, int(round) * 29)));
    vec2 plane = (vec2(cell) + other) * Cell - anchor;
    vec4 bed = ShoreBed(plane);

    if (bed.z > ShoreZoneReach || bed.z < -6.0 || bed.w < 0.05) {

        return;

    }

    ShoreLie lie = ShoreLieAt(plane);
    ShoreGeometry g = ShoreGeometryFrom(lie);

    vec3 east = frame.waves[0].xyz;
    vec3 north = frame.waves[1].xyz;
    vec3 up = frame.waves[7].xyz;
    float wind = OceanWind(OceanBodyDirection(up));
    float swell = ShoreSwell(wind) * mix(0.3, 1.0, bed.w);

    ShoreWaves waves = ShoreWavesAt(plane + anchor, bed, max(bed.x, 0.0), lie, g, wind, born, 0.4);

    float strike = 0.0;

    if (g.cliff > 0.1 && bed.z < 8.0) {

        float omega = 6.2831853 / ShorePeriods.x;
        float k;
        float turns = (omega * born + ShorePhase(0.0, omega, k)) / 6.2831853 + lie.lead.x + ShoreSeeds.x;

        strike = g.cliff * min(lie.gains.x, 1.0) * smoothstep(0.2, 0.0, fract(turns));

    }

    float strength = max(smoothstep(0.35, 0.8, waves.roller), strike);

    if (strength * (0.35 + 0.05 * wind + strike) < 0.05 + 0.35 * other.x) {

        return;

    }

    swell *= clamp(lie.gains.x, 0.3, 1.3);

    // Thrown up about as high as the wave could fall, then carried off by the wind while the drops drain out of it.
    float launch = sqrt(2.0 * ShoreGravity * swell) * mix(0.35, 0.95, strike) * (0.6 + 0.6 * other.y);
    float drag = 1.0 - exp(-1.5 * age);
    vec3 shoreward = east * g.shoreDir.x + north * g.shoreDir.y;
    vec3 air = WeatherWind();
    vec3 centre = frame.cameraPosition.xyz + east * (plane.x - eye.x + waves.shift.x) + north * (plane.y - eye.y + waves.shift.z);

    centre += up * (waves.shift.y - frame.waves[7].w + launch * age - 0.35 * ShoreGravity * age * age);
    centre += shoreward * (mix(2.5, 0.3, strike) * age) + (air - up * dot(air, up)) * (age - drag / 1.5);

    float size = swell * mix(0.4, 0.65, strike) * (0.5 + 1.6 * sqrt(age / Life)) * (0.7 + 0.6 * random);
    vec3 toEye = centre - frame.cameraPosition.xyz;

    vRange = length(toEye);

    vec3 forward = toEye / max(vRange, 1e-3);
    vec3 right = normalize(cross(forward, up));
    vec3 above = cross(right, forward);

    float near = smoothstep(0.5, 2.0, vRange / size) * (1.0 - smoothstep(0.7, 1.0, 2.0 * vRange / (float(Side) * Cell)));
    float fade = smoothstep(0.0, 0.12, age / Life) * (1.0 - smoothstep(0.35, 1.0, age / Life));

    vec3 sun = SunIlluminanceAt(centre) * CloudShadow(centre);
    float ahead = max(dot(forward, frame.sunDirection.xyz), 0.0);

    vLight.rgb = AtmosphereIrradiance(centre, up) / PI + sun * (0.12 + 0.35 * pow(ahead, 6.0));
    vLight.a = 0.34 * strength * near * fade;
    vSeed = random * 37.0 + round;
    vSize = size;

    gl_Position = frame.viewProjection * vec4(centre + (right * vCorner.x + above * vCorner.y) * size, 1.0);

}
