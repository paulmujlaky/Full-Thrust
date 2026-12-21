// Hemi-octahedral impostor frames. Mirrors ImpostorBaker.cs.

const float ImpostorGrid = 8.0;

// Frame coordinates in [0, 1] for a direction above the horizon (y up).
vec2 HemiOctEncode(vec3 d) {

    d.y = max(d.y, 0.0);
    d /= abs(d.x) + abs(d.y) + abs(d.z);

    return vec2(d.x + d.z, d.x - d.z) * 0.5 + 0.5;

}

vec3 HemiOctDecode(vec2 uv) {

    vec2 o = uv * 2.0 - 1.0;
    vec3 d = vec3(o.x + o.y, 0.0, o.x - o.y) * 0.5;

    d.y = 1.0 - abs(d.x) - abs(d.z);

    return normalize(d);

}

// Axes of the plane facing a direction; the bake camera and the billboard share them.
void FacingAxes(vec3 d, out vec3 right, out vec3 up) {

    vec3 r = cross(vec3(0.0, 1.0, 0.0), d);

    right = dot(r, r) > 1e-6 ? normalize(r) : vec3(1.0, 0.0, 0.0);
    up = cross(d, right);

}

vec3 FrameDirection(vec2 frame) {

    return HemiOctDecode(frame / (ImpostorGrid - 1.0));

}
