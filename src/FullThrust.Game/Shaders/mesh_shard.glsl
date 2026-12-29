// Mirrors WreckSkin.
const int SHARD_MARKER = 1 << 28;

// Sheet metal that has been through an explosion: bent in broad waves, more towards its corners.
vec3 Crumpled(vec3 p, vec3 n, ivec3 skin) {

    float bend = float(skin.y & 1023) / 256.0;
    float seed = float((skin.z >> 16) & 255) * 0.37;
    float scale = 0.45 / max(bend, 0.05);

    scale = min(scale, 1.3);

    float waves = sin(dot(p, vec3(0.90, 0.55, 0.70)) * scale + seed) * sin(dot(p, vec3(-0.60, 0.80, 0.50)) * scale * 1.3 + seed * 1.7);
    float creases = abs(sin(dot(p, vec3(0.40, -1.10, 0.90)) * scale * 1.9 + seed * 2.3)) - 0.6;

    return p + n * (bend * (waves + 0.45 * creases));

}
