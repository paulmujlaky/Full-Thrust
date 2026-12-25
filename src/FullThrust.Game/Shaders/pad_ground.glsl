// What a launch pad's water leaves on the ground past its platform: soil dark to where the runoff got, and pools in the hollows that dry last.
void ApplyPadRunoff(inout Surface s, inout vec3 n, vec3 world, vec3 up, float tilt, float relief, float forest, float metresPerPixel) {

    float spread = frame.padPlace.w;
    float wetness = frame.padWater.x;
    vec3 offset = world - frame.padPlace.xyz;
    float away = length(offset - up * dot(offset, up));

    if (wetness < 0.01 || away > spread * 1.3) {

        return;

    }

    // It runs out in tongues, not as a disc.
    float broad = 0.62 * DetailNoise(38.0, 27.0, metresPerPixel) + 0.38 * DetailNoise(9.0, 61.0, metresPerPixel);
    float reached = smoothstep(1.0, 0.72, away / max(spread, 1.0) + (broad - 0.5) * 0.9);
    float basin = broad - 0.35 * relief;
    float damp = reached * smoothstep(0.85 - wetness, 1.25 - wetness, 1.0 - 0.6 * basin) * (1.0 - 0.35 * forest);

    if (damp <= 0.005) {

        return;

    }

    s.albedo *= mix(1.0, 0.50, damp);
    s.roughness = mix(s.roughness, min(s.roughness, 0.34), damp * 0.7);

    float supply = reached * clamp(0.65 * wetness + 0.5 * frame.padWater.y, 0.0, 1.0) * (1.0 - smoothstep(0.03, 0.18, tilt));
    float line = mix(0.40, 0.62, supply);
    float pool = smoothstep(line + 0.04, line - 0.08, basin) * smoothstep(0.05, 0.3, supply) * (1.0 - smoothstep(1.0, 6.0, metresPerPixel));

    s.albedo *= mix(1.0, 0.60, pool);
    s.reflectance = mix(s.reflectance, 0.02, pool);
    s.roughness = mix(s.roughness, 0.05, pool);
    n = normalize(mix(n, up, pool));

}
