#version 450

layout(location = 0) in vec2 vLocal;
layout(location = 1) flat in vec4 vShape;
layout(location = 2) in vec4 vColor;
layout(location = 3) flat in float vKind;

layout(set = 0, binding = 0) uniform sampler2D glyphs;
layout(set = 0, binding = 1) uniform sampler2D pictures;

layout(location = 0) out vec4 outColor;

// Distance to the edge of a box with rounded corners, negative inside.
float RoundedBox(vec2 p, vec2 halfSize, float radius) {

    vec2 q = abs(p) - halfSize + radius;

    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;

}

void main() {

    float cover = 1.0;

    if (vKind > 3.5) {

        vec4 texel = texture(pictures, vLocal);

        outColor = vec4(texel.rgb / max(texel.a, 0.004) * vColor.rgb, texel.a * vColor.a);

        return;

    }

    if (vKind > 2.5) {

        cover = texelFetch(glyphs, ivec2(vLocal), 0).a;

    } else if (vKind > 1.5) {

        float edge = RoundedBox(vLocal, vShape.xy, vShape.z);

        cover = vShape.w > 0.0 ? clamp(0.5 + vShape.w * 0.5 - abs(edge), 0.0, 1.0) : clamp(0.5 - edge, 0.0, 1.0);

    } else if (vKind > 0.5) {

        cover = clamp(vShape.x + 0.5 - abs(vLocal.x), 0.0, 1.0);

    }

    float alpha = vColor.a * cover;

    outColor = vec4(vColor.rgb, alpha);

}
