// Last frame's clouds, read where the wind, the turning ground and the eye's own motion had what is seen now. Shared by cloud_march.comp and cloud_resolve.comp. Needs common.glsl.

// rgb light, a transmittance.
layout(set = 1, binding = 4) uniform sampler2D history;

// r kilometres to the middle of what was seen, g its transmittance, b kilometres to its front, a how many rays it rests on.
layout(set = 1, binding = 5) uniform sampler2D pastSeen;

// Mirrors CloudPush in Rendering/Clouds/CloudRenderer.cs.
layout(push_constant) uniform Push {

    // xy which of the resolved texels under each ray it goes through this frame, z how many of them there are across, w 1 when there is a history.
    ivec4 grid;

    // x this frame's exposure over the last one's, y most looks along a ray, z rays across the square behind each scout, w above 0 where others went before them.
    vec4 march;

} pc;

// Bright rims are averaged in a squeezed scale, so that one ray through a gap does not outshine its neighbours for frames.
vec4 Squeeze(vec4 c) {

    return vec4(c.rgb / (1.0 + max(c.r, max(c.g, c.b))), c.a);

}

vec4 Unsqueeze(vec4 c) {

    return vec4(c.rgb / max(1.0 - max(c.r, max(c.g, c.b)), 1e-3), c.a);

}

// Catmull-Rom through five bilinear taps, without which cloud would blur a little more with every frame it moves. Squeezed, in this frame's exposure.
vec4 SampleHistory(vec2 uv) {

    vec2 size = vec2(textureSize(history, 0));
    vec2 position = uv * size;
    vec2 centre = floor(position - 0.5) + 0.5;
    vec2 f = position - centre;

    vec2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
    vec2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
    vec2 w2 = f * (0.5 + f * (2.0 - 1.5 * f));
    vec2 w3 = f * f * (-0.5 + 0.5 * f);
    vec2 w12 = w1 + w2;

    vec2 at0 = (centre - 1.0) / size;
    vec2 at12 = (centre + w2 / w12) / size;
    vec2 at3 = (centre + 2.0) / size;

    vec4 sum = textureLod(history, at12, 0.0) * (w12.x * w12.y);

    sum += textureLod(history, vec2(at0.x, at12.y), 0.0) * (w0.x * w12.y);
    sum += textureLod(history, vec2(at3.x, at12.y), 0.0) * (w3.x * w12.y);
    sum += textureLod(history, vec2(at12.x, at0.y), 0.0) * (w12.x * w0.y);
    sum += textureLod(history, vec2(at12.x, at3.y), 0.0) * (w12.x * w3.y);

    sum = max(sum / ((w12.x + w0.x + w3.x) * w12.y + w12.x * (w0.y + w3.y)), vec4(0.0));

    return Squeeze(vec4(sum.rgb * pc.march.x, min(sum.a, 1.0)));

}

// Where a point of the clouds stood last frame.
struct Past {

    // Within last frame's images, and whether that lies within them.
    vec2 uv;
    bool shown;

    // Metres it was from the eye then.
    float distance;

};

Past PastOf(vec3 direction, float distance) {

    Past past;

    vec3 world = frame.cameraPosition.xyz + direction * distance;
    int body = int(frame.volumeBody.x);
    vec4 clip = frame.previousViewProjection * vec4(body >= 0 ? PreviousCloudPosition(body, world) : world, 1.0);
    vec2 ndc = clip.xy / max(clip.w, 1e-6);
    vec2 screen = ndc * 0.5 + 0.5;

    past.shown = clip.w > 0.0 && all(greaterThan(screen, vec2(0.0))) && all(lessThan(screen, vec2(1.0)));
    past.uv = screen * frame.viewport.xy / (VolumeScale() * vec2(textureSize(history, 0)));
    past.distance = clip.w * length(vec3(ndc / vec2(frame.projection[0][0], frame.projection[1][1]), 1.0));

    return past;

}

// Whether what stood there then is what is asked after, rather than cloud nearer or further off that has since moved apart from it.
float KinTo(Past past) {

    if (!past.shown) {

        return 0.0;

    }

    vec4 apart = abs(log2(max(textureGather(pastSeen, past.uv, 0) * 1000.0, 1.0) / max(past.distance, 1.0)));

    return 1.0 - smoothstep(0.15, 0.4, min(min(apart.x, apart.y), min(apart.z, apart.w)));

}
