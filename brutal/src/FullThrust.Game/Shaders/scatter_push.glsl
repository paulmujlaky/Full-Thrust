// Mirrors ScatterDrawPush in Scatter/ScatterRenderer.cs.
layout(push_constant) uniform Push {

    // x: view (0 the camera, then each cascade); y: shadow cascade to project into, -1 for the camera.
    ivec4 view;

} pc;
