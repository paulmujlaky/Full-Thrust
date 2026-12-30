// Sedimentary rock from ModelGen's formations: a tiled texture laid by position, coloured by the bed it lies in. Included by scatter.frag after its inputs.

// Pale cemented sandstone, the red mudstone between, and the grey-violet of the oldest beds.
const vec3 HardBed = vec3(0.47, 0.32, 0.19);
const vec3 WeakBed = vec3(0.36, 0.13, 0.065);
const vec3 OldBed = vec3(0.2, 0.15, 0.135);

// What dry ground is by its palette, which the colour of the ground hereabouts is measured against.
const vec3 UsualGround = vec3(0.32, 0.26, 0.15);

struct Bedded {

    vec3 albedo;
    float roughness;

    // Added to the normal, in the world's axes.
    vec3 relief;

};

Bedded StrataSurface(ScatterMaterial material) {

    vec3 away = normalize(vLocalNormal);
    vec3 share = max(abs(away) - 0.35, 0.0);

    share *= share;
    share /= share.x + share.y + share.z;

    vec3 p = vLocal * material.mean.w;
    vec3 dx = dFdx(p);
    vec3 dy = dFdy(p);

    vec3 color = vec3(0.0);
    vec3 bump = vec3(0.0);
    float roughness = 0.0;

    for (int axis = 0; axis < 3; axis++) {

        if (share[axis] < 0.02) {

            continue;

        }

        vec2 uv = axis == 0 ? p.zy : axis == 1 ? p.xz : p.xy;
        vec2 ux = axis == 0 ? dx.zy : axis == 1 ? dx.xz : dx.xy;
        vec2 uy = axis == 0 ? dy.zy : axis == 1 ? dy.xz : dy.xy;
        vec3 tilt = UnpackNormal(textureGrad(scatterTextures[nonuniformEXT(material.textures.y)], uv, ux, uy).xy);

        tilt.y = -tilt.y;

        // A copy turned and over three times as wide breaks up the repeat.
        vec2 wide = vec2(0.8 * uv.x - 0.6 * uv.y, 0.6 * uv.x + 0.8 * uv.y) * 0.29;
        vec3 fine = textureGrad(scatterTextures[nonuniformEXT(material.textures.x)], uv, ux, uy).rgb;
        vec3 broad = textureGrad(scatterTextures[nonuniformEXT(material.textures.x)], wide, ux * 0.29, uy * 0.29).rgb;

        color += share[axis] * fine * mix(vec3(1.0), broad / max(material.mean.rgb, vec3(1e-3)), 0.55);
        roughness += share[axis] * textureGrad(scatterTextures[nonuniformEXT(material.textures.z)], uv, ux, uy).g;
        bump += share[axis] * (axis == 0 ? vec3(0.0, tilt.y, tilt.x) : axis == 1 ? vec3(tilt.x, 0.0, tilt.y) : vec3(tilt.xy, 0.0));

    }

    vec3 grain = color / max(material.mean.rgb, vec3(1e-3));
    float tone = clamp(vUv.x + 0.22 * (grain.g - 1.0), 0.0, 1.0);
    vec3 bed = mix(HardBed, WeakBed, smoothstep(0.18, 0.58, tone));

    // Some stand lower in the pile than others, which shows in their weak beds alone.
    bed = mix(bed, OldBed, smoothstep(0.55, 0.9, tone) * smoothstep(0.35, 0.9, LocalNoise(vec3(vLocal.y * 0.35, vTint.a * 57.0, 3.0))));

    // Water leaves dark varnish in streaks down the faces, and dust lies pale on whatever is level.
    float steep = 1.0 - smoothstep(0.25, 0.6, abs(away.y));
    float streak = smoothstep(0.5, 0.78, LocalNoise(vec3(vLocal.x * 1.9, vLocal.y * 0.16, vLocal.z * 1.9)) * 0.7 + 0.3 * LocalNoise(vec3(vLocal.x * 6.0, vLocal.y * 0.4, vLocal.z * 6.0)));

    bed *= 1.0 - 0.42 * steep * streak;

    vec3 hereabouts = clamp(vTint.rgb / UsualGround, vec3(0.35), vec3(1.6));
    Bedded rock;

    rock.albedo = bed * mix(vec3(1.0), hereabouts, 0.45) * mix(vec3(1.0), grain, 0.9);

    // The ground's own dust climbs the foot of it.
    float dusty = smoothstep(0.55, 0.0, vLocal.y - 0.5 * LocalNoise(vLocal * 1.3)) * 0.75 + 0.3 * smoothstep(0.75, 0.97, away.y);

    rock.albedo = mix(rock.albedo, vTint.rgb * mix(vec3(1.0), grain, 0.4), clamp(dusty, 0.0, 0.85));
    rock.roughness = clamp(roughness, 0.55, 1.0);

    // From the instance's frame into the world's, by the axes its growth and its turn give.
    rock.relief = vAxisX * bump.x + vUp * bump.y + vAxisZ * bump.z;

    return rock;

}
