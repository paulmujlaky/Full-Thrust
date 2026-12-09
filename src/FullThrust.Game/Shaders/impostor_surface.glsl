// Blends the three nearest baked frames; the atlases hold premultiplied values, so coverage divides back out.
// Gradients are taken up front because the frame clamp and the screen-door fade make control flow per-pixel.

vec4 ImpostorFetch(sampler2DArray atlas, vec2 uv, int frame, vec2 dx, vec2 dy) {

    float inside = all(greaterThanEqual(uv, vec2(0.0))) && all(lessThanEqual(uv, vec2(1.0))) ? 1.0 : 0.0;
    vec2 cell = vec2(frame % 8, frame / 8);

    return textureGrad(atlas, vec3((cell + clamp(uv, 0.004, 0.996)) / ImpostorGrid, float(vFrames.w)), dx, dy) * inside;

}

vec4 ImpostorBlend(sampler2DArray atlas, vec2 dx, vec2 dy) {

    return ImpostorFetch(atlas, vFrameUv0, vFrames.x, dx, dy) * vWeights.x + ImpostorFetch(atlas, vFrameUv1, vFrames.y, dx, dy) * vWeights.y + ImpostorFetch(atlas, vFrameUv2, vFrames.z, dx, dy) * vWeights.z;

}

bool ImpostorCoverage(out vec4 albedo, out vec2 dx, out vec2 dy) {

    dx = dFdx(vFrameUv0 / ImpostorGrid);
    dy = dFdy(vFrameUv0 / ImpostorGrid);

    vec2 size = vec2(textureSize(impostorAlbedo, 0).xy);
    float level = max(0.5 * log2(max(dot(dx * size, dx * size), dot(dy * size, dy * size))), 0.0);

    albedo = ImpostorBlend(impostorAlbedo, dx, dy);

    float noise = FadeNoise(gl_FragCoord.xy, views.time.x);

    if (noise < vFade.x || noise >= vFade.y) {

        return false;

    }

    return albedo.a * (1.0 + level * 0.3) >= 0.5;

}
