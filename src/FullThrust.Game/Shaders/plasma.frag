#version 450

#include "common.glsl"
#include "plasma_common.glsl"

layout(set = 1, binding = 0) uniform sampler2D sceneDepth;

layout(location = 0) out vec4 outColor;

// Metres in front of the lens over which gas fades in: what brushes past it is too blurred to see.
const float LensFade = 2.5;

// Which of the vessel's hulls this pixel's ray comes near enough to for their gas to matter.
uint NearHulls(ivec4 runs, vec3 origin, vec3 direction, float thickness, float tEnter, float tExit) {

    uint near = 0u;

    for (int i = 0; i < min(runs.y, 32); i++) {

        PlasmaHull h = plasmas.hulls[runs.x + i];
        bool box = h.meta.z > 0.5;
        vec3 center = box ? h.aft.xyz : 0.5 * (h.aft.xyz + h.fore.xyz);
        float widest = max(h.aft.w, h.fore.w);
        float size = box ? length(vec3(h.aft.w, h.fore.w, h.extra.w)) : length(vec2(0.5 * distance(h.aft.xyz, h.fore.xyz), widest));
        float reach = size + thickness;
        vec3 offset = center - origin;
        float along = clamp(dot(offset, direction), tEnter, tExit);

        near |= dot(offset - direction * along, offset - direction * along) < reach * reach ? 1u << uint(i) : 0u;

    }

    return near;

}

void main() {

    Plasma plasma = plasmas.items[pc.params.x];

    // A half-size target stands for every other pixel of the scene.
    vec2 pixel = floor(gl_FragCoord.xy) * 2.0 + 0.5;
    vec2 ndc = pixel * frame.viewport.zw * 2.0 - 1.0;
    vec3 view = vec3((ndc.x - frame.jitter.x) / frame.projection[0][0], (ndc.y - frame.jitter.y) / frame.projection[1][1], -1.0);
    vec3 direction = normalize(transpose(mat3(frame.view)) * view);
    vec3 origin = frame.cameraPosition.xyz;
    float depth = texelFetch(sceneDepth, ivec2(pixel), 0).r;
    float sceneDistance = depth > 0.0 ? frame.projection[3][2] / depth * length(view) : 1e30;

    vec3 gas = plasma.gas.xyz;
    vec3 across = plasma.across.xyz;
    vec3 beside = cross(across, gas);

    // The box that holds it all, along the gas, the body's length across it, and the third way.
    vec3 from = vec3(dot(origin - plasma.center.xyz, gas), dot(origin - plasma.center.xyz, across), dot(origin - plasma.center.xyz, beside));
    vec3 way = vec3(dot(direction, gas), dot(direction, across), dot(direction, beside));
    vec3 low = vec3(-plasma.extent.x, -plasma.across.w, -plasma.extent.y);
    vec3 high = vec3(plasma.center.w, plasma.across.w, plasma.extent.y);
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

    float thickness = plasma.gas.w;
    float travelled = plasma.extent.z;
    uint near = NearHulls(plasma.runs, origin, direction, thickness * 5.0, tEnter, tExit);
    int steps = pc.params.y;
    float t = tEnter;
    float jitter = FrameDither(gl_FragCoord.xy);
    vec3 radiance = vec3(0.0);
    float weighted = 0.0;
    float weights = 1e-6;

    for (int i = 0; i < steps && t < tExit; i++) {

        vec3 p = origin + direction * t;

        // Where a flap meets the hull the brighter of their layers shows.
        float clearance = 1e3;
        float gap = 1e3;
        float standing = 1.0;
        float layer = 0.0;
        float height = 0.0;
        float squeeze = 0.0;

        for (uint bits = near; bits != 0u; bits &= bits - 1u) {

            PlasmaHull h = plasmas.hulls[plasma.runs.x + findLSB(bits)];
            vec3 facing;
            float girth;
            float cover = 1.0;
            float d = h.meta.z > 0.5 ? PlasmaBox(p, h, facing, girth, cover) : PlasmaCone(p, h, facing, girth);

            // The shock stands closest over the stagnation line and swings away towards the shoulders.
            float square = dot(facing, -gas);
            float turned = 1.0 - clamp(square, -0.2, 1.0);
            float stand = thickness * (0.22 + 0.075 * girth) * (1.0 + 1.5 * turned * turned);

            clearance = min(clearance, d);

            if (d - stand < gap) {

                gap = d - stand;
                standing = stand;

            }

            if (d >= stand) {

                continue;

            }

            float up = max(d / stand, 0.0);
            float press = smoothstep(-0.30, 1.0, square);
            float amount = smoothstep(1.0, 0.45, up) * (0.012 + 0.988 * press * press) * cover;

            if (amount > layer) {

                layer = amount;
                height = up;
                squeeze = press * press;

            }

        }

        if (clearance < -0.6) {

            break;

        }

        // The wake: what the flow tears off each edge, swept downstream, hollow at first and closing in behind.
        float wake = 0.0;
        float edge = 1e3;

        for (int k = 0; k < plasma.runs.w; k++) {

            PlasmaStrip strip = plasmas.strips[plasma.runs.z + k];
            vec3 span = strip.to.xyz - strip.from.xyz;
            vec3 flat3 = span - gas * dot(span, gas);
            float whole = dot(p - strip.from.xyz, flat3) / max(dot(flat3, flat3), 1e-3);

            // The gap behind the body draws the flow in from its ends as well as its sides.
            float drawn = 0.5 - 0.20 * smoothstep(0.0, 9.0, dot(p - strip.from.xyz - span * clamp(whole, 0.0, 1.0), gas) / max(strip.from.w, strip.to.w));
            float along = clamp(whole, 0.5 - drawn, 0.5 + drawn);
            vec3 offset = p - strip.from.xyz - span * along;
            float behind = dot(offset, gas);
            float girth = mix(strip.from.w, strip.to.w, along);
            float stretch = behind / girth;

            if (stretch < -0.6) {

                edge = min(edge, max(-0.6 * girth - behind, 0.0) + 0.5);

                continue;

            }

            float out1 = length(offset - gas * behind);
            float body = girth * (1.0 - 0.26 * smoothstep(0.4, 4.0, stretch) + 0.045 * max(stretch, 0.0));
            float sheet = girth * 0.16 + 0.055 * max(behind, 0.0) + thickness * 0.10;
            float shell = (out1 - body) / sheet;
            float torn = exp(-shell * shell) * smoothstep(-0.6, 0.5, stretch);
            float core = smoothstep(1.0, 0.3, out1 / body) * smoothstep(1.2, 5.0, stretch) * 0.9;

            wake = max(wake, max(torn, core) * min(girth * 0.4, 1.0));
            edge = min(edge, max(abs(out1 - body) - sheet * 1.6, 0.0) + sheet * 0.7);

        }

        float left = float(steps - i);
        float stride = clamp(min(max(gap, 0.0) + 0.22 * standing, edge), 0.12, 12.0);

        stride = min(max(stride, (tExit - t) / left), tExit - t);

        float seen = smoothstep(0.0, LensFade, t);
        vec3 glow = vec3(0.0);

        // Lanes run with the gas; the bright knots in them race along it.
        vec3 lane = vec3(dot(p - plasma.center.xyz, across), dot(p - plasma.center.xyz, beside), dot(p - plasma.center.xyz, gas));

        if (layer > 0.0) {

            vec4 lanes = textureLod(cloudNoise, vec3(lane.x * 0.21, lane.y * 0.035, (lane.z + abs(lane.y) * 0.6 - travelled) * 0.012), 0.0);
            float streaked = mix(0.35 + 1.5 * smoothstep(0.28, 0.74, lanes.g * 0.7 + lanes.b * 0.3), 1.0, 0.35 + 0.57 * squeeze);

            // Brightest just behind the shock, where the air has not yet broken up, and warm down by the skin.
            glow += (plasma.shock.rgb * smoothstep(0.15, 0.70, height) + plasma.layer.rgb * (1.0 - 0.45 * height)) * (layer * streaked);

        }

        if (wake > 0.004 && clearance > 0.0) {

            vec4 rolls = textureLod(cloudNoise, vec3(lane.x * 0.060, lane.y * 0.060, (lane.z - travelled * 0.8) * 0.016) + 0.31, 0.0);
            vec4 threads = textureLod(cloudNoise, vec3(lane.x * 0.23, lane.y * 0.23, (lane.z - travelled) * 0.030) + (rolls.gba - 0.47) * 0.25, 0.0);
            float torn = smoothstep(0.30, 0.72, rolls.g * 0.55 + threads.g * 0.45);
            float thread = smoothstep(0.42, 0.66, threads.b * 0.6 + rolls.b * 0.4);

            // It cools fast at first and then hardly at all, as its atoms are slow to pair up again; some lanes outlast others.
            float gone = max(lane.z, 0.0) / plasma.center.w;
            float spent = gone * (0.45 + 1.15 * rolls.a);
            float left = (0.68 * exp(-spent * 13.0) + 0.32 * exp(-spent * 3.4)) * smoothstep(1.0, 0.5, gone);

            // The sheets leave the skin smooth and only then break up.
            float broken = smoothstep(-2.0, 16.0, lane.z);
            float ragged = mix(0.40, 0.12 + 1.35 * torn * torn + 0.75 * thread, 0.25 + 0.75 * broken);

            // Purple where it thins out.
            glow += mix(plasma.shock.rgb * 0.10, plasma.wake.rgb, smoothstep(0.02, 0.60, left)) * (wake * left * ragged);

        }

        vec3 added = glow * (stride * seen);
        float brightness = dot(added, vec3(0.2126, 0.7152, 0.0722));

        radiance += added;
        weighted += brightness * t;
        weights += brightness;
        t += stride * (i == 0 ? max(jitter, 0.05) : 1.0);

    }

    if (weights <= 2e-6) {

        discard;

    }

    float distance = weighted / weights;
    vec3 shaded = ApplyAerialPerspective(radiance * CloudClear(pixel, distance), origin + direction * distance, pixel, 0.0);
    vec3 exposed = min(shaded * frame.exposure.x, vec3(64000.0));
    float glare = dot(exposed, vec3(0.2126, 0.7152, 0.0722));

    if (glare < 1e-4) {

        discard;

    }

    // Gas this thin hides nothing, but takes a few percent of the scene so that anti-aliasing can tell it from what lies behind.
    outColor = vec4(exposed, 1.0 - 0.04 * glare / (glare + 0.02));

}
