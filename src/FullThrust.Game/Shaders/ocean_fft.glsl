// Shared by the ocean wave kernels; mirrors OceanWaves.cs.

const int WaveSize = 256;
const int WaveCascades = 4;

// Complex fields per cascade, two real fields in each: slopes, horizontal displacement, height with the cross term of the Jacobian, and its stretch terms.
const int WaveFields = 4;

layout(std430, set = 1, binding = 0) readonly buffer WaveSpectrum {

    vec4 amplitudes[];

};

layout(std430, set = 1, binding = 1) buffer WaveFieldData {

    vec2 fields[];

};

layout(push_constant) uniform WavePush {

    // x: 0 for rows, 1 for columns in the FFT.
    ivec4 mode;

    // Patch sides in metres.
    vec4 patches;

    // x choppiness, y share of the foam kept since the last update, z the Jacobian below which crests break, w one over how far below it they are white all over.
    vec4 shape;

} wave;

vec2 ComplexMul(vec2 a, vec2 b) {

    return vec2(a.x * b.x - a.y * b.y, a.x * b.y + a.y * b.x);

}

// i times a complex number.
vec2 Rotate90(vec2 a) {

    return vec2(-a.y, a.x);

}
