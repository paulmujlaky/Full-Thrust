#version 450

#include "common.glsl"
#include "ocean.glsl"
#include "ocean_surface.glsl"
#include "shore.glsl"
#include "scars.glsl"

layout(location = 0) out vec3 vWorld;
layout(location = 1) out vec2 vPlane;
layout(location = 2) out vec3 vUp;
layout(location = 3) out float vSag;
layout(location = 4) out vec4 vClip;
layout(location = 5) out vec4 vPreviousClip;

// A vertex is raised no more than this share of its range to meet the curved sea between rows, so the lift stays under a pixel.
const float SagShare = 5e-4;

// Where the grid's ray through ndc meets the sea-level sphere, relative to the camera: rays at or above the horizon stop where it lies in their azimuth.
vec3 SeaOffset(vec2 ndc, vec3 up, float height, float radius) {

    vec3 ray = ViewDirection(ndc);
    float mu = dot(ray, up);
    float reach = height * (2.0 * radius + height);
    float dip = -sqrt(reach) / (radius + height);

    if (mu > dip) {

        vec3 sideways = ray - up * mu;

        sideways = dot(sideways, sideways) > 1e-10 ? normalize(sideways) : normalize(cross(up, vec3(0.0, 0.0, 1.0)));
        ray = sideways * sqrt(1.0 - dip * dip) + up * dip;
        mu = dip;

    }

    // The nearer root, in a form that keeps its precision a metre above the sea or from orbit.
    float b = (radius + height) * mu;

    return ray * (reach / max(-b + sqrt(max(b * b - reach, 0.0)), 1e-6));

}

void main() {

    ivec2 cells = ivec2(ocean.grid.xy) - 1;
    ivec2 vertex = ivec2(gl_VertexIndex % (cells.x + 1), gl_VertexIndex / (cells.x + 1));
    vec3 up = frame.waves[7].xyz;
    float height = max(frame.waves[7].w, 0.05);
    float radius = frame.waves[8].x;

    float margin = OceanGridMargin();
    vec2 step = 2.0 * (1.0 + margin) / vec2(cells);
    vec2 ndc = (vec2(vertex) / vec2(cells) * 2.0 - 1.0) * (1.0 + margin);
    vec3 offset = SeaOffset(ndc, up, height, radius);
    float range = length(offset);
    vec3 ray = offset / range;
    vec3 local = normalize(offset + up * (radius + height));
    vec3 world = frame.cameraPosition.xyz + offset;
    vec2 plane = WavePlane(world);

    // Metres between grid vertices here: across the view, and along it as it grazes the sea.
    float across = range * step.x / frame.projection[0][0];
    float spacing = across * inversesqrt(max(-dot(ray, local), 0.02));

    // Flat chords between rows sag under the curved sea by a chord squared over 8R, tens of metres where rows near the horizon lie kilometres apart. Raised by the longer of its two chords' sag, every chord's middle meets the sea and no floor shows through.
    float below = distance(offset, SeaOffset(ndc - vec2(0.0, step.y), up, height, radius));
    float above = distance(offset, SeaOffset(ndc + vec2(0.0, step.y), up, height, radius));
    float chord = max(below, above);
    float sag = min(chord * chord / (8.0 * radius), range * SagShare);

    vec3 bodyUp = OceanBodyDirection(local);
    float wind = OceanWind(bodyUp);
    WaveLayout waves = LayWaves(plane, wind, 1.0);
    vec4 bed = Bathymetry(plane);
    vec4 gains = DepthGains(bed.x, bed.w);

    vec3 shift;
    vec3 before;

    WaveDisplacement(waves, plane, spacing, gains, shift, before);

    if (bed.z < ShoreZoneReach && bed.z > -12.0 && bed.w > 0.02 && bed.x < ShoreHandover * 1.2) {

        ShoreLie lie = ShoreLieAt(plane);
        ShoreGeometry g = ShoreGeometryFrom(lie);
        float now = frame.exposure.w;

        shift += ShoreDisplacement(plane, bed, lie, g, wind, now, spacing);
        before += ShoreDisplacement(plane, bed, lie, g, wind, now - frame.exposure.z, spacing);

        // Troughs never drain the shallows to bare sand.
        float least = -0.15 * max(bed.x, 0.0);
        float shoal = smoothstep(2.5, 0.8, bed.x);

        shift.y = mix(shift.y, max(shift.y, least), shoal);
        before.y = mix(before.y, max(before.y, least), shoal);

        // Breaking waves push the water up against the shore.
        float setup = 0.05 * ShoreSwell(wind) * bed.w * min(lie.gains.x, 1.0) * smoothstep(1.5, 0.0, bed.x);

        shift.y += setup;
        before.y += setup;

    }

    if (ScarCount() > 0) {

        float swell = ScarSwell(world).x * smoothstep(0.5, 3.0, max(bed.x, 0.0));

        shift.y += swell;
        before.y += swell;

    }

    float lift = shift.y + sag;
    float lifted = before.y + sag;

    vec3 east = frame.waves[0].xyz;
    vec3 north = frame.waves[1].xyz;
    vec3 position = world + east * shift.x + north * shift.z + local * lift;
    vec3 previous = world + east * before.x + north * before.z + local * lifted;

    gl_Position = frame.viewProjection * vec4(position, 1.0);

    vWorld = position;
    vPlane = plane;
    vUp = local;
    vSag = sag;
    vClip = frame.unjitteredViewProjection * vec4(position, 1.0);
    vPreviousClip = frame.previousViewProjection * vec4(PreviousTerrainPosition(OceanSlot(), previous), 1.0);

}
