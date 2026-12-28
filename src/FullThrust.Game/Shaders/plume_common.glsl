// Shared types, ray-frustum intersection, vessel hull SDFs, and flow-advected noise for the volumetric plume and smoke shaders.

const int PlumeScopeEngine = 0;
const int PlumeScopeCluster = 1;
const int PlumeScopeWallJet = 2;
const int PlumeScopeContact = 3;
const int PlumeScopeJet = 4;
const int PlumeScopeFan = 5;

// Mirrors ExhaustSystem.MaxCurrents.
const int PlumeMaxCurrents = 8;

const int LayerKindCore = 0;
const int LayerKindDiamonds = 1;
const int LayerKindSheath = 2;
const int LayerKindSoot = 3;
const int LayerKindVacuumFan = 4;
const int LayerKindTransient = 5;

// Mirrors GpuPlumeVolume in Flight/Exhaust/ExhaustGpuTypes.cs.
struct PlumeVolume {

    vec4 originRadius;
    vec4 axisLength;
    vec4 rightSpread;
    vec4 shape;
    vec4 flow;
    vec4 strike;
    vec4 surface;
    ivec4 layerRange;
    ivec4 hullRange;
    vec4 bounds;
    vec4 wakeNear;
    vec4 wakeFar;
    vec4 rival;
    vec4 footprint;
    vec4 edge;
    vec4 shocks;
    vec4 bend;
    vec4 bell;

};

// Radius of a jet's edge down its axis, for shock cells counted from the lip. Mirrors PlumeFlow.Edge, less its growth.
float PlumeEdge(PlumeVolume v, float x, float cells) {

    float leaving = v.edge.y - v.edge.x;
    float peak = leaving * 1.5;
    float wave = abs(sin(PI * cells));

    if (cells < 0.5 && abs(peak) > 1e-4) {

        wave = max(wave, 1.0 - exp(-max(v.edge.z / peak, 0.0) * x));

    }

    return v.edge.y + leaving * (1.5 * wave - 1.0) * pow(0.62, cells);

}

// Mirrors PlumeFlow.Drift.
float PlumeDrift(float x, float follow) {

    float pull = max(follow, 0.0) * x;

    return pull < 0.02 ? x * x * (0.5 - pull / 3.0) : x * x * (pull - log(1.0 + pull)) / (pull * pull);

}

// How far aside a volume leans at a height, as a straight line to where its end has been blown.
vec3 PlumeLean(PlumeVolume v, float h) {

    float len = v.axisLength.w;

    return v.bend.xyz * (PlumeDrift(len, v.bend.w) / len * max(h, 0.0));

}

// The momentum of one stage's exhaust. Mirrors GpuPlumeCurrent in Flight/Exhaust/ExhaustGpuTypes.cs.
struct PlumeCurrent {

    vec4 exitRadius;
    vec4 axisSpread;
    vec4 force;

};

// Natural log of the exhaust's momentum flux at a point, the way it flows there, and how that log changes per metre. Mirrors ExhaustColumn.LogFlux.
float PlumeFlux(PlumeCurrent c, vec3 p, out vec3 flow, out vec3 slope) {

    vec3 axis = c.axisSpread.xyz;
    float spread = c.axisSpread.w;
    vec3 offset = p - c.exitRadius.xyz;
    float along = dot(offset, axis);
    float width = c.exitRadius.w + spread * max(along, 0.0);
    vec3 aside = (offset - axis * along) / width;
    float skirt = 1.0 + dot(aside, aside);

    flow = normalize(axis + aside * spread);
    slope = (axis * (along > 0.0 ? spread * (0.4 - 2.4 / skirt) : 0.0) - aside * (2.4 / skirt)) / width;

    return c.force.x - 2.0 * log(width) - 1.2 * log(skirt);

}

// How squarely two flows meet. Mirrors ExhaustColumn.Opposition.
float PlumeOpposition(vec3 flow, vec3 against) {

    return smoothstep(0.0, 0.7, -dot(flow, against));

}

// Share of an exhaust that gets past another blowing against it, at a point or, past `shade` metres of depth, where the gas bound for it crossed that.
float PlumeShare(PlumeCurrent own, PlumeCurrent rival, vec3 p, float shade) {

    vec3 apex = own.exitRadius.xyz - own.axisSpread.xyz * (own.exitRadius.w / own.axisSpread.w);
    float depth = dot(p - apex, own.axisSpread.xyz);
    vec3 crossing = apex + (p - apex) * min(shade / max(depth, 1e-3), 1.0);
    vec3 flow;
    vec3 against;
    vec3 slope;
    float lead = PlumeFlux(own, crossing, flow, slope) - PlumeFlux(rival, crossing, against, slope);

    return mix(1.0, smoothstep(-0.7, 0.7, lead), PlumeOpposition(flow, against));

}

// Lowest and highest points of a volume along its axis. An engine's reaches up inside its bell; a sheet shed off a rim falls well below it.
vec2 PlumeHeights(PlumeVolume v) {

    float len = v.axisLength.w;

    if (v.layerRange.z == PlumeScopeContact) {

        return vec2(-len, len);

    }

    if (v.layerRange.z == PlumeScopeWallJet) {

        return vec2(v.shape.z > 0.0 ? -v.originRadius.w : -0.15 * len, 1.25 * len);

    }

    return vec2(v.layerRange.z == PlumeScopeEngine ? -v.surface.w : 0.0, len);

}

// Share of the exhaust that gets past the body standing in it: nothing right behind, filling in again further down.
float PlumeWake(PlumeVolume v, vec3 p) {

    float bodyRadius = v.wakeNear.w;

    if (bodyRadius <= 0.0) {

        return 1.0;

    }

    // Gas runs straight out from a point behind the bells, so the body's shadow is its outline seen from there.
    vec3 axis = v.axisLength.xyz;
    vec3 apex = v.originRadius.xyz - axis * v.wakeFar.w;
    vec3 offset = p - apex;
    vec3 toNear = v.wakeNear.xyz - apex;
    vec3 toFar = v.wakeFar.xyz - apex;

    float depth = max(dot(offset, axis), 0.1);
    float nearDepth = max(dot(toNear, axis), 0.5);
    float farDepth = max(dot(toFar, axis), 0.5);

    vec3 ray = offset / depth - axis;
    vec3 nearRay = toNear / nearDepth - axis;
    vec3 side = toFar / farDepth - axis - nearRay;
    float along = clamp(dot(ray - nearRay, side) / max(dot(side, side), 1e-5), 0.0, 1.0);
    float bodyDepth = mix(nearDepth, farDepth, along);

    float hidden = 1.0 - smoothstep(0.80, 1.20, length(ray - nearRay) * nearDepth / bodyRadius);

    hidden = max(hidden, 1.0 - smoothstep(0.80, 1.20, length(ray - nearRay - side * along) * bodyDepth / bodyRadius));

    float past = max(depth - nearDepth, 0.0);

    return 1.0 - 0.94 * hidden * smoothstep(0.0, bodyRadius * 0.6, past) * exp(-max(past - bodyRadius * 4.0, 0.0) / (bodyRadius * 14.0));

}

// Mirrors GpuEffectLayer in Flight/Exhaust/ExhaustGpuTypes.cs.
struct PlumeLayer {

    vec4 innerColorIntensity;
    vec4 outerColorExtinction;
    vec4 tailColorFalloff;
    vec4 albedoHollow;
    vec4 geometry;
    vec4 detail;
    vec4 motion;

};

// Mirrors GpuHullSdf in Flight/Exhaust/ExhaustGpuTypes.cs (64 bytes, Cone kind 0 or OBB Box kind 1).
struct PlumeHull {

    vec4 aft;
    vec4 fore;
    vec4 extra;
    vec4 meta;

};

// Polynomial smooth minimum for crease-free hull blending across frustum slices and attached aero surfaces.
float PlumeSmin(float a, float b, float k) {

    float h = clamp(0.5 + 0.5 * (b - a) / max(k, 1e-4), 0.0, 1.0);

    return mix(b, a, h) - k * h * (1.0 - h);

}

// Signed distance to a capped cone from aft (radius aft.w) to fore (radius fore.w) with optional tip rounding (Quilez).
float PlumeConeSdf(vec3 p, PlumeHull h) {

    vec3 a = h.aft.xyz;
    vec3 b = h.fore.xyz;
    float ra = h.aft.w;
    float rb = h.fore.w;

    float rba = rb - ra;
    float baba = dot(b - a, b - a);
    float papa = dot(p - a, p - a);
    float paba = dot(p - a, b - a) / max(baba, 1e-6);
    float x = sqrt(max(papa - paba * paba * baba, 0.0));
    float cax = max(0.0, x - (paba < 0.5 ? ra : rb));
    float cay = abs(paba - 0.5) - 0.5;
    float k = rba * rba + baba;
    float f = clamp((rba * (x - ra) + paba * baba) / max(k, 1e-6), 0.0, 1.0);
    float cbx = x - ra - f * rba;
    float cby = paba - f;
    float s = (cbx < 0.0 && cay < 0.0) ? -1.0 : 1.0;

    return s * sqrt(min(cax * cax + cay * cay * baba, cbx * cbx + cby * cby * baba)) - h.extra.x;

}

// Exact signed distance to a rounded oriented bounding box (flaps, grid fins, legs, fairings).
float PlumeBoxSdf(vec3 p, PlumeHull h) {

    vec3 rel = p - h.aft.xyz;
    vec3 ax = h.fore.xyz;
    vec3 ay = h.extra.xyz;
    vec3 az = cross(ax, ay);
    vec3 halfExt = vec3(h.aft.w, h.fore.w, h.extra.w);
    vec3 q = abs(vec3(dot(rel, ax), dot(rel, ay), dot(rel, az))) - halfExt;

    return length(max(q, 0.0)) + min(max(q.x, max(q.y, q.z)), 0.0) - h.meta.w;

}

// Dispatches between frustum slice (kind 0) and part OBB (kind 1).
float PlumeHullSdf(vec3 p, PlumeHull h) {

    return h.meta.z > 0.5 ? PlumeBoxSdf(p, h) : PlumeConeSdf(p, h);

}

// Exact ray intersection with a capped frustum (or cylinder when spread == 0):
// origin at x = 0 with radius r0, extending along unit axis to x = length with radius r0 + spread * length.
// Explicitly rejects roots on the inverted negative-radius nappe of the double cone.
bool IntersectFrustum(vec3 rayOrigin, vec3 rayDir, vec3 apex, vec3 axis, float r0, float spread, float minH, float maxH, out float tEnter, out float tExit) {

    vec3 offset = rayOrigin - apex;
    float h0 = dot(offset, axis);
    float dh = dot(rayDir, axis);

    tEnter = 0.0;
    tExit = 1e30;

    // Slab intersection along the frustum axis [minH, maxH].
    if (abs(dh) > 1e-6) {

        float t0 = (minH - h0) / dh;
        float t1 = (maxH - h0) / dh;

        tEnter = max(tEnter, min(t0, t1));
        tExit = min(tExit, max(t0, t1));

    } else if (h0 < minH || h0 > maxH) {

        return false;

    }

    if (tExit <= tEnter) {

        return false;

    }

    vec3 radial0 = offset - axis * h0;
    vec3 rayRad = rayDir - axis * dh;
    float rAt0 = r0 + spread * h0;
    float dr = spread * dh;

    float a = dot(rayRad, rayRad) - dr * dr;
    float b = dot(rayRad, radial0) - dr * rAt0;
    float c = dot(radial0, radial0) - rAt0 * rAt0;

    if (abs(a) < 1e-6) {

        if (abs(b) < 1e-6) {

            return c <= 0.0;

        }

        float root = -0.5 * c / b;

        if (b > 0.0) {

            tExit = min(tExit, root);

        } else {

            tEnter = max(tEnter, root);

        }

        return tExit > tEnter;

    }

    float disc = b * b - a * c;

    if (disc < 0.0) {

        // Ray never crosses the cone wall: valid only if we stay strictly inside the positive nappe at the slab midpoint.
        float midT = 0.5 * (tEnter + tExit);
        float midH = h0 + dh * midT;
        float midR = r0 + spread * midH;
        vec3 midRad = radial0 + rayRad * midT;

        return midR > 0.0 && dot(midRad, midRad) <= midR * midR;

    }

    float s = sqrt(disc);
    float tA = (-b - s) / a;
    float tB = (-b + s) / a;
    float tLow = min(tA, tB);
    float tHigh = max(tA, tB);

    if (a > 0.0) {

        tEnter = max(tEnter, tLow);
        tExit = min(tExit, tHigh);

        return tExit > tEnter;

    }

    // a < 0: ray is steeper than the cone angle; at most one root lies on the positive-radius nappe.
    // Evaluate f(t) = |radial(t)|^2 - r(t)^2 inside [tEnter, tExit] split at the roots.
    float fEnter = a * tEnter * tEnter + 2.0 * b * tEnter + c;
    float fExit = a * tExit * tExit + 2.0 * b * tExit + c;

    bool inEnter = fEnter <= 0.0 && (r0 + spread * (h0 + dh * tEnter)) >= 0.0;
    bool inExit = fExit <= 0.0 && (r0 + spread * (h0 + dh * tExit)) >= 0.0;

    if (inEnter && inExit) {

        return true;

    }

    if (inEnter) {

        // Exits through whichever root falls inside (tEnter, tExit).
        float cut = (tLow > tEnter && tLow < tExit) ? tLow : tHigh;

        tExit = min(tExit, cut);

        return tExit > tEnter;

    }

    if (inExit) {

        float cut = (tHigh > tEnter && tHigh < tExit) ? tHigh : tLow;

        tEnter = max(tEnter, cut);

        return tExit > tEnter;

    }

    return false;

}

// Henyey-Greenstein phase function for forward-peaked scattering in smoke and soot.
float PlumePhaseHG(float cosTheta, float g) {

    float g2 = g * g;

    return (1.0 - g2) / (4.0 * PI * pow(max(1.0 + g2 - 2.0 * g * cosTheta, 1e-4), 1.5));

}

// Cascaded sun shadow lookup, so launch towers and rockets shadow the launch steam.
float PlumeSunShadow(vec3 p) {

    int count = int(frame.shadowParams.x);

    if (count == 0) {

        return 1.0;

    }

    int cascade = ShadowCascade(ViewDepth(p));

    if (cascade >= count) {

        return 1.0;

    }

    vec4 clip = frame.shadowViewProjection[cascade] * vec4(p, 1.0);
    vec2 uv = clip.xy * 0.5 + 0.5;

    if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0))) || clip.z > 1.0) {

        return 1.0;

    }

    return texture(shadowMap, vec4(uv, float(cascade), clip.z));

}
