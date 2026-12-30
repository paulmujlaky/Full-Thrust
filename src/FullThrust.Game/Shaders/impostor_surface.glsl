// Blends the three nearest baked frames; the atlases hold premultiplied values, so coverage divides back out.
// Gradients are taken up front because the frame clamp and the screen-door fade make control flow per-pixel.

// A layer below zero counts down through the plain atlas, one above through the sharp.
vec4 ImpostorFetch(bool normals, vec2 uv, int frame, vec2 dx, vec2 dy) {

    float inside = all(greaterThanEqual(uv, vec2(0.0))) && all(lessThanEqual(uv, vec2(1.0))) ? 1.0 : 0.0;
    vec2 cell = vec2(frame % 8, frame / 8);
    bool sharp = vFrames.w >= 0;
    float edge = sharp ? 0.004 : 0.016;
    vec3 at = vec3((cell + clamp(uv, edge, 1.0 - edge)) / ImpostorGrid, float(sharp ? vFrames.w : -1 - vFrames.w));

    if (normals) {

        return inside * (sharp ? textureGrad(sharpNormal, at, dx, dy) : textureGrad(impostorNormal, at, dx, dy));

    }

    return inside * (sharp ? textureGrad(sharpAlbedo, at, dx, dy) : textureGrad(impostorAlbedo, at, dx, dy));

}

vec4 ImpostorBlend(bool normals, vec2 dx, vec2 dy) {

    return ImpostorFetch(normals, vFrameUv0, vFrames.x, dx, dy) * vWeights.x + ImpostorFetch(normals, vFrameUv1, vFrames.y, dx, dy) * vWeights.y + ImpostorFetch(normals, vFrameUv2, vFrames.z, dx, dy) * vWeights.z;

}

bool ImpostorCoverage(out vec4 albedo, out vec2 dx, out vec2 dy) {

    dx = dFdx(vFrameUv0 / ImpostorGrid);
    dy = dFdy(vFrameUv0 / ImpostorGrid);

    vec2 size = vec2((vFrames.w >= 0 ? textureSize(sharpAlbedo, 0) : textureSize(impostorAlbedo, 0)).xy);
    float level = max(0.5 * log2(max(dot(dx * size, dx * size), dot(dy * size, dy * size))), 0.0);

    albedo = ImpostorBlend(false, dx, dy);

    float noise = FadeNoise(gl_FragCoord.xy, views.time.x);

    if (noise < vFade.x || noise >= vFade.y) {

        return false;

    }

    // A threshold that wavers lets the sky through where leaves are thin; a fixed one closes a crown into a ball.
    float threshold = mix(0.22, 0.78, FadeNoise(gl_FragCoord.xy + vec2(31.0, 113.0), views.time.x + 0.37));

    return albedo.a * (1.0 + level * 0.12) >= threshold;

}
