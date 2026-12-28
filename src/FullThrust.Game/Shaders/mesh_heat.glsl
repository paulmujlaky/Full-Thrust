// What the air's heat shows on a mesh: glow, tempered steel and scorched tiles. Included by mesh.frag.

#include "heat.glsl"

layout(std430, set = 2, binding = 0) readonly buffer HeatSkins {

    HeatSkin items[];

} heatSkins;

// Share of the full heat on the hottest part of a shield flown at its usual angle.
const float ShieldShare = 0.87;

// Middle of one of the tiles painted in the shield's texture.
const vec2 TileOrigin = vec2(0.00762, 0.01437);

// Kelvins that exhaust at its fiercest brings the end of a stage to.
const float WashHeat = 1650.0;

// Two random numbers for the hexagonal tile at a place in the shield's texture.
vec2 TileMark(vec2 uv) {

    vec2 q = (fract(uv) - TileOrigin) * material.wear.z * vec2(1.0, 1.1547);
    float low = floor(q.y);
    float closest = 1e9;
    vec2 tile = vec2(0.0);

    for (int i = 0; i < 2; i++) {

        float row = low + float(i);
        float shift = 0.5 * mod(row, 2.0);
        float column = floor(q.x - shift + 0.5);
        vec2 apart = vec2(q.x - shift - column, (q.y - row) * 0.866);
        float distance2 = dot(apart, apart);

        if (distance2 < closest) {

            closest = distance2;
            tile = vec2(column, row);

        }

    }

    tile += floor(uv) * 97.0;

    return vec2(WearHash(tile), WearHash(tile.yx + 31.7));

}

// What heat in air leaves of stainless steel's colour: straw, bronze, purple, blue, then grey scale.
vec3 TemperTint(float kelvin) {

    vec3 tint = mix(vec3(1.0), vec3(1.0, 0.86, 0.58), smoothstep(560.0, 630.0, kelvin));

    tint = mix(tint, vec3(0.82, 0.55, 0.36), smoothstep(630.0, 690.0, kelvin));
    tint = mix(tint, vec3(0.54, 0.38, 0.50), smoothstep(690.0, 735.0, kelvin));
    tint = mix(tint, vec3(0.34, 0.45, 0.68), smoothstep(735.0, 800.0, kelvin));
    tint = mix(tint, vec3(0.56, 0.62, 0.66), smoothstep(800.0, 890.0, kelvin));

    return mix(tint, vec3(0.40, 0.38, 0.36), smoothstep(890.0, 1010.0, kelvin));

}

// Fourth power of the temperature near hinges the gas has got into.
float HingeGlow(HeatSkin h, vec3 p, float ragged) {

    float glow = 0.0;

    for (int i = 0; i < MaxHinges; i++) {

        vec4 middle = h.hinges[i * 2];

        if (middle.w <= 0.0) {

            break;

        }

        vec4 line = h.hinges[i * 2 + 1];
        vec3 offset = p - middle.xyz;
        float reach = 0.35 + 0.55 * h.part.w + 0.4 * ragged;
        float away = length(offset - line.xyz * clamp(dot(offset, line.xyz), -line.w, line.w)) / reach;

        glow = max(glow, Fourth(middle.w) * exp(-away * away));

    }

    return glow;

}

void ApplyHeat(inout Surface s, HeatSkin h, vec3 n) {

    vec3 p = vLocal.xyz;
    bool stage = h.walls.w < 0.5;
    float steel = smoothstep(0.35, 0.75, s.metallic);
    vec4 broad = texture(cloudNoise, p * 0.047 + 0.13);
    vec4 fine = texture(cloudNoise, p * 0.33 + 0.37);
    vec2 mark = material.wear.z > 0.0 ? TileMark(vUv) : fine.gb;

    // Towards the engines the heat comes from the end of the stage, whichever way its skin faces.
    float aft = 0.0;

    if (stage && h.wash.z > 0.0) {

        aft = exp(-pow(max(p.y, 0.0) * 1.6 / h.wash.z, 2.0)) * (0.70 + 0.60 * broad.g);

    } else if (h.walls.w > 1.5) {

        aft = mix(0.30, 1.0, smoothstep(-0.8, -2.6, p.y));

    }

    float rim = h.walls.w > 0.5 && h.walls.w < 1.5 ? smoothstep(0.25, 0.75, 1.0 - abs(dot(n, h.part.xyz))) : 0.0;

    float facing = dot(n, h.flow.xyz);
    float share = HeatShare(facing) - HeatSheltered;
    float lee = Fourth(h.walls.z);
    float nose = stage ? smoothstep(h.ends.z, h.ends.w - 3.0, p.y) : 0.0;

    float tiles = mix(lee, mix(Fourth(h.walls.x), Fourth(h.ends.x), nose), min(share / ShieldShare, 1.0));
    float bare = mix(lee, Fourth(h.walls.y), min(share / h.flow.w, 1.0));
    float heat = mix(tiles, bare, steel);

    heat = mix(heat, Fourth(h.ends.x) * (0.25 + 0.75 * smoothstep(-0.3, 0.4, facing)), rim);
    heat = max(heat, Fourth(h.ends.y) * aft);
    heat = max(heat, HingeGlow(h, p, fine.g));

    if (h.wash.x + h.wash.y > 0.0) {

        float top = h.ends.w;
        float struck = h.wash.x * smoothstep(top - 7.0, top - 4.0, p.y) * (0.35 + 0.65 * clamp(vLocal.w, 0.0, 1.0));

        struck += h.wash.y * smoothstep(4.0, 0.5, p.y) * (0.35 + 0.65 * clamp(-vLocal.w, 0.0, 1.0));
        heat += Fourth(WashHeat) * struck * (0.65 + 0.70 * texture(cloudNoise, p * 0.21).r);

    }

    if (h.walls.w > 1.5 && h.skirt.x > 0.0) {

        // Hottest where the bare skirt joins the cooled bell, and cooler towards the lip and in streaks under the film of cool gas.
        float up = (p.y - h.skirt.y) / h.skirt.z;
        float lanes = texture(cloudNoise, vec3(normalize(p.xz) * 0.9, p.y * 0.05)).g;
        float kelvin = h.skirt.x * (0.90 + 0.10 * smoothstep(0.0, 0.7, up)) * (0.985 + 0.05 * (lanes - 0.47));

        heat = max(heat, Fourth(kelvin) * (1.0 - smoothstep(0.92, 1.12, up)));

    }

    // No two tiles sit quite alike in the flow.
    s.emissive += Blackbody(FourthRoot(heat) * (1.0 + 0.030 * (mark.x - 0.5) * (1.0 - steel))) * 0.85;

    float past = HeatShare(dot(n, h.scar.xyz)) - HeatSheltered;

    if (steel > 0.0) {

        float peak = mix(Fourth(h.peaks.y), Fourth(h.peaks.x), min(past / h.peaks.w, 1.0));

        peak = max(peak, Fourth(h.peaks.z) * aft);
        peak = max(peak, Fourth(min(h.peaks.z, 850.0)) * rim);

        // Welds, stiffeners and dirt make the bands wander.
        float kelvin = FourthRoot(peak) + (broad.g - 0.47) * 110.0 + (fine.g - 0.47) * 45.0;
        float scale = smoothstep(890.0, 1010.0, kelvin) * steel;

        s.albedo *= mix(vec3(1.0), TemperTint(kelvin), 0.90 * steel);
        s.roughness = mix(s.roughness, max(s.roughness, 0.62), scale);
        s.metallic *= 1.0 - 0.45 * scale;

    }

    float scorch = h.scar.w * (1.0 - steel) * min(past / ShieldShare, 1.0);

    if (scorch > 0.01) {

        // Streaks run where the gas ran: planes along the flow cut the skin along its streamlines.
        vec3 gas = h.along.xyz;
        vec3 across = normalize(vec3(0.0, 1.0, 0.0) - gas * gas.y);
        vec3 lane = vec3(dot(p, across), dot(p, cross(across, gas)), dot(p, gas));
        vec4 streaks = texture(cloudNoise, lane * vec3(0.62, 0.045, 0.045) + 0.21);
        vec4 wisps = texture(cloudNoise, lane * vec3(1.90, 0.090, 0.090) + 0.63);
        float hexes = material.wear.z > 0.0 ? 1.0 : 0.0;

        float worn = smoothstep(0.80, 1.25, mark.x + (broad.g - 0.47) * 0.75 + 0.10 * scorch) * hexes;
        float browned = smoothstep(0.74, 0.98, mark.y + (broad.b - 0.47) * 0.8) * hexes;
        float pale = smoothstep(0.50, 0.68, streaks.g * 0.6 + wisps.g * 0.4 + 0.10 * (broad.a - 0.47));
        float dark = smoothstep(0.48, 0.64, streaks.b * 0.55 + wisps.b * 0.45);

        // The glassy black coat dulls all over before anything else shows.
        s.albedo = mix(s.albedo, s.albedo * 1.25 + 0.012, scorch);
        s.albedo = mix(s.albedo, vec3(0.105, 0.080, 0.062), 0.75 * scorch * browned);
        s.albedo = mix(s.albedo, vec3(0.24, 0.23, 0.215) * (0.7 + 0.6 * mark.y), 0.85 * scorch * worn);
        s.albedo = mix(s.albedo, vec3(0.27, 0.26, 0.245), 0.50 * scorch * pale);
        s.albedo *= 1.0 - 0.50 * scorch * dark;
        s.roughness = mix(s.roughness, max(s.roughness, 0.86), scorch);

    }

}
