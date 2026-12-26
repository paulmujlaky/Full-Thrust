// Mirrors ClothSkin.
const int CLOTH_MARKER = 1 << 29;

// A canopy as the air and its neighbours shape it, from ClothSkin: ripples run round and up it, whatever presses on a side flattens that, and unloaded it falls into folds.
// In the model's own frame, with its lines meeting at the origin and the cloth half a metre from the middle.
vec3 Cloth(vec3 p, ivec3 skin) {

    float reach = length(p.xz);

    if (reach < 1e-4) {

        return p;

    }

    float time = float(skin.x & 4095) / 4096.0 * 6.2831853;
    float flutter = float((skin.x >> 12) & 1023) / 1023.0;
    float limp = float((skin.x >> 22) & 511) / 511.0;
    float pressed = float(skin.y & 1023) / 1023.0;
    float toward = float((skin.y >> 10) & 1023) / 1023.0 * 6.2831853;
    float seed = float((skin.y >> 20) & 1023) / 1023.0 * 6.2831853;

    float around = atan(p.z, p.x) + seed;
    float cloth = smoothstep(0.02, 0.42, reach);

    // Whole numbers of waves round it and in a turn of the clock, so that neither shows a seam.
    float waves = 0.50 * sin(3.0 * around + 13.0 * time) + 0.32 * sin(7.0 * around - 41.0 * time + p.y * 9.0) + 0.18 * sin(16.0 * around + 67.0 * time - p.y * 17.0);
    float heave = sin(2.0 * around - 9.0 * time);

    p.xz *= 1.0 + waves * flutter * 0.16 * cloth;
    p.y += (heave * 0.020 + waves * 0.010) * flutter * cloth;

    vec2 way = vec2(cos(toward), sin(toward));
    float along = dot(p.xz, way);
    float limit = 0.5 * (1.0 - pressed);
    float over = log(1.0 + exp((along - limit) * 40.0)) / 40.0 * step(0.001, pressed);

    p.xz += (p.xz - way * along) * pressed * 0.35 - way * over;

    // Deep folds, no two alike, and a crown that sinks in.
    float folds = 0.5 + 0.5 * sin(9.0 * around + 2.0 * sin(2.0 * around) + p.y * 6.0);
    float lumps = sin(5.0 * around + p.y * 23.0) * sin(p.y * 31.0 + seed * 3.0);

    p.xz *= 1.0 - limp * cloth * (0.34 * folds + 0.16 * sin(2.0 * around + 1.3));
    p.y += limp * cloth * (0.05 * lumps - 0.07 * folds);

    return p;

}

// The same with its normal, from how three near points move.
vec3 Cloth(vec3 p, ivec3 skin, inout vec3 normal) {

    vec3 side = normalize(abs(normal.y) < 0.9 ? cross(normal, vec3(0.0, 1.0, 0.0)) : cross(normal, vec3(1.0, 0.0, 0.0)));
    vec3 up = cross(side, normal);
    vec3 moved = Cloth(p, skin);
    vec3 turned = cross(Cloth(p + up * 0.01, skin) - moved, Cloth(p + side * 0.01, skin) - moved);

    normal = dot(turned, turned) > 1e-12 ? normalize(turned) * sign(dot(turned, normal) + 1e-6) : normal;

    return moved;

}
