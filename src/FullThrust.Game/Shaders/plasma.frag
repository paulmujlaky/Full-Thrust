#version 450

#include "common.glsl"
#include "plasma_common.glsl"

layout(set = 1, binding = 1) uniform sampler2D sceneDepth;
layout(set = 1, binding = 3) uniform sampler2DArray windShape;
layout(set = 1, binding = 4) uniform sampler3D windOutline;

layout(location = 0) out vec4 outColor;

// Metres in front of the lens over which gas fades in: what brushes past it is too blurred to see.
const float LensFade = 1.5;

// Light left in the layer where it lies over the body, or it would hide the hull from ahead.
const float OverBody = 0.25;

// Sizes of the body the gas runs before it has cooled: down the body's side, once past its edge, and in the sheets that peel off there.
const float SideLife = 0.7;
const float EdgeLife = 0.35;
const float SheetLife = 2.2;

// Light of those sheets, from fresh and from cooled gas, against that of the layer square on.
const float HotSheet = 0.004;
const float CoolSheet = 0.3;

// How the light falls off from the skirt out to the shock: of the densest gas, which glows in every colour, of fresh gas, and of cooled gas.
const vec3 Falloff = vec3(6.0, 4.0, 3.0);

// Between skirt and skin it dies out within this share of the layer, so that small errors of the maps do not show.
const float Wall = 0.08;

// How steeply the same three dim where the shock leans back along the gas and heats it less.
const vec3 Leaning = vec3(2.5, 2.0, 1.5);

// Share of the light that comes of the densest gas, how much sooner it is spent, its colour, and how far that hides the fresh gas's own.
const float Dense = 0.85;
const float DenseSpent = 1.5;
const vec3 DenseTint = vec3(1.25, 0.95, 0.72);
const float DenseVeil = 0.65;

// Sizes of the body its outline blurs by where the gas leaves it, and more for each size it has run.
const float Torn = 0.08;
const float Spread = 0.28;

// Depth of the shock layer square on, in sizes of the body.
const float LayerDepth = 0.2;

struct Gas {

    // Shares of the light of the densest, of fresh and of cooled gas for each metre looked through, were it as dense as at the skin.
    vec3 light;

    // How far it lies in from the shock, 1 at the skirt, and whether the body lies ahead, 0 to 1.
    float shell;
    float body;

    // Metres in which it may change.
    float scale;

};

// How dense the gas is along a step, by how far in from the shock it starts and ends: the layer is thinner than most steps, so the mean over it is exact.
vec3 Thickness(float from, float to, float body) {

    to = abs(to - from) < 2e-3 ? from + 2e-3 : to;

    vec3 power = Falloff + 1.0;
    vec2 above = clamp(vec2(from, to), 0.0, 1.0);
    vec2 under = max(vec2(from, to) - 1.0, 0.0);
    vec2 wall = exp(-under / Wall);
    vec3 sums = (pow(vec3(above.y), power) - pow(vec3(above.x), power)) / power + mix(under.y - under.x, (wall.x - wall.y) * Wall, body);

    return sums / (to - from);

}

// The gas at a point of the maps' own space.
Gas GasAt(vec3 q, Plasma plasma, vec2 half2) {

    vec2 place = q.xy / half2;
    vec4 shape = textureLod(windShape, vec3(place * 0.5 + 0.5, float(pc.params.x)), 0.0);
    float metres = 2.0 * half2.x / float(textureSize(windShape, 0).x);
    float size = max(shape.w, metres);
    float layer = max(shape.y - shape.x, 0.05 * size);
    float depth = q.z - shape.x;
    float into = depth / layer;
    float soft = plasma.hot.w * 0.35;
    float shell = (into + soft) / (1.0 + soft);

    // How squarely the shock meets the gas here; where it lies along the gas it is nearer than its depth.
    vec2 aside = 1.5 * metres / half2;
    float right = textureLod(windShape, vec3((place + vec2(aside.x, 0.0)) * 0.5 + 0.5, float(pc.params.x)), 0.0).x;
    float above = textureLod(windShape, vec3((place + vec2(0.0, aside.y)) * 0.5 + 0.5, float(pc.params.x)), 0.0).x;
    vec2 slope = (vec2(right, above) - shape.x) / (1.5 * metres);
    float lean = 1.0 / sqrt(1.0 + dot(slope, slope));
    float ahead = max(-depth, 0.0) * 0.4 * lean;

    if (shell <= -1.0) {

        return Gas(vec3(0.0), shell, 0.0, ahead + max(size * 0.08 * lean, 0.4 * metres));

    }

    float past = (q.z - shape.z) / size;
    float run = max(past, 0.0);
    float width = size * (Torn + Spread * run);
    float level = clamp(log2(width / (2.0 * metres * WakeFirst)), 0.0, float(WakeLevels - 1));
    float slice = (float(pc.params.x * WakeLevels) + level + 0.5) / float(WakeLevels * MaxPlasmas);
    float outline = textureLod(windOutline, vec3(place * 0.5 + 0.5, slice), 0.0).r;

    // Dark behind the body until the sheets off its edges close in, and dimmer within them even then.
    float hollow = 1.0 - smoothstep(0.30, 0.65, outline) * smoothstep(1.2, 1.8, into);
    float sheet = smoothstep(0.08, 0.40, outline) * (1.0 - 0.7 * smoothstep(0.35, 0.60, outline)) * smoothstep(-0.8, 0.8, past) * exp(-run / SheetLife);
    float spent = max(depth, 0.0) / (size * SideLife) + run / EdgeLife;

    vec3 squarely = pow(vec3(lean * lean), Leaning);

    // Long streaks run by in the outer gas, plainer as the air thickens.
    float streak = textureLod(cloudNoise, vec3(q.xy / (1.5 * half2.y), q.z / (6.0 * half2.y) - plasma.cool.w), 2.0).g - 0.47;
    float steady = 1.0 - plasma.hot.w;
    vec3 stirred = vec3(1.0, vec2(1.0 + streak * steady * steady));

    vec2 rim = smoothstep(1.0, 0.8, abs(place));
    float shown = hollow * rim.x * rim.y * smoothstep(1.0, 0.6, q.z / plasma.center.w);
    vec3 thick = squarely * vec3(Dense, 1.0 - Dense, 1.0) * exp(-spent * vec3(DenseSpent, 1.0, 0.4)) * (Falloff + 1.0) / min(layer, LayerDepth * size);
    vec3 thin = vec3(0.0, HotSheet, CoolSheet) * sheet / (LayerDepth * size);

    float body = smoothstep(0.5, 0.95, outline);

    return Gas(shown * stirred * (thick * mix(1.0, OverBody, body) + thin), shell, body, ahead + max(size * (0.08 * mix(lean, 1.0, clamp(into - 1.0, 0.0, 1.0)) + 0.06 * run), 0.4 * metres));

}

void main() {

    Plasma plasma = plasmas[pc.params.x];

    // A half-size target stands for every other pixel of the scene.
    vec2 pixel = floor(gl_FragCoord.xy) * 2.0 + 0.5;
    vec2 ndc = pixel * frame.viewport.zw * 2.0 - 1.0;
    vec3 view = vec3((ndc.x - frame.jitter.x) / frame.projection[0][0], (ndc.y - frame.jitter.y) / frame.projection[1][1], -1.0);
    vec3 direction = normalize(transpose(mat3(frame.view)) * view);
    vec3 origin = frame.cameraPosition.xyz;
    float depth = texelFetch(sceneDepth, ivec2(pixel), 0).r;
    float sceneDistance = depth > 0.0 ? frame.projection[3][2] / depth * length(view) : 1e30;

    // Across the maps, the other way across, and along the gas.
    mat3 axes = mat3(plasma.across.xyz, plasma.beside.xyz, plasma.gas.xyz);
    vec3 from = (origin - plasma.center.xyz) * axes;
    vec3 way = direction * axes;
    vec2 half2 = vec2(plasma.across.w, plasma.beside.w);
    vec3 low = vec3(-half2, -plasma.gas.w);
    vec3 high = vec3(half2, plasma.center.w);
    vec3 inverse = 1.0 / mix(way, vec3(1e-6), lessThan(abs(way), vec3(1e-6)));
    vec3 t0 = (low - from) * inverse;
    vec3 t1 = (high - from) * inverse;
    vec3 first = min(t0, t1);
    vec3 last = max(t0, t1);
    float tEnter = max(max(first.x, max(first.y, first.z)), 0.0);
    float tExit = min(min(last.x, min(last.y, last.z)), sceneDistance);

    if (tExit <= tEnter) {

        discard;

    }

    int steps = pc.params.y;
    float t = tEnter;
    float jitter = FrameDither(gl_FragCoord.xy);
    vec3 light = vec3(0.0);
    float weighted = 0.0;
    float weights = 1e-6;
    Gas gas = GasAt(from + way * t, plasma, half2);

    for (int i = 0; i < steps && t < tExit; i++) {

        // Late steps lengthen to reach the end; early ones keep to the layer's own scale.
        float hurry = (tExit - t) / float(steps - i) * smoothstep(0.1, 0.8, float(i) / float(steps));
        float stride = min(max(gas.scale, hurry) * (i == 0 ? 0.3 + 0.7 * jitter : 1.0), tExit - t);
        Gas next = GasAt(from + way * (t + stride), plasma, half2);
        vec3 seen = 0.5 * (gas.light + next.light) * Thickness(gas.shell, next.shell, 0.5 * (gas.body + next.body)) * (stride * smoothstep(0.0, LensFade, t + 0.5 * stride));

        light += seen;
        weighted += seen.y * t;
        weights += seen.y;
        t += stride;
        gas = next;

    }

    if (weights <= 2e-6) {

        discard;

    }

    float distance = weighted / weights;
    vec3 dense = mix(plasma.hot.rgb, dot(plasma.hot.rgb, vec3(0.2126, 0.7152, 0.0722)) * DenseTint, DenseVeil);
    vec3 radiance = dense * light.x + plasma.hot.rgb * light.y + plasma.cool.rgb * light.z;
    vec3 shaded = ApplyAerialPerspective(radiance * CloudClear(pixel, distance), origin + direction * distance, pixel, 0.0);
    vec3 exposed = min(shaded * frame.exposure.x, vec3(64000.0));
    float glare = dot(exposed, vec3(0.2126, 0.7152, 0.0722));

    if (glare < 1e-4) {

        discard;

    }

    // Gas this thin hides nothing, but takes a few percent of the scene so that anti-aliasing can tell it from what lies behind.
    outColor = vec4(exposed, 1.0 - 0.04 * glare / (glare + 0.02));

}
