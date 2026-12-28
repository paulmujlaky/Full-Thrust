// What the weather leaves on the ground: fresh snow, dust, wet soil and puddles.

float RippleHash(vec2 p) {

    uvec2 q = uvec2(ivec2(floor(p + 0.5))) * uvec2(1597334673u, 3812015801u);
    uint h = (q.x ^ q.y) * 1597334673u;

    return float((h ^ (h >> 15u)) & 0xFFFFu) / 65535.0;

}

// Slope of the rings raindrops send across still water, in cells of a given size.
vec2 DropRings(vec2 p, float cellSize, float share, float time) {

    vec2 at = p / cellSize;
    vec2 cell = floor(at);
    vec2 slope = vec2(0.0);

    for (int y = -1; y <= 1; y++) {

        for (int x = -1; x <= 1; x++) {

            vec2 c = cell + vec2(x, y);
            float beat = time * 1.3 + RippleHash(c);
            float age = fract(beat);
            vec2 drop = c + floor(beat) * vec2(17.0, 31.0);

            if (RippleHash(drop) > share) {

                continue;

            }

            vec2 offset = at - c - 0.2 - 0.6 * vec2(RippleHash(drop + 401.0), RippleHash(drop + 907.0));
            float d = length(offset);

            // Rings a few centimetres apart widen at a steady pace and fade as they go.
            float front = d - age;
            float ring = exp(-front * front * 90.0) * (1.0 - age) * (1.0 - age) * smoothstep(0.0, 0.06, d);

            slope += offset / max(d, 1e-3) * (cos(front * 38.0) * ring);

        }

    }

    return slope;

}

void ApplyGroundWeather(inout Surface s, inout vec3 n, vec3 detailPos, vec3 up, vec3 bodyUp, mat3 modelBasis, float tilt, float relief, float patchy, float shore, float forest, float snow, float sand, float rock, float metresPerPixel) {

    if (shore < 0.2) {

        return;

    }

    float wetness = weather.surface.x;
    float puddles = weather.surface.y;
    float freshSnow = weather.surface.z;
    float dust = weather.surface.w;

    // Snow settles first in hollows and on level ground, and only where the ground is cold.
    if (freshSnow > 0.02) {

        float cold = 1.0 - smoothstep(-1.0, 4.0, textureLod(surfaceClimate, bodyUp, 0.0).b);
        float uneven = 0.6 * DetailNoise(18.0, 73.0, metresPerPixel) + 0.4 * DetailNoise(4.5, 91.0, metresPerPixel) - 0.35 * relief;
        float settled = smoothstep(0.62 - 0.6 * freshSnow, 0.82 - 0.5 * freshSnow, uneven) * (1.0 - smoothstep(0.14, 0.4, tilt)) * (1.0 - 0.5 * forest) * (1.0 - snow) * cold;

        s.albedo = mix(s.albedo, vec3(0.86, 0.89, 0.93), settled * 0.92);
        s.roughness = mix(s.roughness, 0.55, settled * 0.8);

    }

    if (dust > 0.02) {

        float film = dust * (1.0 - smoothstep(0.16, 0.42, tilt)) * (0.5 + 0.5 * DetailNoise(36.0, 51.0, metresPerPixel));

        s.albedo = mix(s.albedo, vec3(0.42, 0.31, 0.20), film * 0.4);
        s.roughness = mix(s.roughness, max(s.roughness, 0.92), film * 0.6);

    }

    float thawed = 1.0 - smoothstep(0.15, 0.55, snow);
    float wet = wetness * thawed * (1.0 - 0.35 * forest);

    if (wet <= 0.01) {

        return;

    }

    // Water filling the pores of soil lets light in deeper before it comes back out, so soil darkens far more than rock.
    float porosity = clamp(mix(0.82, 0.35, rock) * (1.0 - 0.3 * sand), 0.2, 0.95);
    float damp = wet * (0.75 + 0.25 * DetailNoise(22.0, 11.0, metresPerPixel));
    float near = 1.0 - smoothstep(1.5, 14.0, metresPerPixel);

    s.albedo *= mix(1.0, mix(0.84, 0.46, porosity), damp);
    s.roughness = mix(s.roughness, min(s.roughness, 0.3), damp * 0.6 * near);

    // Water runs off anything steeper than some eight degrees.
    float level = 1.0 - smoothstep(0.001, 0.01, tilt);
    float supply = puddles * level * thawed * (1.0 - 0.65 * sand) * (1.0 - 0.35 * forest);
    float shown = 1.0 - smoothstep(2.0, 24.0, metresPerPixel);

    if (supply * shown <= 0.02) {

        return;

    }

    // Basins that stay where they are and only fill, stretched to an even spread by as much as the octaves still seen have lost with distance.
    float broadSeen = 0.45 * (1.0 - smoothstep(10.0, 20.0, metresPerPixel));
    float middleSeen = 0.38 * (1.0 - smoothstep(2.75, 5.5, metresPerPixel));
    float stretch = 0.94 / max(length(vec2(broadSeen, middleSeen)), 0.2);
    float basin = 0.5 + (0.45 * (DetailNoise(40.0, 3.0, metresPerPixel) - 0.5) + 0.38 * (DetailNoise(11.0, 17.0, metresPerPixel) - 0.5)) * stretch + 0.12 * (DetailNoise(2.4, 43.0, metresPerPixel) - 0.5) - 0.4 * relief - 0.12 * patchy;

    // Basins spread about a half by some 0.18, so even a downpour fills only the deepest tenth of them.
    float line = mix(1.0, 0.72, supply);
    float depth = clamp((basin - line) / 0.15, 0.0, 1.0);
    float puddle = smoothstep(0.0, 0.5, depth) * shown;
    float rim = smoothstep(-0.12, 0.03, basin - line) * (1.0 - puddle) * supply * shown;

    s.albedo *= 1.0 - 0.3 * rim;
    s.roughness = mix(s.roughness, 0.2, rim * 0.7);

    if (puddle <= 0.005) {

        return;

    }

    vec3 water = up;
    float rippled = 1.0 - smoothstep(0.02, 0.25, metresPerPixel);

    if (rippled > 0.01) {

        vec3 side = normalize(cross(bodyUp, abs(bodyUp.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0)));
        vec3 fore = cross(bodyUp, side);
        vec3 sideAxis = normalize(modelBasis * side);
        vec3 foreAxis = normalize(modelBasis * fore);
        vec2 p = vec2(dot(detailPos, side), dot(detailPos, fore));
        vec2 slope = vec2(0.0);

        float time = weather.clock.x;
        float rain = WeatherRain() * (1.0 - WeatherSnowFraction());

        if (rain > 0.02) {

            float share = clamp(0.15 + rain, 0.0, 1.0);

            slope += 0.09 * DropRings(p, 0.3, share, time) + 0.09 * DropRings(p + vec2(17.3, 9.1), 0.55, share, time * 0.8);

        }

        // Wind raises centimetre ripples once it passes some three metres a second.
        vec2 wind = vec2(dot(WeatherWind(), sideAxis), dot(WeatherWind(), foreAxis));
        float speed = length(wind);

        if (speed > 2.5) {

            vec2 along = wind / speed;

            slope += along * ((sin(dot(p, along) * 14.0 - time * (3.0 + 0.3 * speed)) + 0.5 * cos(dot(p, vec2(along.y + 0.4 * along.x, -along.x + 0.4 * along.y)) * 21.0 - time * 4.2)) * min((speed - 2.5) / 14.0, 1.0) * 0.018 * depth);

        }

        water = normalize(up - (sideAxis * slope.x + foreAxis * slope.y) * rippled);

    }

    s.albedo *= mix(1.0, 0.58, puddle * (0.5 + 0.5 * depth));
    s.reflectance = mix(s.reflectance, 0.02, puddle);
    s.roughness = mix(s.roughness, mix(0.07, 0.025, depth), puddle);
    n = normalize(mix(n, water, puddle));

}
