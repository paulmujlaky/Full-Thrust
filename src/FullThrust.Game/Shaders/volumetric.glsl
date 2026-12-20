// Participating media shared by every volume: primitives, density by kind, and lighting. Positions are render-local metres.

const int VolumeNoiseSphere = 1;
const int VolumePlume = 2;
const int VolumeCloudLayer = 3;
const int VolumeShock = 4;
const int VolumeGroundOutflow = 5;
const int VolumeCirrus = 6;
const int VolumeRain = 7;

// Mirrors VolumePrimitive in Rendering/Volumetrics/VolumePrimitive.cs.
struct VolumePrimitive {

    ivec4 kind;
    vec4 position;
    vec4 axis;
    vec4 medium;
    vec4 emission;
    vec4 params0;
    vec4 params1;
    vec4 params2;
    vec4 params3;
    ivec4 hull;

};

layout(set = 1, binding = 0) uniform sampler2D sceneDepth;
layout(set = 1, binding = 1) uniform sampler3D shapeNoise;
layout(set = 1, binding = 2) uniform sampler3D detailNoise;

layout(std430, set = 1, binding = 3) readonly buffer Volumes {

    ivec4 count;
    VolumePrimitive items[];

} volumes;

// Mirrors HullPrimitive in Rendering/Volumetrics/HullSource.cs: a capped cone from the aft centre and radius to the fore ones.
struct HullPrimitive {

    vec4 aft;
    vec4 fore;

};

layout(std430, set = 1, binding = 8) readonly buffer Hulls {

    ivec4 count;
    HullPrimitive items[128];
    int indices[512];

} hulls;

// Signed distance to a capped cone (Quilez).
float HullConeDistance(vec3 p, HullPrimitive h) {

    vec3 a = h.aft.xyz;
    vec3 b = h.fore.xyz;
    float ra = h.aft.w;
    float rb = h.fore.w;

    float rba = rb - ra;
    float baba = dot(b - a, b - a);
    float papa = dot(p - a, p - a);
    float paba = dot(p - a, b - a) / baba;
    float x = sqrt(max(papa - paba * paba * baba, 0.0));
    float cax = max(0.0, x - (paba < 0.5 ? ra : rb));
    float cay = abs(paba - 0.5) - 0.5;
    float k = rba * rba + baba;
    float f = clamp((rba * (x - ra) + paba * baba) / k, 0.0, 1.0);
    float cbx = x - ra - f * rba;
    float cby = paba - f;
    float s = (cbx < 0.0 && cay < 0.0) ? -1.0 : 1.0;

    return s * sqrt(min(cax * cax + cay * cay * baba, cbx * cbx + cby * cby * baba));

}

// Distance to the nearest hull a volume was given, and which one that is; 1e30 with none.
float HullDistance(VolumePrimitive v, vec3 p, out int nearest) {

    float best = 1e30;

    nearest = -1;

    for (int i = 0; i < v.hull.y; i++) {

        int index = hulls.indices[v.hull.x + i];
        float d = HullConeDistance(p, hulls.items[index]);

        if (d < best) {

            best = d;
            nearest = index;

        }

    }

    return best;

}

// Outward surface normal of one hull primitive, from a tetrahedron of distance taps.
vec3 HullNormal(int index, vec3 p, float epsilon) {

    HullPrimitive h = hulls.items[index];
    const vec2 k = vec2(1.0, -1.0);

    return normalize(k.xyy * HullConeDistance(p + k.xyy * epsilon, h) + k.yyx * HullConeDistance(p + k.yyx * epsilon, h) + k.yxy * HullConeDistance(p + k.yxy * epsilon, h) + k.xxx * HullConeDistance(p + k.xxx * epsilon, h));

}

struct VolumeSample {

    // Per metre.
    float extinction;
    vec3 emission;

};

// Metres covered by one volume pixel at the current sample, set while marching; noise finer than this is faded out.
float volumeFootprint = 0.0;

// Texels along each side of the noise volumes' top mips (VolumeNoise.cs).
const float ShapeNoiseSize = 128.0;
const float DetailNoiseSize = 64.0;

// Mips read this much finer than the footprint: the resolve averages away what that aliases, and a full level coarser smoothed near cloud into blobs.
const float NoiseSharpening = 1.0;

// Compute shaders have no derivatives to pick a mip, so each lookup gives its coordinate's units per metre: read at mip 0, noise far finer than a pixel aliased into moiré that radiated from below the eye.
float ShapeLod(float perMetre) {

    return max(log2(max(volumeFootprint * perMetre * ShapeNoiseSize, 1.0)) - NoiseSharpening, 0.0);

}

vec4 ShapeNoise(vec3 uvw, float perMetre) {

    return textureLod(shapeNoise, uvw, ShapeLod(perMetre));

}

// Share of a shape lookup's contrast its mip has averaged away, which begins only once a texel spans part of the noise's features: remaps and thresholds widen by it, or they stretched the mip's leftover texel differences back to full contrast in a speckled weave.
float ShapeBlur(float perMetre) {

    return smoothstep(2.0, 6.0, ShapeLod(perMetre));

}

vec4 DetailNoise(vec3 uvw, float perMetre) {

    return textureLod(detailNoise, uvw, max(log2(max(volumeFootprint * perMetre * DetailNoiseSize, 1.0)) - NoiseSharpening, 0.0));

}

// Widens every cloud by this much of the billow range; a stride looking for cloud uses it so thin edges are not stepped over.
float cloudMargin = 0.0;

// Height of the last cloud sample within its own cloud, 0 at the base to 1 at the crown, set by CloudLayer.
float cloudHeight = 0.0;

// Metres of cloud above the last cloud sample, up to the crown of its column, set by CloudLayer.
float cloudAbove = 0.0;

// How deep the last cloud sample stands inside its heap, 0 at the outline to 1 well within, set by CloudLayer: the sky reaches a heap's flanks but not its core.
float cloudCore = 0.0;

// 0 liquid droplets to 1 glaciated anvil ice crystals, and 0 fair cloud to 1 heavy hail/rain-laden storm base.
float cloudIce = 0.0;
float cloudStormDark = 0.0;

// Whether CloudLayer samples its billows: the ground shadow of whole clouds does without them.
bool cloudBillows = true;

// The first stretch of a spherical shell along a ray, from below, inside or above it. Even a ray grazing the limb from orbit is shorter than the cap.
bool ShellSegment(VolumePrimitive v, vec3 origin, vec3 direction, out float enter, out float exit) {

    const float MaxSpan = 900000.0;

    vec3 o = origin - v.params0.xyz;
    float r = length(o);
    float inner = v.params0.w;

    // params2.x: how far the layer may rise over high ground, past its nominal top.
    float outer = v.params1.x + v.params2.x;

    float outerNear;
    float outerFar;
    float innerNear;
    float innerFar;

    enter = 0.0;
    exit = 0.0;

    if (!RaySphere(o, direction, outer, outerNear, outerFar) || outerFar <= 0.0) {

        return false;

    }

    bool hitsInner = RaySphere(o, direction, inner, innerNear, innerFar);

    if (r < inner) {

        enter = innerFar;
        exit = outerFar;

    } else {

        enter = r < outer ? 0.0 : outerNear;
        exit = hitsInner && innerNear > 0.0 ? innerNear : outerFar;

    }

    exit = min(exit, enter + MaxSpan);

    return exit > enter;

}

bool PlumeSegment(VolumePrimitive v, vec3 origin, vec3 direction, out float enter, out float exit) {

    vec3 offset = origin - v.params0.xyz;
    float h = dot(offset, v.axis.xyz);
    float dh = dot(direction, v.axis.xyz);
    enter = 0.0;
    exit = 1e30;

    if (abs(dh) > 1e-6) {

        float nearCap = -h / dh;
        float farCap = (v.axis.w - h) / dh;
        enter = max(enter, min(nearCap, farCap));
        exit = max(nearCap, farCap);

    } else if (h < 0.0 || h > v.axis.w) {

        return false;

    }

    if (exit <= enter) {

        return false;

    }

    // Outside two Gaussian radii the jet contributes less than a ten-thousandth of its centre.
    float spread = 2.0 * (v.params1.x + 0.02);
    float radius = 2.0 * v.params0.w + spread * h;
    vec3 radial = offset - v.axis.xyz * h;
    vec3 ray = direction - v.axis.xyz * dh;
    float growth = spread * dh;
    float a = dot(ray, ray) - growth * growth;
    float b = dot(ray, radial) - growth * radius;
    float c = dot(radial, radial) - radius * radius;

    if (abs(a) < 1e-6) {

        if (abs(b) < 1e-6) {

            return c <= 0.0;

        }

        float hit = -0.5 * c / b;
        if (b > 0.0) {

            exit = min(exit, hit);

        } else {

            enter = max(enter, hit);

        }

        return exit > enter;

    }

    float discriminant = b * b - a * c;
    if (discriminant <= 0.0) {

        return a < 0.0;

    }

    float root = sqrt(discriminant);
    float first = (-b - root) / a;
    float second = (-b + root) / a;

    if (a > 0.0) {

        enter = max(enter, first);
        exit = min(exit, second);

    } else if (dh > 0.0) {

        enter = max(enter, first);

    } else {

        exit = min(exit, second);

    }

    return exit > enter;

}

// The wall jet of a plume striking a surface: a slab over the surface, out to position.w from the strike point.
bool WallSegment(VolumePrimitive v, vec3 origin, vec3 direction, out float enter, out float exit) {

    vec3 normal = v.params3.xyz;
    vec3 strike = v.params0.xyz + v.axis.xyz * v.params3.w;
    float strikeRadius = v.params0.w + v.params3.w * (v.params1.x + 0.02);
    float runout = v.position.w;
    float thickness = (strikeRadius * 0.45 + runout * 0.1) * 1.6 + strikeRadius * 0.3;

    float near;
    float far;

    enter = 0.0;
    exit = 0.0;

    if (!RaySphere(origin - strike, direction, runout, near, far) || far <= 0.0) {

        return false;

    }

    float height = dot(origin - strike, normal);
    float rate = dot(direction, normal);
    float low = -1e30;
    float high = 1e30;

    if (abs(rate) > 1e-6) {

        float a = (-thickness * 0.1 - height) / rate;
        float b = (thickness - height) / rate;

        low = min(a, b);
        high = max(a, b);

    } else if (height < -thickness * 0.1 || height > thickness) {

        return false;

    }

    enter = max(max(near, low), 0.0);
    exit = min(far, high);

    return exit > enter;

}

bool VolumeSegment(VolumePrimitive v, vec3 origin, vec3 direction, out float enter, out float exit) {

    float near;
    float far;

    if (v.kind.x == VolumePlume) {

        bool jet = PlumeSegment(v, origin, direction, enter, exit);

        if (v.params3.w <= 0.0) {

            return jet;

        }

        // A plume spreading over a surface also fills a thin slab around the strike point.
        float wallEnter;
        float wallExit;

        if (WallSegment(v, origin, direction, wallEnter, wallExit)) {

            enter = jet ? min(enter, wallEnter) : wallEnter;
            exit = jet ? max(exit, wallExit) : wallExit;

            return true;

        }

        return jet;

    }

    if (v.kind.x == VolumeCloudLayer || v.kind.x == VolumeCirrus || v.kind.x == VolumeRain) {

        return ShellSegment(v, origin, direction, enter, exit);

    }

    if (!RaySphere(origin - v.position.xyz, direction, v.position.w, near, far) || far <= 0.0) {

        enter = 0.0;
        exit = 0.0;

        return false;

    }

    enter = max(near, 0.0);
    exit = far;

    return true;

}

// A noisy ball of smoke: params0.x noise scale in metres.
VolumeSample NoiseSphere(VolumePrimitive v, vec3 p) {

    vec3 local = p - v.position.xyz;
    float radial = length(local) / v.position.w;

    vec4 shape = ShapeNoise(local / v.params0.x + v.params0.yzw, 1.0 / v.params0.x);
    float erosion = DetailNoise(local / (v.params0.x * 0.25), 4.0 / v.params0.x).r;

    float base = (1.0 - smoothstep(0.4, 1.0, radial)) * shape.r;
    float density = clamp(Remap(base, 0.25 + erosion * 0.2, 1.0, 0.0, 1.0), 0.0, 1.0);

    if (v.kind.w == 1) {

        float lobe = smoothstep(0.30, 0.72, shape.g);
        float shell = radial + 0.44 * (0.5 - lobe) + 0.19 * (erosion - 0.5);
        float entrained = smoothstep(0.18, 0.68, shape.r * (0.48 + 0.67 * lobe) - 0.16 * erosion);
        density = (1.0 - smoothstep(0.32, 0.89, shell)) * entrained;

    }

    VolumeSample s;

    s.extinction = density * v.medium.w;
    s.emission = v.emission.rgb * density;

    return s;

}

// Rocket exhaust: params0 nozzle exit and radius, axis direction and length, params1 spread, diamond spacing and strength.
VolumeSample Plume(VolumePrimitive v, vec3 p) {

    VolumeSample s;

    s.extinction = 0.0;
    s.emission = vec3(0.0);

    vec3 offset = p - v.params0.xyz;
    float exitRadius = v.params0.w;
    float x = dot(offset, v.axis.xyz);
    float span = v.axis.w;
    float growth = v.params1.x + 0.02;

    vec3 transverse = offset - v.axis.xyz * x;
    float r = length(transverse);

    // Gas fades out inside the cone PlumeSegment marches, so eddies never leave it ending on the wall as a hard slab.
    float bound = 2.0 * v.params0.w + 2.0 * (v.params1.x + 0.02) * max(x, 0.0);
    float window = v.params3.w > 0.0 ? 1.0 : 1.0 - smoothstep(0.55, 0.95, r / bound);

    // Where the jet strikes a surface it turns into a wall jet: distance along the surface continues the jet, height above it takes the place of radius.
    float impact = v.params3.w;

    if (impact > 0.0) {

        vec3 normal = v.params3.xyz;
        vec3 strike = p - (v.params0.xyz + v.axis.xyz * impact);
        float height = dot(strike, normal);
        float strikeRadius = exitRadius + impact * growth;

        if (height < -0.1 * strikeRadius) {

            return s;

        }

        float reach = length(strike - normal * height);
        float wallX = impact + max(reach - strikeRadius * 0.3, 0.0);
        float wallThickness = strikeRadius * 0.45 + reach * 0.1;
        float wallR = max(height, 0.0) / wallThickness * (exitRadius + wallX * growth);
        float turn = 1.0 - smoothstep(0.0, strikeRadius * 1.5, dot(strike, -v.axis.xyz));

        x = mix(x, wallX, turn);
        r = mix(r, wallR, turn);

    }

    if (x < 0.0 || x > span) {

        return s;

    }

    // Gas stops at hulls (the stage below, a neighbouring craft), thinning over a fraction of the nozzle rather than ending on the surface like a cut.
    if (v.hull.y > 0) {

        int nearest;
        float clearance = HullDistance(v, p, nearest);

        if (clearance < 0.0) {

            return s;

        }

        window *= smoothstep(0.0, exitRadius * 0.6, clearance);

    }

    float radius = exitRadius + x * growth;
    float dilution = exitRadius * exitRadius / (radius * radius);
    float spacing = max(v.params1.y, 1e-3);

    // In dense air neighbouring bells merge into one column within a few exit radii; in thin air they stay apart further.
    float merged = exitRadius * mix(4.0, 12.0, v.params1.w);

    if (v.kind.w != 0 && x < merged) {

        float ring = length(v.position.xyz);
        vec3 u = v.position.xyz / ring;
        vec3 w = cross(v.axis.xyz, u);
        float pitch = 2.0 * PI / float(abs(v.kind.w));
        float theta = atan(dot(transverse, w), dot(transverse, u));
        float angle = floor(theta / pitch + 0.5) * pitch;
        float bellDistance = length(transverse - ring * (u * cos(angle) + w * sin(angle)));
        float separate = 1.0 - smoothstep(exitRadius * 0.5, merged, x);
        float bellRadius = exitRadius - ring;
        r = mix(r, v.kind.w > 0 ? min(r, bellDistance) : bellDistance, separate);
        radius = mix(radius, bellRadius + x * (v.params1.x + 0.055), separate);
        spacing *= mix(1.0, bellRadius / exitRadius, separate);

    }

    // Eddies stretch along the jet; isotropic cells read as a string of beads.
    vec3 flow = transverse / (exitRadius * 3.0) + v.axis.xyz * (x / (exitRadius * 14.0) - frame.exposure.w * 6.0);
    vec4 eddy = ShapeNoise(flow, 1.0 / (exitRadius * 3.0));
    float mixing = smoothstep(0.0, span * 0.35, x);
    float edge = r / radius + mixing * (eddy.r - 0.5) * 1.35;
    float profile = exp(-2.5 * edge * edge);
    float along = (1.0 - x / span) * (1.0 - x / span) * smoothstep(0.0, exitRadius * 0.3, x);

    // Turbulence streams downstream with the flow and grows with distance from the nozzle.
    float turbulence = mix(1.0, eddy.g * 1.8, mixing);

    float density = profile * dilution * along * turbulence;

    // Mach disks: a compact knot on the axis at the end of each shock cell, gone within a few cells as the jet mixes out.
    float cell = x / spacing;
    float knot = (fract(cell + 0.5) - 0.5) * spacing / max(0.35 * exitRadius, 1e-3);
    float disk = exp(-knot * knot - pow(r / max(0.45 * radius, 1e-4), 2.0));
    float diamonds = v.params1.z * 0.45 * disk * exp(-cell / 1.6) * smoothstep(0.3, 0.7, cell) * along;

    // A white-hot core near the nozzle inside a cooler sheath; params2 holds the sheath colour and core whiteness.
    vec3 white = vec3(dot(v.emission.rgb, vec3(0.2126, 0.7152, 0.0722)));
    float core = exp(-4.0 * (r * r) / (radius * radius)) * exp(-x / (span * 0.3));
    vec3 tint = mix(vec3(1.0), v.params2.rgb, smoothstep(0.3, 1.0, r / radius));
    vec3 hot = mix(v.emission.rgb * tint, white, core * v.params2.w) * (0.3 + 0.7 * exp(-x / (span * 0.25)));

    s.extinction = density * v.medium.w;
    // Afterburning keeps the exhaust glowing as it spreads, so emission thins more slowly than mass.
    float cooling = pow(dilution, mix(0.5, 1.13, v.params1.w));
    s.emission = hot * profile * cooling * along * turbulence + mix(v.emission.rgb, white, 0.6) * diamonds * 0.85;

    // In thin air the flow fans out widely, but its hot inviscid core stays narrow for many exit diameters; the fan is left as a faint halo.
    float thin = v.params1.w;

    if (thin > 0.0) {

        // A vacuum fan is bright along the axis and dim at wide angles, so its near-flat cone never shows as an edge.
        float tangent = r / max(x, exitRadius);
        float fan = mix(1.0, exp(-1.5 * tangent * tangent), thin);

        s.extinction *= fan;
        s.emission *= fan;

        float coreRadius = exitRadius + x * 0.07;
        float coreProfile = exp(-2.5 * (r * r) / (coreRadius * coreRadius));
        float coreDilution = exitRadius * exitRadius / (coreRadius * coreRadius);
        float coreAlong = exp(-x / (exitRadius * 18.0)) * smoothstep(0.0, exitRadius * 0.3, x);
        vec3 coreGlow = mix(v.emission.rgb * mix(vec3(1.0), v.params2.rgb, smoothstep(0.2, 1.0, r / coreRadius)), white, v.params2.w * exp(-x / (exitRadius * 6.0)));

        s.emission = mix(s.emission, s.emission * 0.35 + coreGlow * coreProfile * sqrt(coreDilution) * coreAlong * turbulence, thin);

    }

    s.extinction *= window;
    s.emission *= window;

    return s;

}

// Spreads the noise channels (measured: billows 0.785 +- 0.035, Perlin-Worley 0.66 +- 0.045, Worley 0.47 +- 0.11) to nearly uniform 0..1.
// Each spreads full-detail noise nearly evenly over 0 to 1; blur (ShapeBlur) widens the window about its middle as a mip draws the lookup towards its mean, which then maps near one half.
float UniformBillows(vec4 shape, float blur) {

    float fbm = shape.g * 0.625 + shape.b * 0.25 + shape.a * 0.125;

    return smoothstep(0.705 - 0.2 * blur, 0.865 + 0.2 * blur, Remap(shape.r, fbm - 1.0, 1.0, 0.0, 1.0));

}

float UniformPerlinWorley(float r, float blur) {

    return smoothstep(0.57 - 0.25 * blur, 0.76 + 0.25 * blur, r);

}

float UniformWorley(float g, float blur) {

    return smoothstep(0.25 - 0.3 * blur, 0.7 + 0.3 * blur, g);

}

// Fixed rotations that keep the cloud noise octaves from sharing axes, so their tiles never line up.
const mat3 CloudTurnA = mat3(0.7986, 0.6018, 0.0, -0.3622, 0.4806, 0.7986, 0.4806, -0.6378, 0.6018);
const mat3 CloudTurnB = mat3(0.3256, -0.9455, 0.0, 0.8269, 0.2848, 0.4848, -0.4584, -0.1578, 0.8746);

// Density across the shell (h from 0 at the base to 1 at the top) for a cloud reaching up to top: cumulus have flat bases and round crowns, stratus are even slabs.
float CloudProfile(float h, float top, float cumuliform) {

    float base = smoothstep(0.0, mix(0.06, 0.025, cumuliform), h);
    float crown = 1.0 - smoothstep(top * mix(0.7, 0.3, cumuliform), top, h);

    return base * crown;

}

// The layer drifts east round the body's axis with its wind: one turn for every eye, so no cloud changes shape because the camera moved.
vec3 CloudDrifted(vec3 body) {

    return vec3(body.x * weather.shapeDrift.w - body.z * weather.detailDrift.w, body.y, body.x * weather.detailDrift.w + body.z * weather.shapeDrift.w);

}

struct CloudColumn {

    float cover;
    float heaped;
    float depth;
    float lift;
    float local;
    float size;
    float top;

    // Nearly uniform over 0 to 1 across the mesoscale groups: the part of it above 1 - local is where cloud stands once the heaps are too small to see.
    float grain;

    // Storm structure from StormMap: anvil canopy, updraft tower core, leading shelf/scud, and precipitation intensity.
    float anvil;
    float core;
    float shelf;
    float precip;

};

// Extinction per metre of solid cloud: cumulus and storm cores hold far more liquid water than thin decks.
float CloudExtinction(VolumePrimitive v, float heaped, float stormCore) {

    return v.medium.w * mix(1.0, 1.5, heaped) * (1.0 + 0.65 * stormCore);

}

// Metres from the nominal cloud base to the tropopause top, and the radius past which no lifted cloud reaches.
float CloudThickness(VolumePrimitive v) {

    return max(v.params1.x - (v.params0.w + v.params2.y), 1000.0);

}

float CloudOuter(VolumePrimitive v) {

    return v.params1.x + v.params2.x;

}

void CloudColumnFields(VolumePrimitive v, inout CloudColumn c, vec3 drifted, float r);

// The anvil canopy's top in a column, before its billows: flat at the tropopause over tens of kilometres, swelling into the overshooting dome over the updraft and heaving gently with the mesoscale groups.
float AnvilTop(CloudColumn c) {

    return min(mix(0.86, 0.9, c.anvil) + 0.075 * smoothstep(0.55, 0.95, c.core) + (c.size - 0.5) * 0.05 + (c.grain - 0.5) * 0.03, 0.995);

}

float AnvilBottom(CloudColumn c) {

    return mix(0.7, 0.56, c.anvil);

}

// The column over body, a point of the body-fixed frame at radius r; cover below 0.01 leaves the rest clear.
CloudColumn CloudColumnAt(VolumePrimitive v, vec3 body, float r) {

    CloudColumn c = CloudColumn(0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.5, 0.0, 0.0, 0.0, 0.0);
    vec4 systems = WeatherSystems(body);
    vec4 storm = StormSystems(body) * v.params1.y;

    c.cover = clamp(max(systems.a * v.params1.y, max(storm.r * 0.92, max(storm.g, storm.b * 0.85))), 0.0, 1.0);
    c.lift = ClimateLayer0(body).r;
    c.anvil = storm.r;
    c.core = storm.g;
    c.shelf = storm.b;
    c.precip = storm.a;

    if (c.cover < 0.01) {

        return c;

    }

    c.depth = max(systems.r, max(storm.g, storm.r * 0.85));
    c.heaped = smoothstep(0.15, 0.55, max(systems.b, storm.g * 0.85));

    CloudColumnFields(v, c, CloudDrifted(body), r);

    return c;

}

// The mesoscale fields of a column at a point of the drifted frame, radius r: groups, lanes and towers, over the weather map's share already in it.
void CloudColumnFields(VolumePrimitive v, inout CloudColumn c, vec3 drifted, float r) {

    if (c.cover < 0.01) {

        return;

    }

    float depth = c.depth;
    float cover = c.cover;
    float heaped = c.heaped;

    // Horizontal fields are read on the base sphere, so the whole column above a point shares them.
    vec3 ground = drifted * (v.params0.w / r) * v.params2.z;

    // Two warped mesoscale octaves at incommensurate scales and rotations gather cloud into groups and lanes with no visible tile.
    float scale = v.params2.z;
    vec4 region = ShapeNoise(CloudTurnA * ground * 0.0113 + vec3(0.13, 0.37, 0.71), 0.0113 * scale);
    vec3 bent = ground + (region.gba - 0.5) * 6.0;

    // The broad octave is drawn out along the mostly zonal low-level flow, lining cumulus up into streets.
    vec3 east = normalize(vec3(drifted.z, 0.0, -drifted.x) + vec3(1e-4, 0.0, 0.0));
    vec3 streets = bent - east * (dot(bent, east) * 0.45);
    vec4 broad = ShapeNoise(CloudTurnA * streets * 0.071 + 0.37, 0.071 * scale);
    vec4 mid = ShapeNoise(CloudTurnB * bent * 0.19 + 0.71 + 0.5 * (broad.gba - 0.5), 0.19 * scale);

    float regionBlur = ShapeBlur(0.0113 * scale);
    float broadBlur = ShapeBlur(0.071 * scale);
    float midBlur = ShapeBlur(0.19 * scale);

    float meso = clamp((UniformPerlinWorley(broad.r, broadBlur) * 0.6 + UniformWorley(mid.g, midBlur) * 0.4 - 0.5) * 1.5 + 0.5, 0.0, 1.0);
    float towers = UniformPerlinWorley(mid.r, midBlur) * 0.6 + UniformPerlinWorley(broad.r, broadBlur) * 0.4;

    // The groups move cover between neighbourhoods without changing its mean, and fade once a pixel spans them.
    float mesoWeight = 1.0 - smoothstep(8000.0, 30000.0, volumeFootprint);

    // Between the groups and the weather map's systems, cloud thickens and thins a little over a hundred kilometres; the map itself carries the larger structure, so this stays a gentle grain rather than holes.
    float regional = (UniformPerlinWorley(region.r, regionBlur) - 0.5) * (1.0 - smoothstep(50000.0, 200000.0, volumeFootprint));
    float size = smoothstep(0.35, 0.85, meso * 0.5 + towers * 0.5);

    // Three roughly uniform octaves summed, spread back to nearly uniform: groups of a few kilometres inside clusters of tens.
    c.grain = clamp((UniformPerlinWorley(broad.r, broadBlur) * 0.5 + UniformWorley(mid.g, midBlur) * 0.3 + UniformPerlinWorley(region.r, regionBlur) * 0.2 - 0.5) * 1.6 + 0.5, 0.0, 1.0);
    c.local = clamp(cover + ((meso - 0.5) * mix(0.3, 0.6, heaped) * mesoWeight + regional * 0.12) * min(cover * 3.0, 1.0) * (1.0 - cover * cover), 0.0, 1.0);

    // Constant street spacing: dividing planet-scale distance north by a spatially varying wavelength phase-amplifies weather-map gradients into sharp lat/lon streaks.
    const float StreetSpacing = 3800.0;

    float organised = heaped * min(cover * 4.0, 1.0) * (1.0 - smoothstep(0.55, 0.8, cover));
    float streetWeight = organised * (1.0 - smoothstep(0.22, 0.34, depth)) * smoothstep(0.4, 0.6, UniformPerlinWorley(region.r, regionBlur)) * (1.0 - smoothstep(StreetSpacing * 0.15, StreetSpacing * 0.4, volumeFootprint));
    float cellWeight = organised * smoothstep(0.26, 0.36, depth) * (1.0 - smoothstep(0.55, 0.7, depth)) * (1.0 - smoothstep(6000.0, 16000.0, volumeFootprint));
    float organisation = 0.0;

    if (streetWeight > 0.0) {

        // Rows follow the mostly zonal flow, meandering with the regional field; distance north in metres keeps their spacing true at every latitude.
        float north = asin(clamp(drifted.y / r, -1.0, 1.0)) * v.params0.w + (region.g - 0.5) * 9000.0 + (broad.g - 0.5) * 1400.0;

        organisation += 0.5 * cos(2.0 * PI * fract(north / StreetSpacing)) * streetWeight;

    }

    if (cellWeight > 0.0) {

        float walls = 1.0 - UniformWorley(ShapeNoise(CloudTurnB * ground * 0.03 + vec3(0.53, 0.11, 0.29), 0.03 * scale).g, ShapeBlur(0.03 * scale));

        organisation += (smoothstep(0.3, 0.75, walls) - 0.5) * cellWeight;

    }

    c.local = clamp(c.local * (1.0 + 1.6 * organisation), 0.0, 1.0);
    c.size = size;

    // Standard fair/frontal clouds occupy the lower half of the 12.4 km troposphere shell; storm cores and anvils soar to the tropopause.
    float standardTop = mix(0.06, 0.56, depth * depth * 0.45 + depth * 0.55) * mix(1.0, (0.48 + 0.62 * towers) * mix(0.82, 1.15, size), heaped);
    float stormTop = max(c.anvil > 0.04 ? AnvilTop(c) + 0.035 : 0.0, c.core * (0.86 + 0.14 * smoothstep(0.35, 0.85, towers)));

    c.top = clamp(max(standardTop, stormTop), 0.06, 1.0);

}

// The top CloudColumnFields gives on average over its towers: the weather map's share alone, smooth over tens of kilometres.
float CloudMeanTop(CloudColumn c) {

    float standardTop = mix(0.06, 0.56, c.depth * c.depth * 0.45 + c.depth * 0.55) * mix(1.0, 0.78, c.heaped);

    return clamp(max(standardTop, max(c.anvil * 0.92, c.core * 0.94)), 0.06, 1.0);

}
// The column a share of the way from one to another: a march describes columns at knots along its ray and blends between them, so nothing steps where a new one is read.
CloudColumn CloudColumnBetween(CloudColumn a, CloudColumn b, float share) {

    return CloudColumn(
        mix(a.cover, b.cover, share),
        mix(a.heaped, b.heaped, share),
        mix(a.depth, b.depth, share),
        mix(a.lift, b.lift, share),
        mix(a.local, b.local, share),
        mix(a.size, b.size, share),
        mix(a.top, b.top, share),
        mix(a.grain, b.grain, share),
        mix(a.anvil, b.anvil, share),
        mix(a.core, b.core, share),
        mix(a.shelf, b.shelf, share),
        mix(a.precip, b.precip, share));

}

// The column under a point of a ray.
CloudColumn CloudColumnOn(VolumePrimitive v, vec3 origin, vec3 direction, float t) {

    vec3 relative = origin + direction * t - v.params0.xyz;

    return CloudColumnAt(v, QuaternionRotate(v.axis, relative), length(relative));

}

// A column whose weather map share came from knots, with its mesoscale fields read at p itself: what a cloud sample must use, so the cloud at p is a function of p and time alone.
CloudColumn CloudColumnHere(VolumePrimitive v, CloudColumn c, vec3 p) {

    vec3 relative = p - v.params0.xyz;

    CloudColumnFields(v, c, CloudDrifted(QuaternionRotate(v.axis, relative)), length(relative));

    return c;

}

// How strongly a point belongs to a heap, nearly uniform over 0 to 1, so cover is the share of ground above 1 - cover. Read halfway between the base sphere and the point's own height: a heap leans and bulges as it rises without tearing into layers. Nothing shifts the lookup: an offset that varies from place to place folds the noise along its creases into shards.
float CloudHeap(VolumePrimitive v, CloudColumn c, vec3 drifted, float r) {

    float base = v.params0.w + c.lift;
    float lifted = base + (r - base) * 0.5;
    vec3 q = drifted * (lifted / r) * v.params2.z;
    float cells = UniformWorley(ShapeNoise(CloudTurnB * q * 0.34 + 0.21, 0.34 * v.params2.z).g, ShapeBlur(0.34 * v.params2.z));
    float masses = UniformPerlinWorley(ShapeNoise(CloudTurnA * q * 0.16 + 0.63, 0.16 * v.params2.z).r, ShapeBlur(0.16 * v.params2.z));

    // Dense groups grow fewer, broader heaps than their fringes.
    return clamp((mix(cells, masses, mix(0.45, 0.75, c.size)) - 0.5) * 1.15 + 0.5, 0.0, 1.0);

}

// The share of a pixel's footprint under cloud where its heaps are too small to draw one by one: the same heaps, softened to what the pixel resolves, then only their mean. From orbit that keeps fields, streets and cells where a plain average would lay a veil.
float CloudFraction(CloudColumn c, float heap, float scale) {

    float clustered = c.heaped * (1.0 - smoothstep(2500.0, 9000.0, volumeFootprint));

    // Past the heaps, broken cover is groups of cloud with clear lanes between, never an even veil; from orbit keep thin margins translucent instead of hardening them into cutouts.
    float spread = max(clamp(volumeFootprint / 20000.0, 0.03, 0.5), 0.5 * ShapeBlur(0.19 * scale));
    float grouped = smoothstep(1.0 - c.local - spread, 1.0 - c.local + spread, c.grain);
    float mean = mix(mix(c.local, grouped, smoothstep(1500.0, 4000.0, volumeFootprint)), c.local, smoothstep(9000.0, 40000.0, volumeFootprint));

    if (clustered <= 0.0) {

        return mean;

    }

    float soft = max(clamp(volumeFootprint * scale * 0.3, 0.05, 0.45), 0.5 * ShapeBlur(0.45 * scale));

    return mix(mean, smoothstep(1.0 - c.local - soft, 1.0 - c.local + soft, heap), clustered);

}

// How far inside a heap a point of the heap field stands: 0 on its outline, 1 at the core of the largest.
float CloudRise(CloudColumn c, float heap) {

    return (heap - 1.0 + c.local) / max(c.local * 1.2, 0.2);

}

// Smooth rounded dome height from rise (inverse of pow(upward, 1.8)), avoiding pointed cone tips.
float CloudCrest(float rise) {

    return pow(clamp(rise, 0.0, 1.0), 0.555);

}

// Vertical density envelope for fair cumulus, towering congestus, and stratus decks.
float CloudTypeProfile(float u, float heaped, float depth) {

    // Stratus decks stay flat-topped slabs; cumulus congestus bulge into rounded mid-upper turrets.
    float baseRamp = mix(0.14, 0.06, heaped);
    float crownStart = mix(0.68, mix(0.46, 0.62, depth), heaped);
    float base = smoothstep(0.0, baseRamp, u);
    float crown = 1.0 - smoothstep(crownStart, 1.0, u);
    float bulge = mix(1.0, 0.85 + 0.3 * sin(clamp(u, 0.0, 1.0) * PI), heaped * depth);

    return base * crown * bulge;

}

// Cloud at p: combines fair/frontal regimes with towering cumulonimbus cores, glaciated anvil canopies, mammatus pouches, and low shelf/arcus clouds.
VolumeSample CloudDensity(VolumePrimitive v, CloudColumn column, vec3 p) {

    VolumeSample s;

    s.extinction = 0.0;
    s.emission = vec3(0.0);

    vec3 relative = p - v.params0.xyz;
    float r = length(relative);
    float baseRadius = v.params0.w + v.params2.y + column.lift;
    float thickness = CloudThickness(v);
    float h = (r - baseRadius) / thickness;
    float minH = -v.params2.y / thickness;

    if (h <= minH || h >= 1.02 || column.cover < 0.01) {

        return s;

    }

    float heaped = column.heaped;
    float local = column.local;
    float top = column.top;

    cloudAbove = max(top - max(h, 0.0), 0.0) * thickness;
    cloudCore = 0.0;
    cloudIce = 0.0;
    cloudStormDark = 0.0;

    if (h > top + 0.03) {

        return s;

    }

    vec3 drifted = CloudDrifted(QuaternionRotate(v.axis, relative));
    float scale = v.params2.z;

    // Each octave gives way only once a pixel spans a third of its wavelength or more: fading features still several pixels across made the field reshape whenever the eye drew nearer or further.
    float billowWeight = cloudBillows ? 1.0 - smoothstep(0.3, 0.65, volumeFootprint * scale) : 0.0;
    float heapWeight = 1.0 - smoothstep(1.0, 2.0, volumeFootprint * scale);
    float detailWeight = cloudBillows ? 1.0 - smoothstep(0.3, 0.65, volumeFootprint * v.params2.w) : 0.0;

    float heap = CloudHeap(v, column, drifted, r);
    float u = clamp(h / max(top, 0.02), 0.0, 1.0);
    float density = 0.0;
    float iceMix = 0.0;
    float stormDark = 0.0;

    cloudHeight = u;

    if (heapWeight > 0.0) {

        float shapeNoiseValue = 0.5;
        vec4 billowRaw = vec4(0.5);

        if (billowWeight > 0.0) {

            vec3 b = drifted * scale - vec3(0.0, weather.shapeDrift.y, 0.0);
            float primaryScale = mix(0.95, 1.15, heaped);
            float secondaryScale = mix(2.0, 2.45, heaped);

            billowRaw = ShapeNoise(b * primaryScale, primaryScale * scale);

            float b1 = UniformBillows(billowRaw, ShapeBlur(primaryScale * scale));
            float b2 = UniformBillows(ShapeNoise(CloudTurnA * b * secondaryScale + 0.37, secondaryScale * scale), ShapeBlur(secondaryScale * scale));

            shapeNoiseValue = mix(0.5, mix(b1, b2, mix(0.28, 0.42, heaped)), billowWeight);

        }

        // 1. Standard cumulus / stratocumulus / stratus / congestus body.
        float standardTop = min(top, mix(0.06, 0.58, column.depth * column.depth * 0.45 + column.depth * 0.55));
        float baseDensity = 0.0;
        float uLocal = u;

        if (h > 0.0 && h < standardTop + 0.02) {

            float spread = mix(0.24, 0.26, heaped);
            float horizontal = smoothstep(1.0 - local - spread - cloudMargin, 1.0 - local + spread - cloudMargin, heap);
            float localTop = mix(1.0, pow(max(horizontal, 1e-4), 1.32), heaped);
            float uStd = clamp(h / max(standardTop * localTop, 0.02), 0.0, 1.0);
            float profile = CloudTypeProfile(uStd, heaped, column.depth) * smoothstep(0.0, 0.12, localTop);
            float envelope = horizontal * profile;
            float base = envelope > 0.0 ? clamp(Remap(shapeNoiseValue, 1.0 - envelope, 1.0, 0.0, 1.0), 0.0, 1.0) : 0.0;

            baseDensity = base * mix(0.5, 1.0, smoothstep(0.0, 0.22, uStd)) * mix(1.0, 1.35, heaped);
            uLocal = uStd;

        }

        // 2. Towering Cumulonimbus updraft column & overshooting dome (reaches tropopause).
        float towerDensity = 0.0;

        if (column.core > 0.04 && h > -0.018 && h < 1.01) {

            // Most of the core stops under the anvil; only its heart punches through as the overshooting dome.
            float coreTop = mix(0.8, 0.88, smoothstep(0.35, 0.8, column.core)) + 0.1 * smoothstep(0.75, 0.98, column.core);
            float uCore = clamp((h + 0.015) / max(coreTop + 0.015, 0.1), 0.0, 1.0);
            float coreBase = smoothstep(0.0, 0.045, uCore);

            // Narrow convective waist flares slightly near the upper anvil neck, then caps in a crisp overshooting turret dome.
            float waist = 0.78 + 0.28 * smoothstep(0.45, 0.82, uCore);
            float crownTaper = 1.0 - smoothstep(0.76, 1.0, uCore);
            float coreMask = smoothstep(0.18, 0.85, column.core * waist + (heap - 0.5) * 0.42);
            float coreEnv = coreBase * crownTaper * coreMask;

            if (coreEnv > 0.0) {

                float turret = clamp(Remap(shapeNoiseValue, 1.0 - coreEnv * 1.12, 1.0, 0.0, 1.0), 0.0, 1.0);

                towerDensity = turret * 1.48 * mix(0.7, 1.0, smoothstep(0.0, 0.18, uCore));

                // Upper third of cumulonimbus freezes into ice crystals; lower base darkens heavily.
                iceMix = max(iceMix, smoothstep(0.58, 0.84, uCore) * step(0.02, towerDensity));
                stormDark = max(stormDark, column.core * (1.0 - smoothstep(0.0, 0.34, uCore)) * clamp(towerDensity * 1.5, 0.0, 1.0));

            }

        }

        // 3. Glaciated Anvil Canopy (Incus) & trailing Mammatus pouches.
        float anvilDensity = 0.0;

        if (column.anvil > 0.04 && h > 0.46 && h < 1.0) {

            float anvilBottom = AnvilBottom(column);
            float anvilTop = AnvilTop(column);

            // Mammatus pouches: smooth downward-bulging cellular lobes hanging from the underside of mature anvils away from the updraft core.
            float mammatusMask = smoothstep(0.32, 0.82, column.anvil) * (1.0 - smoothstep(0.25, 0.65, column.core));
            float mammatusDrop = 0.0;

            if (mammatusMask > 0.04 && h < 0.72 && billowWeight > 0.0) {

                vec3 mamCoord = drifted * scale * 2.15;
                float lobes = 1.0 - UniformWorley(ShapeNoise(CloudTurnB * mamCoord + 0.19, 2.15 * scale).g, ShapeBlur(2.15 * scale));

                mammatusDrop = 0.068 * mammatusMask * smoothstep(0.28, 0.85, lobes) * billowWeight;

            }

            // The top is a sharp lumpy surface a few hundred metres deep, boiling where the billows rise, rather than a haze that thins over kilometres.
            float lumps = (shapeNoiseValue - 0.5) * 0.06;
            float lowEdge = smoothstep(anvilBottom - mammatusDrop - 0.03, anvilBottom + 0.09, h - lumps * 0.5);
            float below = anvilTop + lumps - h;
            float flatCap = smoothstep(-0.004, 0.025, below);

            // Anvil ice fibres stretch downwind along upper-level shear rather than forming round cauliflower lumps.
            vec3 shear = length(weather.upperWind.xyz) > 0.1 ? normalize(weather.upperWind.xyz) : vec3(1.0, 0.0, 0.0);
            vec3 icePos = drifted * scale;
            vec3 shearedPos = icePos - shear * (dot(icePos, shear) * 0.52);
            float iceFibres = billowWeight > 0.0
                ? UniformPerlinWorley(ShapeNoise(CloudTurnA * shearedPos * 0.85 + 0.43, 0.85 * scale).r, ShapeBlur(0.85 * scale))
                : 0.55;

            // The cap cuts the canopy after its fibres are carved, so the top is a surface rather than kilometres of thinning fringe that grazing rays would wade through.
            float anvilEnv = column.anvil * lowEdge * step(-0.004, below) * mix(0.72, 1.0, smoothstep(0.2, 0.8, heap));

            if (anvilEnv > 0.0) {

                float fibrous = clamp(Remap(mix(shapeNoiseValue, iceFibres, 0.65), 1.0 - anvilEnv * 1.18, 1.0, 0.0, 1.0), 0.0, 1.0);

                // Glaciated ice is optically thin inside, so the fibres show from within; the top skin stays dense, so rays from above stop in it quickly.
                float skin = 1.0 - smoothstep(0.015, 0.08, below);

                anvilDensity = fibrous * flatCap * mix(0.6, 1.3, skin);
                iceMix = max(iceMix, clamp(fibrous * 2.0, 0.0, 1.0));
                stormDark = max(stormDark, mammatusMask * (1.0 - smoothstep(anvilBottom - 0.06, anvilBottom + 0.08, h)) * 0.4);

            }

        }

        // 4. Leading Shelf / Arcus Cloud & brooding rain scud (Pannus) dipping below the nominal cloud base.
        float shelfDensity = 0.0;

        if (column.shelf > 0.04 && h < 0.14) {

            float shelfLow = mix(0.0, minH * 0.92, column.shelf);
            float shelfHigh = 0.05 + 0.07 * column.shelf;
            float uShelf = clamp((h - shelfLow) / max(shelfHigh - shelfLow, 0.02), 0.0, 1.0);

            // Layered horizontal outflow terraces give real arcus/shelf clouds their dramatic stacked-wedge silhouette.
            float terrace = 0.72 + 0.28 * sin(uShelf * 13.5 + shapeNoiseValue * 3.2);
            float wedge = smoothstep(0.0, 0.18, uShelf) * (1.0 - smoothstep(0.55, 1.0, uShelf));
            float shelfEnv = column.shelf * wedge * terrace * smoothstep(0.15, 0.78, heap + 0.28 * column.shelf);

            if (shelfEnv > 0.0) {

                shelfDensity = clamp(Remap(shapeNoiseValue, 1.0 - shelfEnv * 1.15, 1.0, 0.0, 1.0), 0.0, 1.0) * 1.32;
                stormDark = max(stormDark, column.shelf * clamp(shelfDensity * 1.6, 0.0, 1.0));

            }

        }

        density = max(max(baseDensity, towerDensity), max(anvilDensity, shelfDensity));
        cloudCore = clamp(max(density * 0.85, max(towerDensity * 0.95, shelfDensity * 0.9)) * (1.0 - 0.32 * u), 0.0, 1.0);
        cloudHeight = mix(u, mix(uLocal, u, clamp(column.core + column.anvil, 0.0, 1.0)), heapWeight);
        cloudIce = iceMix;
        cloudStormDark = clamp(stormDark + column.precip * (1.0 - smoothstep(0.0, 0.28, h)) * 0.55, 0.0, 1.0);

        // Erosion past the pixel's reach keeps its mean depth rather than easing off, so cloud far off is cut back as much as the same cloud up close.
        if (density > 0.02 && cloudBillows) {

            float fbm = 0.5;

            if (detailWeight > 0.0) {

                vec3 d = drifted.zxy * v.params2.w + weather.detailDrift.zxy;
                vec4 detail = DetailNoise(d, v.params2.w);

                fbm = detail.r * 0.625 + detail.g * 0.25 + detail.b * 0.125;

                float fineWeight = 1.0 - smoothstep(0.11, 0.23, volumeFootprint * v.params2.w);

                if (fineWeight > 0.0) {

                    float fine = DetailNoise(CloudTurnA * d * 2.8 + 0.41, 2.8 * v.params2.w).r;

                    fbm = mix(fbm, fbm * 0.58 + fine * 0.42, fineWeight);

                    // Within a kilometre or so, as when flying through a cloud, a still finer octave keeps the wisps from melting into a blur.
                    float closeWeight = 1.0 - smoothstep(0.035, 0.076, volumeFootprint * v.params2.w);

                    if (closeWeight > 0.0) {

                        float close = DetailNoise(CloudTurnB * d * 8.5 + 0.77, 8.5 * v.params2.w).r;

                        fbm = mix(fbm, fbm * 0.7 + close * 0.3, closeWeight);

                    }

                }

                fbm = mix(0.5, fbm, detailWeight);

            }

            float crowned = smoothstep(0.08, 0.42, cloudHeight);
            float detailShape = mix(fbm, 1.0 - fbm, crowned);
            // Ice anvils keep softer fibrous erosion; liquid cumulus & storm turrets carve sharp cauliflower edges.
            float erode = mix(mix(0.32, 0.56, heaped), 0.22, iceMix);

            density = clamp(Remap(density, detailShape * erode * (1.0 - 0.35 * density), 1.0, 0.0, 1.0), 0.0, 1.0);
            density = smoothstep(0.0, mix(0.92, 0.84, heaped), density);

        }

    }

    float ext = CloudExtinction(v, heaped, column.core);
    float inside = 0.6 * CloudProfile(max(h, 0.0), top, heaped) * ext;
    float fraction = CloudFraction(column, heap, scale);
    float path = max(top * thickness, 1.0);
    float filtered = -log(max(1.0 - fraction + fraction * exp(-inside * path), 1e-4)) / path;

    if (heapWeight <= 0.0) {

        cloudHeight = clamp(max(h, 0.0) / max(top, 0.02), 0.0, 1.0);
        cloudIce = smoothstep(0.55, 0.85, cloudHeight) * max(column.anvil, column.core * 0.7);
        cloudStormDark = column.precip * (1.0 - cloudHeight) * 0.6;

    }

    s.extinction = mix(filtered, density * ext, heapWeight);

    return s;

}

// Volumetric precipitation curtains below cloud bases: rain shafts, virga over arid land, blizzard snow walls, and haboob dust fronts.
VolumeSample Rain(VolumePrimitive v, vec3 p) {

    VolumeSample s;

    s.extinction = 0.0;
    s.emission = vec3(0.0);

    vec3 relative = p - v.params0.xyz;
    float r = length(relative);
    vec3 body = QuaternionRotate(v.axis, relative);
    vec4 clim0 = ClimateLayer0(body);
    vec4 clim1 = ClimateLayer1(body);

    float top = v.params1.x + clim0.r;
    float h = (r - v.params0.w) / (top - v.params0.w);

    if (h <= 0.0 || h >= 1.0) {

        return s;

    }

    vec3 up = body / r;
    float below = (1.0 - h) * (top - v.params0.w);
    vec3 windBody = QuaternionRotate(v.axis, weather.wind.xyz);
    float fallRate = mix(7.2, 2.4, WeatherSnowFraction());
    vec3 source = body - (windBody - up * dot(windBody, up)) * below / fallRate;

    vec4 systems = WeatherSystems(source);
    vec4 storm = StormSystems(source);
    float precipitation = WeatherPrecipitation(systems, storm) * v.params1.y;
    float dustStorm = WeatherDustFraction();

    // Dust walls hug the lowest 1.2 km above ground rather than hanging from the cloud base.
    if (dustStorm > 0.25) {

        float dustH = (r - v.params0.w - 400.0) / 1400.0;

        if (dustH > 0.0 && dustH < 1.0) {

            vec3 dCell = CloudDrifted(body) * v.params2.z * 0.85;
            float rolls = smoothstep(0.25, 0.78, ShapeNoise(dCell * 0.6 + vec3(0.0, weather.detailDrift.y * 0.5, 0.0), 0.6 * v.params2.z).r);
            float dustProfile = (1.0 - smoothstep(0.55, 1.0, dustH)) * smoothstep(0.0, 0.08, dustH);

            s.extinction = max(s.extinction, dustStorm * rolls * dustProfile * v.medium.w * 1.4);

        }

    }

    if (precipitation <= 0.01) {

        return s;

    }

    vec3 cell = CloudDrifted(source) * v.params2.z;
    vec3 column = cell - up * dot(cell, up) * mix(0.88, 0.65, WeatherSnowFraction());
    float shafts = smoothstep(0.26, 0.72, ShapeNoise(column * 0.45, 0.45 * v.params2.z).r);
    float curtains = DetailNoise(column * 1.7 + vec3(0.0, weather.detailDrift.y, 0.0), 1.7 * v.params2.z).g;

    // Arid air evaporates rain before it reaches the ground (virga); moist storms drive solid rain walls all the way to the surface.
    float virga = clim1.g * (1.0 - WeatherWetness()) * (1.0 - storm.g * 0.6);
    float reachGround = mix(mix(0.55, 1.0, h), smoothstep(0.25, 0.85, h), virga);
    float density = precipitation * shafts * reachGround * (0.55 + 0.45 * curtains) * smoothstep(0.0, 0.05, 1.0 - h);

    s.extinction = max(s.extinction, density * v.medium.w);

    return s;

}

// How far the next shock sample can move without stepping over the glowing sheet, set by Shock.
float shockStep = 1e30;

// Shock layer around the hulls the volume was given: a glowing sheet standing off every windward face by a sliver of the nose radius (params0.w), streaming down axis.xyz.
VolumeSample Shock(VolumePrimitive v, vec3 p) {

    VolumeSample s;

    s.extinction = 0.0;
    s.emission = vec3(0.0);

    float nose = v.params0.w;
    int nearest;
    float d = HullDistance(v, p, nearest);

    shockStep = 1e30;

    if (nearest < 0) {

        return s;

    }

    if (d < 0.0) {

        shockStep = max(-d, nose * 0.02);

        return s;

    }

    vec3 downstream = v.axis.xyz;
    vec3 normal = HullNormal(nearest, p, max(nose * 0.01, 0.005));
    float facing = dot(normal, -downstream);

    // Behind the shoulders the layer peels away from the hull and widens downstream.
    float trailing = max(dot(p - v.position.xyz, downstream) + nose, 0.0);
    float lee = clamp(-facing * 2.0 + 0.4, 0.0, 1.0);
    float standoff = nose * (0.08 + 0.12 * (1.0 - clamp(facing, 0.0, 1.0))) + lee * trailing * 0.22;
    float thickness = nose * 0.03 + standoff * 0.18;

    shockStep = max(abs(d - standoff) - 2.0 * thickness, 0.0) * 0.8 + thickness * 0.5;

    if (d > standoff + 3.0 * thickness) {

        return s;

    }

    // Newtonian heating goes with the square of the flow normal to the face, so a flat shield glows evenly and the flanks barely do.
    float windward = clamp(facing, 0.0, 1.0);
    float heat = windward * windward + 0.015 * exp(-trailing / (nose * 0.8));
    float sheet = exp(-pow((d - standoff) / thickness, 2.0));
    float layer = smoothstep(0.0, standoff * 0.4, d) * (1.0 - smoothstep(standoff, standoff + thickness, d));

    vec3 q = (p - v.position.xyz) / (nose * 1.4) - downstream * (frame.exposure.w * 2.0 + trailing / (nose * 3.0));
    float streaks = ShapeNoise(q + 0.37, 1.0 / (nose * 1.4)).r;

    float glow = (sheet + 0.6 * layer) * heat * (0.35 + streaks) * (1.0 - smoothstep(v.axis.w * 0.5, v.axis.w, trailing));

    s.emission = v.emission.rgb * mix(vec3(1.0, 0.38, 0.16), vec3(1.0), windward) * glow;
    s.extinction = v.medium.w * glow;

    return s;

}

VolumeSample SampleVolume(VolumePrimitive v, vec3 p) {

    if (v.kind.x == VolumeCirrus) {

        vec3 body = QuaternionRotate(v.axis, p - v.params0.xyz);
        vec3 up = normalize(body);
        vec3 east = normalize(vec3(up.z, 0.0, -up.x) + vec3(1e-4, 0.0, 0.0));
        vec3 north = cross(up, east);
        vec3 cell = body * v.params1.z;
        vec4 warp = ShapeNoise(CloudTurnA * cell * 0.036, 0.036 * v.params1.z);
        vec4 systems = WeatherSystems(body);
        vec4 storm = StormSystems(body);
        float cirrusSignal = max(systems.g, storm.r * 0.92);
        float cover = clamp(cirrusSignal * v.params1.y * (0.2 + 1.2 * UniformWorley(warp.g, ShapeBlur(0.036 * v.params1.z))), 0.0, 1.0);

        if (cover < 0.01) {

            return VolumeSample(0.0, vec3(0.0));

        }

        // Ice falls out in trails the jet shears into long fibres along the west-to-east flow, curled where the warp bends them.
        vec3 streak = east * (dot(cell, east) * 1.2) + north * (dot(cell, north) * 9.0) + up * (dot(cell, up) * 9.0) + 2.5 * (warp.rgb - 0.5);
        float nearFibres = UniformPerlinWorley(ShapeNoise(streak, 9.0 * v.params1.z).r, ShapeBlur(9.0 * v.params1.z)) * 0.75 + DetailNoise(streak * 2.1, 18.9 * v.params1.z).g * 0.25;

        // Planetary-scale sheared cirrus streaks stay delicately visible from orbit instead of fading into a flat veil.
        vec3 macroStreak = east * (dot(cell, east) * 0.06) + north * (dot(cell, north) * 0.38) + up * (dot(cell, up) * 0.25) + 1.8 * (warp.rgb - 0.5);
        float farFibres = UniformPerlinWorley(ShapeNoise(macroStreak, 0.38 * v.params1.z).r, ShapeBlur(0.38 * v.params1.z));
        float fibres = mix(nearFibres, farFibres, smoothstep(600.0, 4000.0, volumeFootprint));

        float density = smoothstep(1.0 - 0.7 * cover, min(1.32 - 0.7 * cover, 1.0), fibres) * (0.45 + 0.55 * cover);

        return VolumeSample(v.medium.w * density, vec3(0.0));

    }

    if (v.kind.x == VolumeRain) {

        return Rain(v, p);

    }

    // The cloud layer and shock sheets march on their own (MarchCloud, MarchShock) and never come here: every call of this function inlines all it reaches, and the cloud layer's density inlined into each of them cost every pixel of the march registers.
    if (v.kind.x == VolumeNoiseSphere) {

        return NoiseSphere(v, p);

    }

    if (v.kind.x == VolumeGroundOutflow) {

        vec3 local = (p - v.position.xyz) / v.position.w;
        float height = dot(local, v.axis.xyz);
        vec3 lateral = local - height * v.axis.xyz;
        float reach = length(lateral);
        float time = frame.exposure.w;
        vec3 outward = lateral / max(reach, 0.05);
        // Advect through a bounded phase so the billows keep their spatial frequency.
        vec3 noiseUv = local * 1.9 - outward * 0.16 * sin(time * 1.5 - reach * 9.0) - v.axis.xyz * time * 0.11;
        vec4 lobes = ShapeNoise(noiseUv, 1.9 / v.position.w);
        float wisps = DetailNoise(noiseUv * 3.4, 6.46 / v.position.w).r;
        float swell = smoothstep(0.28, 0.78, lobes.r * 0.80 + 0.20 * wisps);
        float top = (0.045 + 0.36 * swell) * smoothstep(0.0, 0.4, reach);
        float edge = 1.0 - smoothstep(0.44 + 0.24 * lobes.b, 0.73 + 0.22 * lobes.g, reach);
        float layer = (1.0 - smoothstep(top * 0.18, max(top, 0.01), height)) * step(-0.012, height);

        return VolumeSample(v.medium.w * edge * layer * (0.15 + 0.85 * swell), vec3(0.0));

    }

    if (v.kind.x == VolumePlume) {

        return Plume(v, p);

    }

    VolumeSample empty;

    empty.extinction = 0.0;
    empty.emission = vec3(0.0);

    return empty;

}

float HenyeyGreenstein(float cosTheta, float g) {

    float g2 = g * g;

    return (1.0 - g2) / (4.0 * PI * pow(max(1.0 + g2 - 2.0 * g * cosTheta, 1e-4), 1.5));

}

// Optical depth towards the sun through the same primitive, for self-shadowing.
float SunOpticalDepth(VolumePrimitive v, vec3 p, vec3 sunDirection) {

    int steps = v.kind.z;
    float depth = 0.0;

    // Self-shadow is shaped by the billows more than the wisps, so the march stays coarser than the view.
    float footprint = volumeFootprint;

    volumeFootprint = max(volumeFootprint, 250.0);

    float dt = v.position.w * 2.0 / float(max(steps, 1));

    for (int i = 0; i < steps; i++) {

        depth += SampleVolume(v, p + sunDirection * (float(i) + 0.5) * dt).extinction * dt;

    }

    volumeFootprint = footprint;

    return depth;

}

// Smoke between a sample and a light inside or beside it, so flame-lit billows shade their far sides.
float LightOpticalDepth(VolumePrimitive v, vec3 p, vec3 toLight) {

    if (v.kind.x != VolumeNoiseSphere && v.kind.x != VolumeGroundOutflow) {

        return 0.0;

    }

    const int Steps = 3;

    float distance = sqrt(max(dot(toLight, toLight), 1e-6));
    vec3 direction = toLight / distance;
    float dt = min(distance, v.position.w * 2.0) / float(Steps);
    float depth = 0.0;

    for (int i = 0; i < Steps; i++) {

        depth += SampleVolume(v, p + direction * (float(i) + 0.5) * dt).extinction * dt;

    }

    return depth;

}

struct VolumeResult {

    vec3 luminance;
    float transmittance;

    // Emission also carries a depth when the gas is optically thin.
    float depth;
    float depthWeight;

    // The same weights over distance: motion moves what a pixel shows by its reciprocal distance, so a thin near cloud over a far bank must move with the near one.
    float nearness;

};

// Sunlight blocked by the opaque scene: a craft shading its own exhaust, the tower shading the steam.
float VolumeSunShadow(vec3 p) {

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

// The shock sheet is thinner than a fixed step; steps shrink near it and stretch across the empty gap around it.
void MarchShock(VolumePrimitive v, vec3 origin, vec3 direction, float enter, float exit, float jitter, inout VolumeResult result) {

    float largest = (exit - enter) / 12.0;
    float smallest = (exit - enter) / float(max(v.kind.y, 1) * 4);
    float t = enter;
    float carry = jitter;

    for (int i = 0; i < v.kind.y && t < exit; i++) {

        vec3 p = origin + direction * t;
        VolumeSample s = Shock(v, p);
        float dt = clamp(shockStep, smallest, largest);

        vec3 light = result.transmittance * s.emission * dt;
        float weight = min(dot(light, vec3(0.2126, 0.7152, 0.0722)) * frame.exposure.x, result.transmittance);

        result.luminance += light;
        result.depth += weight * t;
        result.depthWeight += weight;
        result.nearness += weight / max(t, 1.0);
        t += dt;

    }

}

// Sunlight scattered at a sample with this optical depth towards the sun: multiple scattering as fading octaves (Wrenninge 2013).
vec3 SunScattering(float shadow, vec3 sun, float cosTheta, float g) {

    vec3 scattered = vec3(0.0);
    float a = 1.0;
    float b = 1.0;
    float c = 1.0;

    for (int octave = 0; octave < 4; octave++) {

        // Beer-Powder (Schneider 2015) on the first octave: thin edges darken seen down-sun, sculpting the billows; towards the sun they stay silver.
        float attenuation = exp(-shadow * b);
        float powder = octave == 0 ? mix(1.0, 2.0 * (1.0 - exp(-2.0 * shadow)), 0.6 * (0.5 - 0.5 * cosTheta)) : 1.0;

        scattered += a * sun * attenuation * powder * mix(HenyeyGreenstein(cosTheta, g * c), HenyeyGreenstein(cosTheta, -0.3 * c), 0.25);
        a *= 0.7;
        b *= 0.3;
        c *= 0.4;

    }

    return scattered;

}

// The phase functions CloudScattering weighs its octaves by: they hang on the angle to the sun and the droplets' asymmetry alone, so a march finds them once per ray rather than at every sample. x: first octave, y: second, z: the angle's share of the powder darkening.
vec3 CloudPhases(float cosTheta, float g) {

    float phase0 = mix(mix(HenyeyGreenstein(cosTheta, g), HenyeyGreenstein(cosTheta, -0.35), 0.25), HenyeyGreenstein(cosTheta, 0.92), 0.14);
    float phase1 = mix(HenyeyGreenstein(cosTheta, g * 0.5), 1.0 / (4.0 * PI), 0.4);

    return vec3(phase0, phase1, 0.6 * (0.5 - 0.5 * cosTheta));

}

// Multi-octave cloud sunlight (Wrenninge 2013 + Beer-Powder): luminous silver linings towards the sun and sculpted volumetric crevices down-sun.
vec3 CloudScattering(float shadow, float extinction, vec3 sun, vec3 phases) {

    float phase0 = phases.x;
    float phase1 = phases.y;
    float phase2 = 1.0 / (4.0 * PI);

    float powder = mix(1.0, 1.0 - 0.52 * exp(-1.8 * shadow - 28.0 * extinction), phases.z);
    float thin = 1.0 - exp(-90.0 * extinction);

    float scattered = 1.15 * exp(-shadow) * phase0 * powder;

    scattered += 0.82 * thin * exp(-0.26 * shadow) * phase1 * mix(1.0, powder, 0.4);
    scattered += 0.68 * thin * (0.45 * exp(-0.08 * shadow) + 0.55 / (1.0 + 0.055 * shadow)) * phase2;

    return sun * scattered;

}

// Lamps and flames at a cloud sample, per steradian: the layer stands far enough above them that nothing between needs marching, and lightning lights it through LightningGlowAt instead.
vec3 CloudLampScattering(vec3 p) {

    vec3 light = vec3(0.0);

    for (int i = 0; i < int(frame.lightCount.x); i++) {

        if (frame.lightIntensities[i].w > 0.5) {

            continue;

        }

        vec3 toLight = frame.lightPositions[i].xyz - p;
        float distanceSquared = dot(toLight, toLight) + frame.lightPositions[i].w * frame.lightPositions[i].w;

        light += frame.lightIntensities[i].rgb * BeamWeight(i, toLight * inversesqrt(max(dot(toLight, toLight), 1e-6))) / distanceSquared / (4.0 * PI);

    }

    return light;

}

// Point lights (engine flames, floodlights, lightning) at a sample, per steradian; local extinction keeps lit smoke from glowing equally on both sides.
vec3 PointLightScattering(VolumePrimitive v, vec3 p) {

    vec3 light = vec3(0.0);

    for (int i = 0; i < int(frame.lightCount.x); i++) {

        vec3 toLight = frame.lightPositions[i].xyz - p;
        float distanceSquared = dot(toLight, toLight) + frame.lightPositions[i].w * frame.lightPositions[i].w;

        float beam = BeamWeight(i, toLight * inversesqrt(max(dot(toLight, toLight), 1e-6)));
        float visibility = exp(-LightOpticalDepth(v, p, toLight));
        light += frame.lightIntensities[i].rgb * beam * visibility / distanceSquared / (4.0 * PI);

    }

    return light;

}

// Adds one lit sample of extinction and emission across dt at distance t to the running result.
void AccumulateSample(VolumeSample s, vec3 light, vec3 albedo, float t, float dt, inout VolumeResult result) {

    vec3 source = albedo * s.extinction * light + s.emission;
    float stepTransmittance = exp(-s.extinction * dt);

    // Light added across the step; in a nearly clear glowing gas it tends to the step length rather than vanishing.
    float span = s.extinction * dt > 1e-4 ? (1.0 - stepTransmittance) / s.extinction : dt;

    result.luminance += result.transmittance * source * span;
    float emitted = dot(s.emission, vec3(0.2126, 0.7152, 0.0722)) * span * frame.exposure.x;
    float weight = result.transmittance * max(1.0 - stepTransmittance, min(emitted, 1.0));
    result.depth += weight * t;
    result.depthWeight += weight;
    result.nearness += weight / max(t, 1.0);
    result.transmittance *= stepTransmittance;

}

// Fine cloud step at a distance: it grows with distance alone, so the detail a point shows never hangs on the ray's heading or length. Near the eye it stays under the cloud's mean free path, or each frame's offset would show a different skin of the cloud.
float CloudStep(VolumePrimitive v, float t) {

    return clamp(t * 3.0 / float(max(v.kind.y, 1)), 24.0, CloudThickness(v) * 0.3);

}

// A step into cloud of this optical depth: set by the cloud's own density, not the distance, but never finer than half the pixel's cone or a few metres.
float SkinStep(float extinction, float t, float pixelAngle) {

    return max(0.5 / max(extinction, 1e-6), max(t * pixelAngle * 0.5, 6.0));

}

// The detail a cloud sample keeps: the pixel's cone, widened to what the step law at that distance can resolve.
float CloudFootprint(VolumePrimitive v, float t, float pixelAngle) {

    return max(t * pixelAngle, CloudStep(v, t) * 0.15);

}

// Key light and sky reaching a stretch of cloud: both change over kilometres, so a march looks them up once per stretch rather than per sample.
struct CloudSky {

    vec3 sun;
    vec3 sunDirection;

    vec3 above;
    vec3 below;

};

CloudSky CloudSkyAt(vec3 p) {

    vec3 up = normalize(PlanetRelative(p));
    vec3 eclipse = EclipseSkylight(p);
    vec3 sun = SunIlluminanceAt(p);
    vec3 moon = MoonlightMatters(p) ? MoonIlluminanceAt(p) : vec3(0.0);

    bool moonlit = dot(moon, vec3(1.0)) > dot(sun, vec3(1.0));
    vec3 keyDir = moonlit ? lighting.moonDirection.xyz : frame.sunDirection.xyz;
    vec3 keyTop = moonlit ? lighting.moonIlluminance.rgb : frame.sunIlluminance.rgb;

    // Light clouds from above with the un-overcast sky hemisphere so deep storm layers never double-darken themselves.
    vec3 above = (AtmosphereClearSkyIrradiance(p, keyDir, keyTop) + NightIrradiance(p, up)) * eclipse;
    vec3 below = AmbientIrradiance(p, -up) * eclipse;

    return CloudSky(moonlit ? moon : sun, keyDir, above, below);

}

// Flash light round the channels at a cloud sample, before the sample's own share: glaciated anvils carry it further than liquid cores.
vec3 CloudLightningGlow(vec3 p, float ice) {

    if (weather.keyframe.w < 0.5) {

        return vec3(0.0);

    }

    return LightningGlowAt(p, mix(0.85, 1.3, ice));

}

// Light a cloud sample scatters towards the eye: sunlit ice/water scattering, realistic multi-scattered ambient floor, the lamps' light the caller found round it, and the flash glow. phases come from CloudPhases for the sample's own droplets and ice.
vec3 CloudLitSample(VolumePrimitive v, CloudSky sky, float extinction, float sunDepth, float above, float core, float height, vec3 phases, vec3 lamps, vec3 flash) {

    // Lateral multiple scattering keeps deep 12 km storm undersides soft slate-grey rather than collapsing to black charcoal.
    float heightSky = mix(0.62, 1.0, smoothstep(0.0, 0.72, height));
    float effectiveAbove = min(above, 4200.0);
    float skyThrough = max(heightSky * mix(1.0 / (1.0 + 0.04 * v.medium.w * effectiveAbove), 1.0, 0.45 * (1.0 - core)), 0.34);
    float groundBounce = mix(0.95, 1.4, 1.0 - height) * mix(0.78, 1.0, 1.0 - core);
    vec3 ambient = (sky.above * skyThrough + sky.below * groundBounce) / (2.0 * PI);

    vec3 stormBaseTint = mix(vec3(1.0), vec3(0.84, 0.89, 0.94), cloudStormDark * 0.45);
    vec3 direct = CloudScattering(sunDepth, extinction, sky.sun, phases) * mix(1.0, 1.12, cloudIce);

    // Dense cores glow hardest where the channel runs through them.
    return (direct + ambient) * stormBaseTint + lamps + flash * (0.55 + 0.65 * core);

}

vec3 CloudLight(VolumePrimitive v, CloudSky sky, vec3 p, float extinction, float sunDepth, float above, float core, float height, float cosTheta, vec3 flash) {

    vec3 phases = CloudPhases(cosTheta, mix(v.emission.w, 0.86, cloudIce));

    return CloudLitSample(v, sky, extinction, sunDepth, above, core, height, phases, CloudLampScattering(p), flash);

}

// Optical depth from a cloud sample towards its key light: cubic spacing keeps the first step in the local billow scale, then skips fine billows on outer steps for speed.
float CloudSunDepth(VolumePrimitive v, CloudColumn column, CloudSky sky, vec3 p) {

    if (dot(sky.sun, vec3(1.0)) <= 1e-3 * dot(sky.above, vec3(1.0))) {

        return 0.0;

    }

    int steps = max(v.kind.z, 1);
    // Steps sit where the full count puts them even while the budget sheds some, the last stretching to the end: respaced, every self-shadow on screen moved when the budget switched.
    int spacing = max(v.kind.w, steps);
    vec3 sun = sky.sunDirection;
    float footprint = volumeFootprint;
    bool savedBillows = cloudBillows;
    float slant = max(dot(normalize(p - v.params0.xyz), sun), 0.28);
    float reach = min(CloudThickness(v) * 0.5 / slant, 6500.0);
    float previous = 0.0;
    float depth = 0.0;

    // In a broad anvil away from its tower the canopy is a slab: past the first step's own billows, light from above crosses only what is left of it, in closed form. Over storm tops this saves most of the sun's samples.
    float thickness = CloudThickness(v);
    float h = (length(p - v.params0.xyz) - (v.params0.w + v.params2.y + column.lift)) / thickness;
    bool slab = column.anvil > 0.55 && column.core < 0.3 && h > AnvilBottom(column) + 0.03;

    for (int i = 0; i < steps; i++) {

        float u = i == steps - 1 ? 1.0 : float(i + 1) / float(spacing);
        float t = reach * u * u * u;

        // Billows only shade their neighbours where a pixel can see them.
        cloudBillows = i == 0 && savedBillows;
        volumeFootprint = max(footprint, max((t - previous) * 0.35, i == 0 ? 95.0 : 220.0));
        depth += CloudDensity(v, column, p + sun * (previous + t) * 0.5).extinction * (t - previous);
        previous = t;

        if (slab) {

            float remaining = max(AnvilTop(column) - h - previous * slant / thickness, 0.0) * thickness / slant;
            float skinPath = min(remaining, 0.05 * thickness / slant);

            depth += CloudExtinction(v, column.heaped, column.core) * (0.25 * (remaining - skinPath) + 0.55 * skinPath);

            break;

        }

        if (depth > 18.0) {

            break;

        }

    }

    cloudBillows = savedBillows;
    volumeFootprint = footprint;

    return depth;

}

// Whether a stretch of ray span metres long round p could hold cloud: also skips clear air between lower clouds and upper anvil overhangs.
bool CloudNear(VolumePrimitive v, CloudColumn column, vec3 p, float span) {

    if (column.cover < 0.01) {

        return false;

    }

    vec3 relative = p - v.params0.xyz;
    float r = length(relative);
    float thickness = CloudThickness(v);
    float base = v.params0.w + v.params2.y + column.lift;
    float h = (r - base) / thickness;
    float minH = -v.params2.y / thickness;
    float reach = 0.5 * span / thickness;

    vec3 drifted = CloudDrifted(QuaternionRotate(v.axis, relative));

    // The knots' fields stand in for the point's own: a probe only needs to know cloud may be near, and the margin covers the towers rising between knots. Reading them again here inlined a third copy of the fields into the march.
    if (h + reach <= minH || h - reach > column.top + 0.08) {

        return false;

    }

    // Under a wide anvil overhang with no convective core, skip the kilometers of empty air between the lower cloud deck and the anvil base.
    if (column.anvil > 0.04 && column.core < 0.04) {

        float lowerTop = max(mix(0.06, 0.58, column.depth * column.depth * 0.45 + column.depth * 0.55), 0.14 * step(0.04, column.shelf));
        float anvilLow = AnvilBottom(column) - 0.09;

        if (h - reach > lowerTop + 0.02 && h + reach < anvilLow) {

            return false;

        }

    }

    if (column.heaped < 0.98 || column.anvil > 0.05 || column.core > 0.05 || column.shelf > 0.05 || volumeFootprint * v.params2.z > 0.1) {

        return true;

    }

    float heap = CloudHeap(v, column, drifted, clamp(r, base, base + thickness));

    return heap > 1.0 - column.local - 0.3 - cloudMargin - min(1.2 * span * v.params2.z, 0.35);

}

// Where a ray first comes down to radius r inside [enter, exit], or exit when it never does.
float CloudRadiusCrossing(VolumePrimitive v, vec3 origin, vec3 direction, float r, float enter, float exit) {

    vec3 o = origin - v.params0.xyz;
    float b = dot(o, direction);
    vec3 perp = o - direction * b;
    float perpLength = length(perp);
    float d = (r - perpLength) * (r + perpLength);

    if (d < 0.0) {

        return exit;

    }

    float near = -b - sqrt(d);

    return near >= enter && near <= exit ? near : (dot(o, o) < r * r ? enter : exit);

}

// Seen from far off the layer is a sheet: the same heaps the march draws, each column's share of cloud and height giving its transmittance in closed form, so there are no samples to dither or band and nothing changes character on the climb to orbit.
void CloudSheet(VolumePrimitive v, vec3 origin, vec3 direction, float enter, float exit, float footprint, inout VolumeResult result) {

    float thickness = CloudThickness(v);

    volumeFootprint = footprint;

    vec3 relative = origin + direction * enter - v.params0.xyz;
    CloudColumn column = CloudColumnAt(v, QuaternionRotate(v.axis, relative), length(relative));
    float originR = length(origin - v.params0.xyz);
    float baseR = v.params0.w + v.params2.y + column.lift;
    float at;

    // From below the cloud base, evaluate the sheet near entry so grazing horizon rays never slip under the cloud top and expose a bright sky stripe.
    if (originR < baseR + thickness * 0.25) {

        at = mix(enter, exit, 0.14);

    } else {

        float targetRadius = baseR + (column.cover < 0.01 ? 0.35 : CloudMeanTop(column)) * thickness;

        at = CloudRadiusCrossing(v, origin, direction, targetRadius, enter, exit);

    }

    relative = origin + direction * at - v.params0.xyz;

    float r = length(relative);
    vec3 up = relative / r;
    vec3 body = QuaternionRotate(v.axis, relative);

    column = CloudColumnAt(v, body, r);

    if (column.cover < 0.01 || at >= exit) {

        return;

    }

    // A slanted ray smears its pixel along the ground.
    float mu = abs(dot(direction, up));

    volumeFootprint = footprint / max(mu, 0.2);

    vec3 drifted = CloudDrifted(body);
    float heap = CloudHeap(v, column, drifted, r);
    float fraction = CloudFraction(column, heap, v.params2.z);

    // Soft volumetric orbital detail adds feathery wispy fringes and cellular structure without hard cutouts or artificial bands.
    float orbital = smoothstep(2500.0, 12000.0, footprint);
    float orbitalRelief = 0.5;
    float orbitalBlur2 = 0.0;
    vec3 orbitalClusterCoord = vec3(0.0);

    if (orbital > 0.0) {

        float scale = v.params2.z;
        vec3 orbitCoord = drifted * (v.params0.w / r) * scale;

        float blur1 = ShapeBlur(0.0045 * scale);
        orbitalBlur2 = ShapeBlur(0.015 * scale);
        float blur3 = ShapeBlur(0.045 * scale);

        vec4 macroNoise = ShapeNoise(CloudTurnA * orbitCoord * 0.0045 + vec3(0.23, 0.51, 0.17), 0.0045 * scale);

        orbitalClusterCoord = orbitCoord + (macroNoise.gba - 0.5) * 7.0;

        vec4 clusterNoise = ShapeNoise(CloudTurnB * orbitalClusterCoord * 0.015 + vec3(0.61, 0.19, 0.43), 0.015 * scale);
        vec4 fineNoise = ShapeNoise(CloudTurnA * (orbitCoord + (clusterNoise.gba - 0.5) * 2.0) * 0.045 + vec3(0.31, 0.79, 0.13), 0.045 * scale);

        float f1 = UniformPerlinWorley(macroNoise.r, blur1);
        float f2 = UniformPerlinWorley(clusterNoise.r, orbitalBlur2) * 0.6 + UniformWorley(clusterNoise.g, orbitalBlur2) * 0.4;
        float f3 = UniformPerlinWorley(fineNoise.r, blur3);

        float w1 = 0.45 * (1.0 - 0.45 * blur1);
        float w2 = 0.35 * (1.0 - 0.7 * orbitalBlur2);
        float w3 = 0.2 * (1.0 - blur3);
        float detail = (f1 * w1 + f2 * w2 + f3 * w3) / max(w1 + w2 + w3, 1e-4);

        // Volumetric erosion keeps misty outer margins soft and translucent while preserving full synoptic storm coverage.
        float boosted = min(fraction * 1.14, 1.0);
        float erode = (1.0 - detail) * mix(0.42, 0.24, smoothstep(0.35, 0.9, boosted));
        float feathered = clamp(Remap(boosted, erode, 1.0, 0.0, 1.0), 0.0, 1.0);

        orbitalRelief = f2;
        fraction = mix(fraction, feathered, orbital);

    }

    float height = max(column.top * thickness, 1.0);
    float path = min(height / max(mu, 0.02), exit - at);

    // Thin veils stay softly translucent while shallow land clouds remain clean white instead of grey speckles.
    float depthScale = mix(1.0, mix(0.55, 1.0, smoothstep(0.08, 0.55, column.depth)), orbital);
    float inside = 0.45 * CloudExtinction(v, column.heaped, column.core) * depthScale;
    float crossings = max(1.0, path * sqrt(1.0 - mu * mu) * v.params2.z * 0.5);
    float transmittance = pow(1.0 - fraction + fraction * exp(-inside * path / crossings), crossings);

    if (transmittance > 0.999) {

        return;

    }

    // Light comes from a mean free path into the tops; the sun reaches it down through the same column. Where the crowns towards the sun stand taller the tops lie in their shade, which gives fields and decks their relief from above for as long as a pixel can tell one heap from the next.
    float into = min(1.0 / inside, path * 0.5);
    float seen = at + into;
    vec3 p = origin + direction * seen;
    CloudSky sky = CloudSkyAt(p);
    vec3 sunBody = QuaternionRotate(v.axis, sky.sunDirection);
    float sunMu = dot(sky.sunDirection, up);
    // Seen from under the layer, blend distant horizon cloud brightness softly with local overcast skylight so horizon decks never turn darker than the fog in front of them.
    float under = 1.0 - smoothstep(baseR, baseR + min(height, 4500.0), originR);
    float sheetHeight = min(height, 2800.0);
    float sunDepth = min(mix(inside * into * mu, inside * sheetHeight * 0.32, under) / max(sunMu, 0.18), 10.0);
    float resolved = (1.0 - smoothstep(0.3, 1.5, volumeFootprint * v.params2.z)) * (1.0 - under);

    if (resolved > 0.0) {

        vec3 sunward = body + (sunBody - body / r * sunMu) * max(600.0, volumeFootprint);
        float crest = CloudCrest(CloudRise(column, CloudHeap(v, column, CloudDrifted(sunward), r))) - CloudCrest(CloudRise(column, heap));

        sunDepth = max(sunDepth + 0.3 * inside * crest * height * resolved / max(sunMu, 0.25), 0.1);

    }

    // Orbital tops stay crisp white on thick towers and softly luminous on thin decks rather than muddy grey.
    float wide = smoothstep(1500.0, 6000.0, footprint) * (1.0 - under);
    float optical = inside * height;
    float bright = mix(1.0, clamp(0.76 + 0.72 * (0.18 * optical / (1.0 + 0.18 * optical)), 0.78, 1.48), wide);

    // The tops' own relief at the scale the pixel spans: where the columns towards the sun stand taller this one lies in their shade, and where they fall away it faces the sun. From orbit it is what tells a storm's towers from the deck beside it, strongest as the sun sinks.
    float sunSide = sqrt(max(1.0 - sunMu * sunMu, 0.0));

    if (wide > 0.0 && sunSide > 0.02 && sunMu > 0.0) {

        float stride = max(2500.0, volumeFootprint * 1.5);
        vec3 sunTangent = (sunBody - body / r * sunMu) / sunSide;
        CloudColumn towards = CloudColumnAt(v, body + sunTangent * stride, r);
        float here = column.lift + column.top * thickness * sqrt(column.local);
        float there = towards.cover < 0.01 ? column.lift : towards.lift + towards.top * thickness * sqrt(towards.local);
        float tilt = atan((here - there) / stride);
        float facing = (sunMu * cos(tilt) + sunSide * sin(tilt)) / max(sunMu, 0.05);

        // Single sunward relief tap gives orbital cloud clusters 3D sunlit rims and shaded flanks.
        if (orbital > 0.0) {

            float scale = v.params2.z;
            vec3 driftedSun = CloudDrifted(sunTangent) * max(volumeFootprint * 1.4, 5000.0) * scale;
            vec4 sunCluster = ShapeNoise(CloudTurnB * (orbitalClusterCoord + driftedSun) * 0.015 + vec3(0.61, 0.19, 0.43), 0.015 * scale);
            float sunRelief = UniformPerlinWorley(sunCluster.r, orbitalBlur2) * 0.6 + UniformWorley(sunCluster.g, orbitalBlur2) * 0.4;
            float microSlope = clamp((orbitalRelief - sunRelief) * mix(0.45, 1.25, sunSide) * (0.4 + 0.6 * column.depth), -0.35, 0.3);

            facing *= 1.0 + microSlope * orbital;

        }

        sky.sun *= mix(1.0, clamp(facing, 0.25, 2.0), wide);

    }

    cloudIce = max(column.anvil * 0.9, column.core * 0.65) * (1.0 - under);
    cloudStormDark = max(column.shelf * 0.6, column.precip * 0.45) * under;

    // From afar a flash is the cloud it lights, so the sheet's relief and cover shape it rather than a smooth disc.
    vec3 flash = CloudLightningGlow(p, cloudIce) * mix(0.5, 1.2, fraction) * (0.2 + 1.6 * pow(clamp(orbitalRelief, 0.0, 1.0), 1.5));
    vec3 light = CloudLight(v, sky, p, inside * fraction, sunDepth, 0.0, 0.0, mix(0.45, 1.0, 1.0 - under), dot(direction, sky.sunDirection), flash) * bright;
    float weight = result.transmittance * (1.0 - transmittance);

    result.luminance += weight * v.medium.rgb * light;
    result.depth += weight * seen;
    result.depthWeight += weight;
    result.nearness += weight / max(seen, 1.0);
    result.transmittance *= transmittance;

}

// Metres between the columns a march describes along its ray: the fields in them are several kilometres across and more.
const float CloudColumnReach = 1500.0;

// Halvings that put a cloud's first sample on its skin after a coarse step through clear air.
const int CloudSeekRounds = 2;

// Climb and run after which a march finds its sun and sky again: a low sun dims by several per cent over a hundred metres of height, but hardly at all over kilometres of ground.
const float CloudSkyRise = 150.0;
const float CloudSkyReach = 4000.0;

// Clouds: strides probe for cloud and skip clear air, fine steps take over inside it, and the sun is traced from every sample the eye still sees into, every third deeper in. Where a ray starts within its first step changes every frame, so the resolve averages the steps away instead of the eye seeing them crawl.
void MarchCloud(VolumePrimitive v, vec3 origin, vec3 direction, float enter, float exit, float jitter, inout VolumeResult result) {

    const int Stride = 4;

    float pixelAngle = 2.0 * VolumeScale() / (abs(frame.projection[1][1]) * frame.viewport.y);
    int budget = max(v.kind.y, 1);

    // A shell crossed in a few steps of the distance law is cut finer, or it would be all edge.
    float shellFinest = (exit - enter) / 12.0;

    // A steep ray crosses the clouds in their own height, however thick the shell they may rise in: from high above, steps sized to the shell stepped over whole heaps and left a hole under the eye.
    vec3 entry = origin + direction * enter - v.params0.xyz;
    float entryRadius = length(entry);
    CloudColumn first = CloudColumnAt(v, QuaternionRotate(v.axis, entry), entryRadius);
    float crossing = first.cover < 0.01 ? 1e30 : CloudMeanTop(first) * CloudThickness(v) / max(abs(dot(direction, entry / entryRadius)), 0.02);
    float finest = min(shellFinest, max(crossing / 10.0, 24.0));
    // Jitter across a full probe stride so switching from probing to fine steps never stamps concentric radial rings onto flat cloud tops seen from above.
    float t = enter + jitter * min(CloudStep(v, enter) * float(Stride), max(finest * float(Stride), 24.0));

    CloudColumn from;
    CloudColumn to;
    CloudSky sky;
    float cosTheta = 0.0;
    float knot = -1e30;
    float reach = CloudColumnReach;
    vec3 skyPoint = origin;
    float skyRadius = -1e30;
    float sunDepth = 0.0;
    vec3 lastLight = vec3(0.0);
    VolumeSample last = VolumeSample(0.0, vec3(0.0));
    int sinceSun = 2;
    int clear = Stride;
    int lit = 0;
    float lastExtinction = 0.0;
    float clearStep = 0.0;
    bool flashing = weather.keyframe.w > 0.5;
    vec3 flash = vec3(0.0);
    vec3 flashAt = vec3(1e30);

    // Phases for liquid droplets and for anvil ice, found again only with the key light.
    vec3 liquidPhases = vec3(0.0);
    vec3 icePhases = vec3(0.0);

    // Lamps on the ground light cloud over hundreds of metres, so their light is found again only once the march has moved on fifty.
    bool lampsShine = frame.lightCount.x > 0.5;
    vec3 lamps = vec3(0.0);
    vec3 lampsAt = vec3(1e30);

    // Rounds of halving left while seeking a cloud's skin (-1: back at the nearest hit), and the stretch it lies in.
    int seek = 0;
    float seekLo = 0.0;
    float seekHi = 0.0;

    for (int i = 0; i < budget + 128 && t < exit && lit < budget; i++) {

        float law = CloudStep(v, t);
        // Only hold the steep-crossing cap near entry so low-altitude grazing rays scale up with distance and reach the horizon.
        float nearEnter = 1.0 - smoothstep(crossing * 0.5, crossing * 2.0, t - enter);
        float plain = mix(law, min(law, finest), nearEnter);

        // Steps into a cloud's skin hold about half an optical depth whatever the distance, so the light a pixel shows comes from the same depth near or far and each frame's offset lands in the same skin; once inside, they lengthen quickly through thick storm decks.
        float skinStep = lastExtinction > 1e-6 ? mix(min(plain, SkinStep(lastExtinction, t, pixelAngle)), plain, smoothstep(0.2, 0.65, 1.0 - result.transmittance)) : plain;
        float fine = skinStep * (1.0 + 3.0 * (1.0 - result.transmittance));
        // Detail by distance alone: sized to the stretch of shell the ray crosses, the cloud reshaped whenever the eye moved within or past the layer.
        float footprint = CloudFootprint(v, t, pixelAngle);
        bool probing = clear >= Stride;
        float span = probing ? plain * float(Stride) : fine;
        vec3 p = origin + direction * (probing ? min(t + 0.5 * span, exit) : t);

        volumeFootprint = footprint;

        if (t >= knot + reach) {

            // The next knot along, or a fresh pair where a stride went past it.
            bool next = t < knot + 2.0 * reach;

            knot = next ? knot + reach : t;

            // Knots a whole probe stride apart: two strides to a knot pair made every probe through clear air read two fresh columns instead of one.
            reach = max(CloudColumnReach, float(Stride) * plain);

            // A fresh pair reads its first knot through the same lookup as the second: each copy of the column's fields inlined into the march cost every pixel registers.
            for (int k = next ? 1 : 0; k < 2; k++) {

                from = to;
                to = CloudColumnOn(v, origin, direction, min(knot + reach * float(k), exit));

            }

        }

        // Only the probe for clear air trusts the blend between knots; a sample reads its own mesoscale fields.
        CloudColumn knotColumn = CloudColumnBetween(from, to, clamp((t - knot) / reach, 0.0, 1.0));

        if (probing) {

            if (!CloudNear(v, knotColumn, p, span)) {

                t += span;
                clearStep = 0.0;

                continue;

            }

            clear = 0;
            clearStep = 0.0;
            p = origin + direction * t;

        }

        CloudColumn column = CloudColumnHere(v, knotColumn, p);
        VolumeSample s = CloudDensity(v, column, p);
        float sampleAt = t;
        float dt = fine;
        bool hit = s.extinction > 1e-6;

        // First hit after a coarse clear step bisects back onto the cloud skin so entry stays within one mean free path without ray-step slices. The march's own next samples do the halving, so the cloud is read from one place in the shader.
        if (seek > 0) {

            seekHi = hit ? t : seekHi;
            seekLo = hit ? seekLo : t;
            seek--;

            if (seek > 0 || !hit) {

                // Halve again, or go back to the nearest sample known to be in cloud.
                t = seek > 0 ? 0.5 * (seekLo + seekHi) : seekHi;
                seek = seek > 0 ? seek : -1;

                continue;

            }

            dt = min(seekHi - seekLo, plain);

        } else if (seek < 0) {

            seek = 0;
            dt = min(seekHi - seekLo, plain);

        } else if (lastExtinction <= 1e-6 && hit && clearStep > 24.0 && result.transmittance > 0.15) {

            seekLo = t - clearStep;
            seekHi = t;
            seek = CloudSeekRounds;
            t = 0.5 * (seekLo + seekHi);

            continue;

        }

        // The first sample in a cloud stands for no more than its skin, or its light would come from deeper the further off the cloud is.
        if (lastExtinction <= 1e-6 && s.extinction > 1e-6) {

            dt = min(dt, SkinStep(s.extinction, sampleAt, pixelAngle));

        }

        t = sampleAt + dt;

        if (s.extinction <= 1e-6) {

            clear++;
            lastExtinction = 0.0;
            clearStep = dt;
            sinceSun = 2;

            continue;

        }

        float above = cloudAbove;
        float core = cloudCore;
        float height = cloudHeight;
        float ice = cloudIce;
        float stormDark = cloudStormDark;

        float radius = length(PlanetRelative(p));
        vec3 skyOffset = p - skyPoint;

        // Sun and sky are found again wherever the march has climbed or sunk a little or run on a few kilometres: held over a stretch counted from the first cloud the ray met, far cloud took its light from a height that moved with the eye.
        if (abs(radius - skyRadius) > CloudSkyRise || dot(skyOffset, skyOffset) > CloudSkyReach * CloudSkyReach) {

            sky = CloudSkyAt(p);

            float turned = dot(direction, sky.sunDirection);

            if (turned != cosTheta || skyRadius < -1e29) {

                liquidPhases = CloudPhases(turned, v.emission.w);
                icePhases = CloudPhases(turned, 0.86);

            }

            cosTheta = turned;
            skyPoint = p;
            skyRadius = radius;

        }

        // Every sample traces its own sun while the cloud still shows: borrowing a neighbour's put bright and dark specks wherever each frame's offset made it borrow.
        int sunCadence = result.transmittance > 0.35 ? 1 : 3;

        if (sinceSun >= sunCadence) {

            sunDepth = CloudSunDepth(v, column, sky, p);
            sinceSun = 0;

        }

        cloudIce = ice;
        cloudStormDark = stormDark;

        clear = 0;
        clearStep = 0.0;
        sinceSun++;
        lit++;

        // Flash glow changes over the channel's kilometres, so it is found again only after the march moves a hundred and fifty metres.
        if (flashing && dot(p - flashAt, p - flashAt) > 22500.0) {

            flash = CloudLightningGlow(p, ice);
            flashAt = p;

        }

        if (lampsShine && dot(p - lampsAt, p - lampsAt) > 2500.0) {

            lamps = CloudLampScattering(p);
            lampsAt = p;

        }

        lastLight = CloudLitSample(v, sky, s.extinction, sunDepth, above, core, height, mix(liquidPhases, icePhases, ice), lamps, flash);
        last = s;

        AccumulateSample(s, lastLight, v.medium.rgb, sampleAt, dt, result);

        lastExtinction = s.extinction;

        // The cloud a march stops in goes on past it: kept, the last per cent let the sun's disc, a million times the sky, shine through overcast.
        if (result.transmittance < 0.02) {

            result.transmittance = 0.0;

            return;

        }

    }

    // Out of samples inside a cloud, the rest of it still stands before the sky and the sun, at the last sample's density and lit as it was across what is left of the layer's depth: left unlit, where the samples ran out showed as a dark seam that moved with the eye.
    if (lit >= budget && lastExtinction > 0.0 && t < exit) {

        float rest = min(exit - t, CloudThickness(v));

        AccumulateSample(last, lastLight, v.medium.rgb, t + 0.5 * rest, rest, result);

    }

}

// Marches one primitive between enter and exit, adding to the running result. Luminance is before exposure.
void MarchVolume(VolumePrimitive v, vec3 origin, vec3 direction, float enter, float exit, float jitter, inout VolumeResult result) {

    if (v.kind.x == VolumeShock) {

        MarchShock(v, origin, direction, enter, exit, jitter, result);

        return;

    }

    if (v.kind.x == VolumeCloudLayer) {

        // Once a pixel spans whole heaps the march only averages them, so far cloud is drawn as a sheet sooner for strong high-altitude FPS.
        float footprint = enter * 2.0 * VolumeScale() / (abs(frame.projection[1][1]) * frame.viewport.y);
        float sheet = smoothstep(0.18, 0.32, footprint * v.params2.z);

        VolumeResult sheeted = result;

        // One call site each: a second inlined march would cost every pixel its registers.
        if (sheet < 1.0) {

            MarchCloud(v, origin, direction, enter, exit, jitter, result);

        }

        if (sheet > 0.0) {

            CloudSheet(v, origin, direction, enter, exit, footprint, sheeted);

            result.luminance = mix(result.luminance, sheeted.luminance, sheet);
            result.transmittance = mix(result.transmittance, sheeted.transmittance, sheet);
            result.depth = mix(result.depth, sheeted.depth, sheet);
            result.depthWeight = mix(result.depthWeight, sheeted.depthWeight, sheet);
            result.nearness = mix(result.nearness, sheeted.nearness, sheet);

        }

        return;

    }

    float pixelAngle = 2.0 * VolumeScale() / (abs(frame.projection[1][1]) * frame.viewport.y);

    // Shells step no finer than they need: 60 m up close, about a pixel's footprint further away.
    float stepLength = max(60.0, enter * pixelAngle * 0.35);
    bool shell = v.kind.x == VolumeRain;
    int steps = shell ? clamp(int((exit - enter) / stepLength), 24, v.kind.y) : max(v.kind.y, 1);
    float stepSpan = (exit - enter) / float(steps);
    float growth = 1.0;

    if (v.kind.x == VolumePlume && v.params3.w <= 0.0) {

        float startHeight = max(0.0, dot(origin - v.params0.xyz + direction * enter, v.axis.xyz));
        float endHeight = max(0.0, dot(origin - v.params0.xyz + direction * exit, v.axis.xyz));
        float spread = v.params1.x + 0.02;
        float ratio = (v.params0.w + spread * endHeight) / (v.params0.w + spread * startHeight);
        if (abs(ratio - 1.0) > 0.06) {

            // Short steps resolve the hot throat even when the same ray crosses a long vacuum fan.
            growth = pow(ratio, 1.0 / float(steps));
            stepSpan = (exit - enter) * (growth - 1.0) / (ratio - 1.0);

        }

    }

    if (shell) {

        float crowding = (exit - enter) / (stepLength * float(steps));

        if (crowding > 1.0) {

            // More layer than steps: they lengthen with distance, as a pixel's footprint does, so the near cloud keeps its detail and the far cloud is still reached.
            // The last step is this many times the first: the root of ratio - 1 = crowding * log(ratio).
            float ratio = max(crowding, 1.02);

            for (int i = 0; i < 5; i++) {

                ratio = 1.0 + crowding * log(ratio);

            }

            ratio = max(ratio, 1.02);
            growth = pow(ratio, 1.0 / float(steps));
            stepSpan = (exit - enter) * (growth - 1.0) / (ratio - 1.0);

        }

    }

    float stepStart = enter;
    vec3 sunDirection = frame.sunDirection.xyz;
    float cosTheta = dot(direction, sunDirection);
    float g = v.emission.w;
    vec3 albedo = v.medium.rgb;

    // Sun and sky light barely change across a plume or a puff, so small volumes look them up once.
    bool local = !shell && v.kind.x != VolumeCirrus;
    bool cached = false;
    vec3 sunCache = vec3(0.0);
    vec3 skyCache = vec3(0.0);

    for (int i = 0; i < steps; i++) {

        float dt = stepSpan;
        float t = stepStart + jitter * dt;
        stepStart += dt;
        stepSpan *= growth;

        // Detail finer than the step is as unresolved as detail finer than the pixel.
        volumeFootprint = max(t * pixelAngle, growth > 1.0 && v.kind.x != VolumePlume ? dt * 0.4 : 0.0);
        vec3 p = origin + direction * t;
        VolumeSample s = SampleVolume(v, p);

        // Clear glowing gas only adds its emission.
        if (s.extinction <= 1e-6) {

            AccumulateSample(s, vec3(0.0), albedo, t, dt, result);

            continue;

        }

        if (!cached) {

            vec3 up = normalize(PlanetRelative(p));

            sunCache = SunIlluminanceAt(p);
            skyCache = (AmbientIrradiance(p, up) + AmbientIrradiance(p, -up)) / (4.0 * PI) * EclipseSkylight(p);
            cached = local;

        }

        // Rain hangs below its cloud, which shades it.
        vec3 sun = sunCache * (local ? VolumeSunShadow(p) : 1.0) * (v.kind.x == VolumeRain ? CloudShadow(p) : 1.0);
        float shadow = SunOpticalDepth(v, p, sunDirection);

        AccumulateSample(s, SunScattering(shadow, sun, cosTheta, g) + skyCache + PointLightScattering(v, p), albedo, t, dt, result);

        if (result.transmittance < 0.005) {

            result.transmittance = 0.0;

            break;

        }

    }

}
