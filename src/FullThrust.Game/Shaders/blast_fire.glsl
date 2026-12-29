// How burning propellant and its smoke look, shared by the simulated blast and the small fires.

// Radiance of fire by how hot it is, 0 to 1.2: dull red, orange, and yellow to white where it is fresh. Hydrogen burns faint and pink.
vec3 BlastFire(float heat, float pale) {

    float h = clamp(heat, 0.0, 1.2);
    vec3 colour = mix(mix(vec3(1.0, 0.075, 0.008), vec3(1.0, 0.20, 0.025), smoothstep(0.1, 0.5, h)), vec3(1.0, 0.46, 0.13), smoothstep(0.55, 1.15, h));

    colour = mix(colour, mix(vec3(1.0, 0.42, 0.24), vec3(1.0, 0.74, 0.52), smoothstep(0.5, 1.0, h)), pale);

    return colour * (1.05e5 * h * h * h * mix(1.0, 0.35, pale));

}

// What smoke scatters: black where it is soot, browner as it thins, white where it is steam or dust-coloured where it was lifted off the ground.
vec3 BlastSmoke(float soot, float pale, vec4 shares, float wet) {

    vec3 smoke = mix(vec3(0.30, 0.28, 0.26), vec3(0.030, 0.027, 0.025), sqrt(soot));

    smoke = mix(smoke, vec3(0.90, 0.91, 0.92), smoothstep(0.25, 0.95, pale));

    return mix(smoke, mix(vec3(0.62, 0.54, 0.44), vec3(0.88, 0.90, 0.92), wet), clamp(shares.b, 0.0, 1.0));

}
