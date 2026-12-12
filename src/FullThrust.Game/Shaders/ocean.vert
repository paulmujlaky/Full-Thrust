#version 450

#include "common.glsl"
#include "ocean.glsl"
#include "ocean_surface.glsl"

layout(location = 0) out vec3 vWorld;
layout(location = 1) out vec2 vPlane;
layout(location = 2) out vec3 vUp;
layout(location = 3) out vec4 vGains;
layout(location = 4) out vec4 vClip;
layout(location = 5) out vec4 vPreviousClip;

void main() {

    ivec2 cells = ivec2(ocean.grid.xy) - 1;
    ivec2 vertex = ivec2(gl_VertexIndex % (cells.x + 1), gl_VertexIndex / (cells.x + 1));
    vec3 up = frame.waves[7].xyz;
    float height = max(frame.waves[7].w, 0.05);
    float radius = frame.waves[8].x;

    // Waves near a low camera shove and rear the grid in from the screen's edges, so it reaches further out over a bigger sea (significant height after Pierson and Moskowitz, plus the swell).
    float sea = 0.022 * frame.waves[8].y * frame.waves[8].y + 1.0;
    float margin = ocean.grid.z + min(sea / height, 1.0);
    vec2 ndc = (vec2(vertex) / vec2(cells) * 2.0 - 1.0) * (1.0 + margin);
    vec3 ray = ViewDirection(ndc);
    float mu = dot(ray, up);

    // The view dips to the horizon by this cosine; rays at or above it stop where the horizon lies in their azimuth.
    float reach = height * (2.0 * radius + height);
    float dip = -sqrt(reach) / (radius + height);

    if (mu > dip) {

        vec3 sideways = ray - up * mu;

        sideways = dot(sideways, sideways) > 1e-10 ? normalize(sideways) : normalize(cross(up, vec3(0.0, 0.0, 1.0)));
        ray = sideways * sqrt(1.0 - dip * dip) + up * dip;
        mu = dip;

    }

    // The nearer root of the ray against the sea-level sphere, in a form that keeps its precision a metre above the sea or from orbit.
    float b = (radius + height) * mu;
    float range = reach / max(-b + sqrt(max(b * b - reach, 0.0)), 1e-6);
    vec3 offset = ray * range;
    vec3 local = normalize(offset + up * (radius + height));
    vec3 world = frame.cameraPosition.xyz + offset;
    vec2 plane = WavePlane(world);

    // Metres between grid vertices here: across the view, and stretched along it as it grazes the sea.
    float across = range * 2.0 * (1.0 + margin) / float(cells.x) / frame.projection[0][0];
    float spacing = across * inversesqrt(max(-dot(ray, local), 0.02));

    vec3 bodyUp = OceanBodyDirection(local);
    float wind = OceanWind(bodyUp);
    WaveLayout waves = LayWaves(plane, wind, 1.0);
    vec4 bed = Bathymetry(plane);
    vec4 gains = DepthGains(bed.x, bed.w);

    vec3 shift = WaveDisplacement(waves, plane, spacing, gains, DisplacementLayer);
    vec3 before = WaveDisplacement(waves, plane, spacing, gains, PreviousLayer);
    vec3 east = frame.waves[0].xyz;
    vec3 north = frame.waves[1].xyz;
    // Breakers lift the shallows of an open shore as their foam runs over them.
    vec2 absolute = plane + vec2(frame.waves[0].w, frame.waves[1].w);
    vec3 anchored = vec3(absolute.x, 0.0, absolute.y);
    float surf = BathymetrySea(bed) * SurfHeight(bed.z, bed.x, bed.w, anchored, frame.exposure.w, wind);
    float surfBefore = BathymetrySea(bed) * SurfHeight(bed.z, bed.x, bed.w, anchored, frame.exposure.w - frame.exposure.z, wind);

    vec3 position = world + east * shift.x + north * shift.z + local * (shift.y + surf);
    vec3 previous = world + east * before.x + north * before.z + local * (before.y + surfBefore);

    gl_Position = frame.viewProjection * vec4(position, 1.0);

    vWorld = position;
    vPlane = plane;
    vUp = local;
    vGains = gains;
    vClip = frame.unjitteredViewProjection * vec4(position, 1.0);
    vPreviousClip = frame.previousViewProjection * vec4(PreviousTerrainPosition(OceanSlot(), previous), 1.0);

}
