// Two exhausts blowing against each other: thin glowing sheets where they balance, rolled up by eddies. Included by plume.frag after its buffers.

// How far eddies carry the sheet from the balance, in plume widths.
const float ContactReach = 0.90;

// How fast the gas between the exhausts flees outwards, in e-foldings a second, and seconds an eddy lives on its way.
const float Outflow = 0.50;
const float EddyLife = 2.4;

// Noise carried outwards from an axis, its features growing with the distance as a spreading flow's do. `side` runs round the axis, `travel` out from it.
vec4 SpreadingNoise(vec2 side, float travel, float across, float seed) {

    return textureLod(cloudNoise, vec3(side + across * vec2(0.31, -0.23), travel + across * 0.17) + vec3(seed * 0.13, seed * 0.29, seed * 0.07), 0.0);

}

// Where the gas at a point was before the eddies turned it, in plume widths; its height over the balance, how fast that changes per metre, and how hard the exhausts press.
struct SheetPoint {

    vec3 rolled;
    float height;
    float climb;
    float strength;

};

// Signed distance to the sheet that stands off a hull, seen as a rounded cylinder, and sweeps away from it behind its front.
float HullOffset(PlumeVolume v, vec3 p, vec3 flow, out vec3 normal) {

    const float Sweep = 0.28;

    float radius = v.wakeNear.w;
    float bevel = radius * 0.35;
    vec3 middle = 0.5 * (v.wakeNear.xyz + v.wakeFar.xyz);
    vec3 reach = v.wakeNear.xyz - middle;
    float size = length(reach);
    vec3 axis = size > 1e-3 ? reach / size : v.axisLength.xyz;
    vec3 offset = p - middle;
    float along = dot(offset, axis);
    vec3 aside = offset - axis * along;
    float r = length(aside);
    vec2 d = vec2(r - radius + bevel, abs(along) - max(size - bevel, 0.0));
    vec2 q = max(d, 0.0);
    float outside = length(q);
    vec2 way = outside > 1e-4 ? q / outside : (d.x > d.y ? vec2(1.0, 0.0) : vec2(0.0, 1.0));
    float behind = max(dot(p - v.originRadius.xyz, flow), 0.0);

    normal = aside * (way.x / max(r, 1e-3)) + axis * (sign(along) * way.y) - flow * (behind > 0.0 ? Sweep : 0.0);

    float steepness = max(length(normal), 1e-3);

    normal /= steepness;

    return (outside + min(max(d.x, d.y), 0.0) - bevel - v.wakeFar.w - Sweep * behind) / (steepness * v.shape.x);

}

// Signed distance from the balance in plume widths, the way it grows, and how squarely the exhausts press on it.
float ContactOffset(PlumeVolume v, vec3 p, out vec3 normal, out float pressed, out float weaker) {

    vec3 flowA;
    vec3 flowB;
    vec3 slopeA;
    vec3 slopeB;
    float a = PlumeFlux(plumeVolumes.currents[int(v.rival.x)], p, flowA, slopeA);

    if (v.rival.y < 0.0) {

        float away = HullOffset(v, p, flowA, normal);

        pressed = clamp(-dot(flowA, normal), 0.0, 1.0);
        weaker = a;

        return away;

    }

    float b = PlumeFlux(plumeVolumes.currents[int(v.rival.y)], p, flowB, slopeB);
    vec3 slope = slopeA - slopeB;
    float steepness = max(length(slope), 1e-6);

    normal = slope / steepness;
    pressed = clamp(-dot(flowA, normal) * dot(flowB, normal), 0.0, 1.0);
    weaker = min(a, b);

    return (a - b) / (steepness * v.shape.x);

}

// Narrows a ray to the stretch that can hold any of the sheets, by the balance alone.
bool ContactSpan(PlumeVolume v, vec3 rayOrigin, vec3 rayDir, inout float tEnter, inout float tExit) {

    const int Probes = 7;

    float stride = (tExit - tEnter) / float(Probes);
    float first = 1e30;
    float last = -1e30;

    for (int i = 0; i < Probes; i++) {

        float t = tEnter + (float(i) + 0.5) * stride;
        vec3 normal;
        float pressed;
        float weaker;
        float away = ContactOffset(v, rayOrigin + rayDir * t, normal, pressed, weaker);

        // The margin covers what lies between probes.
        if (abs(away) < ContactReach + 0.5 * stride / v.shape.x) {

            first = min(first, t - 0.5 * stride);
            last = max(last, t + 0.5 * stride);

        }

    }

    tEnter = max(tEnter, first);
    tExit = min(tExit, last);

    return tExit > tEnter;

}

// Eddies of four sizes, each turning what the larger ones have already turned. `along` is a direction carried with the point.
void RollUp(inout vec3 q, inout vec3 along, float seed, float time) {

    float size = 0.46;
    float pitch = 2.5;
    float pace = 1.6;

    for (int i = 0; i < 4; i++) {

        vec3 phase = q.yzx * pitch + vec3(0.3, -0.24, 0.36) * (time * pace) + vec3(1.7, 4.1, 2.9) * (float(i) + seed);

        // Sine and cosine out of parabolas, at a fraction of the cost.
        vec3 turn = fract(phase / (2.0 * PI)) * 2.0 - 1.0;

        q -= size * 4.0 * turn * (1.0 - abs(turn));
        along -= size * pitch * (4.0 / PI) * (1.0 - 2.0 * abs(turn)) * along.yzx;

        size *= 0.43;
        pitch *= 1.95;
        pace *= 1.6;

    }

}

// The eddies as they flee from the middle of the contact, growing as they go: two sets take turns, each unseen while it starts over.
void Flee(inout vec3 q, inout vec3 along, float seed, float time) {

    vec3 moved = vec3(0.0);
    vec3 turned = vec3(0.0);
    float squares = 0.0;

    for (int i = 0; i < 2; i++) {

        float age = time / EddyLife + 0.5 * float(i);
        float life = fract(age);
        float share = 1.0 - abs(2.0 * life - 1.0);
        vec3 shrink = vec3(vec2(exp(-Outflow * EddyLife * (life - 0.5))), 1.0);
        vec3 from = q * shrink;
        vec3 way = along * shrink;
        vec3 rolled = from;
        vec3 bent = way;

        RollUp(rolled, bent, seed + mod(floor(age), 64.0) * 1.7 + 0.9 * float(i), life * EddyLife);

        moved += (rolled - from) * share;
        turned += (bent - way) * share;
        squares += share * share;

    }

    q += moved * inversesqrt(squares);
    along += turned * inversesqrt(squares);

}

SheetPoint SheetAt(PlumeVolume v, mat3 basis, vec3 p, vec3 rayDir, float time) {

    float width = v.shape.x;
    vec3 q = (p - v.originRadius.xyz) * basis / width;
    vec3 along = rayDir * basis / width;
    float edge = length(q.xy) * width / v.originRadius.w;
    float end = abs(q.z) * width / v.axisLength.w;
    float inside = (1.0 - smoothstep(0.85, 1.0, edge)) * (1.0 - smoothstep(0.85, 1.0, end));
    float patchy = 1.0;

    // Along a hull it takes hold in patches that ride on the metal, and its edge is torn.
    if (v.rival.y < 0.0) {

        vec3 hull = v.wakeNear.xyz - v.wakeFar.xyz;
        vec3 off = p - v.wakeFar.xyz;
        vec3 at = vec3(dot(off, basis[0]), dot(off, basis[1]), dot(off, hull) / max(length(hull), 1e-3)) / v.wakeNear.w;
        vec4 torn = textureLod(cloudNoise, at * 0.24 + vec3(0.02) * time + v.flow.z * 0.37, 0.0);

        edge = max(edge + (torn.g - 0.47) * 1.9, 0.0);
        end = max(end + (torn.a - 0.47) * 1.2, 0.0);
        patchy = mix(0.20, 1.55, smoothstep(0.34, 0.60, torn.b * 0.55 + torn.r * 0.45));

    }

    Flee(q, along, v.flow.z, time);

    vec3 normal;
    float pressed;
    float weaker;
    SheetPoint s;

    s.rolled = q;
    s.height = ContactOffset(v, v.originRadius.xyz + basis * q * width, normal, pressed, weaker);
    s.climb = dot(basis * along, normal);
    s.strength = patchy * exp((v.rival.y < 0.0 ? 0.3 : 0.6) * min(weaker - v.shape.y, 0.5)) * smoothstep(0.04, 0.50, pressed) * (1.0 - smoothstep(0.55, 1.0, edge)) * (1.0 - smoothstep(0.70, 1.0, end)) * inside;

    return s;

}

// Metres of sheet between two points, summed exactly so that a thin one is never missed.
float SheetCrossed(SheetPoint a, SheetPoint b, float gap, float thin, out float where) {

    const int Parts = 4;

    float rise = b.height - a.height;
    float tangentA = a.climb * gap;
    float tangentB = b.climb * gap;
    float lowest = min(abs(a.height), abs(b.height));

    where = 0.5;

    if (a.height * b.height > 0.0 && lowest > 0.3 * max(abs(tangentA), abs(tangentB)) + 4.0 * thin) {

        return 0.0;

    }

    float sum = 0.0;
    float middle = 0.0;
    float before = a.height / thin;

    for (int i = 1; i <= Parts; i++) {

        float u = float(i) / float(Parts);
        float w = 1.0 - u;
        float now = (a.height + rise * u * u * (3.0 - 2.0 * u) + u * w * (w * tangentA - u * tangentB)) / thin;
        float change = now - before;
        float mean = tanh(clamp(0.5 * (now + before), -9.0, 9.0));
        float part = abs(change) > 0.05 ? (tanh(clamp(now, -9.0, 9.0)) - tanh(clamp(before, -9.0, 9.0))) / change : 1.0 - mean * mean;

        sum += part;
        middle += part * (u - 0.5 / float(Parts));
        before = now;

    }

    where = middle / max(sum, 1e-6);

    return sum * gap / float(Parts);

}

// Colour of the sheet at a point of it, and how much of it is there: torn open in places, and orange where it burns out along a tear.
vec3 SheetColor(vec3 at, float seed, float time) {

    float r = length(at.xy) + 0.4;
    vec2 side = at.xy / r;
    float travel = log(r);
    vec4 broad = SpreadingNoise(side * 0.30, travel * 0.36 - time * 0.36 * Outflow, at.z * 0.10, seed);
    vec4 fine = SpreadingNoise(side * 0.78 + (broad.gb - 0.47) * 0.5, travel * 0.92 - time * 0.92 * Outflow, at.z * 0.25, seed + 3.7);
    vec4 threads = SpreadingNoise(side * 1.9 + (fine.gb - 0.47) * 0.6, travel * 2.2 - time * 2.2 * Outflow, at.z * 0.60, seed + 8.1);

    float cover = smoothstep(0.41, 0.53, broad.g * 0.52 + fine.g * 0.30 + threads.g * 0.18) * mix(0.70, 1.30, smoothstep(0.34, 0.60, threads.b));
    vec3 color = mix(vec3(1.0, 0.56, 0.13), vec3(1.0, 0.78, 0.32), smoothstep(0.34, 0.50, fine.b * 0.4 + broad.b * 0.6));

    // Embers along the tears, and here and there across the sheet.
    float ember = max((1.0 - smoothstep(0.15, 0.75, cover)) * smoothstep(0.42, 0.52, fine.a), smoothstep(0.50, 0.58, broad.a * 0.5 + fine.b * 0.5));

    return mix(color, vec3(1.0, 0.36, 0.08), ember * 0.9) * cover;

}

vec3 MarchContact(PlumeVolume v, vec3 rayOrigin, vec3 rayDir, float tEnter, float tExit, float sceneDistance, int steps, float jitter, float time, out float weightedDist, out float distWeight) {

    mat3 basis = mat3(v.rightSpread.xyz, normalize(cross(v.axisLength.xyz, v.rightSpread.xyz)), v.axisLength.xyz);
    float width = v.shape.x;
    float from = tEnter;
    SheetPoint a = SheetAt(v, basis, rayOrigin + rayDir * from, rayDir, time);
    vec3 radiance = vec3(0.0);

    weightedDist = 0.0;
    distWeight = 0.0;

    for (int i = 0; i < steps && from < tExit; i++) {

        // Short steps where a sheet is near, long ones in between, and never too short to reach the end.
        float near = 0.65 * abs(a.height) / (abs(a.climb) + 1.3 / width);
        float gap = clamp(near, 0.06 * width, 0.34 * width) * (i == 0 ? 0.4 + 0.6 * jitter : 1.0);

        gap = min(max(gap, (tExit - from) / float(steps - i)), tExit - from);

        float to = from + gap;
        SheetPoint b = SheetAt(v, basis, rayOrigin + rayDir * to, rayDir, time);
        float where;
        float crossed = SheetCrossed(a, b, gap, v.shape.z, where);
        float strength = mix(a.strength, b.strength, where);
        vec3 light = vec3(0.0);

        if (crossed * strength > 1e-3 * v.shape.z * width) {

            light = SheetColor(mix(a.rolled, b.rolled, where), v.flow.z, time) * crossed;

        }

        // Gas about the sheets, warmed by what leaks out of them.
        float mist = exp(-3.0 * abs(0.5 * (a.height + b.height)));

        light += vec3(0.62, 0.40, 0.13) * (mist * gap * v.shape.z * (v.rival.y < 0.0 ? 0.5 : 2.0));
        light *= strength * smoothstep(0.0, 0.45, sceneDistance - mix(from, to, where));
        radiance += light;

        float weight = light.r + light.b;

        weightedDist += weight * mix(from, to, where);
        distWeight += weight;

        from = to;
        a = b;

    }

    return radiance * v.surface.rgb * v.surface.w;

}
