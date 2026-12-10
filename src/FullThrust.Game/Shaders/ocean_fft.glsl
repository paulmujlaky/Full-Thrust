// Shared by the ocean wave kernels; mirrors OceanWaves.cs.

const int WaveSize = 256;
const int WaveCascades = 3;

// Slopes along x and z, the displacement Jacobian's terms and height: three complex fields per cascade.
const int WaveFields = 3;

layout(std430, set = 1, binding = 0) readonly buffer WaveSpectrum {

    vec4 amplitudes[];

};

layout(std430, set = 1, binding = 1) buffer WaveFieldData {

    vec2 fields[];

};

layout(push_constant) uniform WavePush {

    // x: 0 for rows, 1 for columns in the FFT; y: choppiness in thousandths for the Jacobian.
    ivec4 mode;

    // Patch sides in metres.
    vec4 patches;

    // Each cascade's mean square slope at the reference wind.
    vec4 variances;

} wave;

vec2 ComplexMul(vec2 a, vec2 b) {

    return vec2(a.x * b.x - a.y * b.y, a.x * b.y + a.y * b.x);

}

// i times a complex number.
vec2 Rotate90(vec2 a) {

    return vec2(-a.y, a.x);

}
