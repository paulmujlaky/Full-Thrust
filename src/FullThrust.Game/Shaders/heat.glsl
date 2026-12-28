// Glow of hot surfaces and what the air's heat did to a stage, part or engine. Used by mesh.frag.

// Mirrors HeatSkins.MaxHinges.
const int MaxHinges = 4;

// Mirrors GpuHeat in Flight/Entry/HeatSkins.cs, where the fields are explained.
struct HeatSkin {

    vec4 flow;
    vec4 walls;
    vec4 ends;
    vec4 wash;
    vec4 scar;
    vec4 peaks;
    vec4 along;
    vec4 part;
    vec4 hinges[MaxHinges * 2];
    vec4 skirt;

};

// Light in cd/m2 that a black surface gives off at a temperature in kelvins: Wien's law as the eye weighs it, fitted from 900 to 2500 K.
vec3 Blackbody(float kelvin) {

    float t = clamp(kelvin, 500.0, 3500.0);
    float x = (t - 1000.0) * 0.001;
    float warm = max(x - 0.8, 0.0);
    vec3 tint = max(vec3(1.0, 0.04 + 0.236 * x - 0.026 * x * x, 0.067 * warm * warm), vec3(0.0));

    return tint / dot(tint, vec3(0.2126, 0.7152, 0.0722)) * exp(25.03 - 24100.0 / t);

}

// Mirrors Heating.Sheltered and Heating.Share.
const float HeatSheltered = 0.035;

float HeatShare(float cosine) {

    return HeatSheltered + 0.065 * smoothstep(-0.6, 0.0, cosine) + 0.90 * pow(clamp(cosine, 0.0, 1.0), 1.5);

}

// Temperatures add up and share out by their fourth powers, kept near 1.
float Fourth(float kelvin) {

    float t = kelvin * 0.001;

    return t * t * t * t;

}

float FourthRoot(float power) {

    return 1000.0 * sqrt(sqrt(max(power, 0.0)));

}
