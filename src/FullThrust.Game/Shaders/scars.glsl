// What explosions left on the ground and the sea, from BlazeSystem: frame.scars holds two vectors for each, xyz its place in render-local space and w the radius of the ball;
// then x how much of that reached the ground, y seconds since, z 1 on water.

// How fast a blast runs out over the land, and how a sea wave's length goes with the ball.
const float BlastPace = 380.0;

int ScarCount() {

    return int(frame.scarAxisX.w);

}

// Ground and pavement burnt black, 0 to 1, ragged and drawn out in rays.
float ScarBurn(vec3 world) {

    float burnt = 0.0;

    for (int i = 0; i < ScarCount(); i++) {

        vec4 place = frame.scars[i * 2];
        vec4 look = frame.scars[i * 2 + 1];
        vec3 off = world - place.xyz;
        float r = length(off) / place.w;

        if (look.z > 0.5 || r > 1.7) {

            continue;

        }

        // Along axes that turn with the body, so that the pattern stays put.
        vec3 q = vec3(dot(off, frame.scarAxisX.xyz), dot(off, cross(frame.scarAxisZ.xyz, frame.scarAxisX.xyz)), dot(off, frame.scarAxisZ.xyz));
        float ray = texture(cloudNoise, normalize(q + vec3(0.01)) * 0.55 + place.w * 0.137).g;
        float broad = texture(cloudNoise, q * 0.013).g;
        float fine = texture(cloudNoise, q * 0.085).g;
        float reach = 1.18 + 1.5 * (ray - 0.47) + 0.7 * (broad - 0.47) + 0.45 * (fine - 0.47);

        burnt = max(burnt, look.x * smoothstep(0.0, 0.34, reach - r) * smoothstep(0.0, 3.0, look.y));

    }

    return burnt;

}

// How charred a plant is, 0 to 1.
float ScarSinge(vec3 world) {

    float singed = 0.0;

    for (int i = 0; i < ScarCount(); i++) {

        vec4 look = frame.scars[i * 2 + 1];
        float r = distance(world, frame.scars[i * 2].xyz) / (frame.scars[i * 2].w * max(look.x, 0.2));

        singed = max(singed, smoothstep(1.9, 0.9, r) * smoothstep(0.0, 3.5, look.y) * (1.0 - look.z));

    }

    return singed;

}

vec3 Charred(vec3 albedo, float singed) {

    return mix(albedo, vec3(0.012, 0.010, 0.009) + albedo * 0.10, singed);

}

// The sea after something went off on it: x how far it is lifted, yzw its slope in render-local space.
vec4 ScarSwell(vec3 world) {

    vec4 swell = vec4(0.0);

    for (int i = 0; i < ScarCount(); i++) {

        vec4 place = frame.scars[i * 2];
        vec4 look = frame.scars[i * 2 + 1];

        if (look.z < 0.5 || look.y > 150.0) {

            continue;

        }

        vec3 off = world - place.xyz;
        float away = length(off);
        float wide = clamp(place.w * 0.8, 6.0, 55.0);
        float k = 6.2831853 / wide;
        float turning = sqrt(9.81 * k);
        float front = place.w * 0.35 + 0.5 * turning / k * look.y;
        float inside = (away - front) / (wide * (1.1 + 0.02 * look.y));

        if (abs(inside) > 3.0) {

            continue;

        }

        float tall = min(0.055 * place.w, 3.2) * look.x * smoothstep(0.0, 1.6, look.y) * exp(-look.y / 55.0) * sqrt(place.w / (place.w + front)) * exp(-inside * inside);
        float phase = k * away - turning * look.y;

        swell += vec4(tall * cos(phase), off / max(away, 0.1) * (-tall * k * sin(phase)));

    }

    return swell;

}

// x white water where it went off, y how the shock ruffles the sea as it runs out.
vec2 ScarFoam(vec3 world) {

    vec2 churned = vec2(0.0);

    for (int i = 0; i < ScarCount(); i++) {

        vec4 place = frame.scars[i * 2];
        vec4 look = frame.scars[i * 2 + 1];

        if (look.z < 0.5) {

            continue;

        }

        vec3 off = world - place.xyz;
        float away = length(off);
        float r = away / place.w;
        float front = (away - 340.0 * look.y) / (8.0 + 0.12 * place.w);

        churned.y = max(churned.y, look.x * exp(-front * front) * exp(-look.y * 340.0 / (place.w * 9.0)));

        if (r > 2.2 || look.y > 400.0) {

            continue;

        }

        vec3 q = vec3(dot(off, frame.scarAxisX.xyz), dot(off, cross(frame.scarAxisZ.xyz, frame.scarAxisX.xyz)), dot(off, frame.scarAxisZ.xyz));
        float spread = 0.65 + 0.5 * min(look.y / 60.0, 1.0);
        float lace = texture(cloudNoise, q * 0.021 + look.y * 0.004).g * 0.5 + texture(cloudNoise, q * 0.11 - look.y * 0.006).g * 0.5;
        float body = smoothstep(0.0, 0.5, spread - r + (lace - 0.47) * 0.9);
        float old = clamp(look.y / 160.0, 0.0, 1.0);

        churned.x = max(churned.x, look.x * body * smoothstep(0.0, 1.0, look.y) * smoothstep(0.30 + 0.34 * old, 0.46 + 0.34 * old, lace) * exp(-look.y / 150.0));

    }

    return churned;

}
