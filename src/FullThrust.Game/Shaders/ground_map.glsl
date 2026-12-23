// Maps of the ground round the eye, rebuilt each frame for fields that cost too much to work out at every pixel or step. Their spacing grows with distance in proportion, past the first stretch.

struct GroundMap {

    // The point of the body under the eye, and two directions along the ground there.
    vec3 up;
    vec3 east;
    vec3 north;

    // Metres over which the spacing holds, and how many e-folds past it the map reaches.
    float near;
    float span;

};

// Such a map as far as reach along the ground.
GroundMap GroundMapReaching(float reach) {

    return GroundMap(frame.groundMapUp.xyz, frame.groundMapEast.xyz, frame.groundMapNorth.xyz, frame.groundMapUp.w, log(1.0 + reach / frame.groundMapUp.w));

}

// The direction from the body's centre through a point of the map, -1 to 1 across, and the metres of ground a step of the map covers there.
vec3 GroundMapDirection(GroundMap map, float bodyRadius, vec2 s, float step, out float width) {

    float along = min(length(s), 1.0);
    float ground = map.near * (exp(along * map.span) - 1.0);
    vec2 offset = s / max(length(s), 1e-6) * min(ground / bodyRadius, 1.0);

    width = (ground + map.near) * map.span * step;

    return map.up * sqrt(max(1.0 - dot(offset, offset), 0.0)) + map.east * offset.x + map.north * offset.y;

}

// Where the ground under a point lies in the map, 0 to 1 across.
vec2 GroundMapUv(GroundMap map, vec3 centre, float bodyRadius, vec3 p) {

    // From the eye rather than the body's centre, which a float only places to half a metre.
    vec3 offset = p - frame.cameraPosition.xyz;
    vec2 along = vec2(dot(offset, map.east), dot(offset, map.north)) * (bodyRadius / length(p - centre));
    float ground = length(along);

    return along / max(ground, 1e-3) * min(log(1.0 + ground / map.near) / map.span, 1.0) * 0.5 + 0.5;

}
