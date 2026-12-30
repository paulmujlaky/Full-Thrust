// Shared by the scatter colour and depth fragment shaders, after their inputs are declared.

// Samples first, while every pixel of the quad is still live, then the screen-door crossfades and the alpha test.
bool ScatterCoverage(ScatterMaterial material, out vec4 base) {

    // Strata are laid by position, and what their uv holds is no place in a texture.
    if ((material.textures.w & 4) != 0) {

        float noise = FadeNoise(gl_FragCoord.xy, views.time.x);

        base = vec4(1.0);

        return noise >= vFade.x && noise < vFade.y;

    }

    base = material.baseColor * texture(scatterTextures[nonuniformEXT(material.textures.x)], vUv);

    // Mip averaging thins alpha; boosting it with the level keeps distant foliage as full as it is near.
    ivec2 bound = textureSize(scatterTextures[nonuniformEXT(material.textures.x)], 0);
    float level = textureQueryLod(scatterTextures[nonuniformEXT(material.textures.x)], vUv).x + float((material.textures.w >> 8) - findMSB(max(bound.x, bound.y)));
    float alpha = base.a * (1.0 + max(level, 0.0) * 0.45);
    float noise = FadeNoise(gl_FragCoord.xy, views.time.x);

    if (noise < vFade.x || noise >= vFade.y) {

        return false;

    }

    if ((material.textures.w & 1) == 0) {

        return true;

    }

    // Coverage over the pixel the edge crosses, dithered per frame so the temporal resolve smooths a magnified cut-out edge instead of stepping it.
    float coverage = clamp((alpha - material.params.z) / max(fwidth(alpha), 1e-3) + 0.5, 0.0, 1.0);
    float threshold = pc.view.y >= 0 ? 0.5 : FadeNoise(gl_FragCoord.yx + vec2(23.0, 61.0), views.time.x);

    return coverage > threshold;

}

float ScatterLuminance(vec3 c) {

    return dot(c, vec3(0.2126, 0.7152, 0.0722));

}

// Varied per instance, then pulled towards the ground: leaves take its hue, grass, rock and wood its colour and brightness with their own detail.
vec3 ScatterAlbedo(vec3 albedo, ScatterMaterial material, float away) {

    albedo = InstanceVariation(albedo, vTint.a, vShading.z);

    if ((material.textures.w & 2) == 0 || uint(vShading.w) == KindGrass) {

        // Farther off the texture's coarse levels take in the black round its blades, and a lawn is one even green.
        float even = Sward(uint(vShading.w), vShading.x) * mix(0.35, 0.95, smoothstep(4.0, 25.0, away));
        vec3 matched = mix(albedo / max(material.mean.rgb, vec3(1e-3)), vec3(1.0), even) * vTint.rgb;

        return mix(albedo, matched, vShading.x);

    }

    vec3 groundHue = vTint.rgb / max(ScatterLuminance(vTint.rgb), 1e-3);

    return mix(albedo, ScatterLuminance(albedo) * groundHue, vShading.x);

}

// Sunlight passing through thin leaves: strongest looking towards the sun through them.
vec3 FoliageTransmission(vec3 albedo, vec3 n, vec3 v, float shadow, vec3 p) {

    vec3 l = frame.sunDirection.xyz;
    float back = max(dot(-n, l), 0.0);
    float through = pow(max(dot(-v, l), 0.0), 5.0);
    vec3 transmitted = albedo * sqrt(max(albedo, vec3(0.0))) * 2.0;

    return transmitted * SunIlluminanceAt(p) * shadow * (0.45 * back + 0.9 * through) / PI;

}
