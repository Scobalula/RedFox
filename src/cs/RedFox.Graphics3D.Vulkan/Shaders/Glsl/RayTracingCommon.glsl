#define PI 3.14159265
#define MAX_LIGHTS 4

layout(std140, binding = 0) uniform RayTracingParameters
{
    mat4 InverseViewProjection;
    mat4 PreviousViewProjection;
    vec4 CameraPosition;
    vec4 EnvironmentLightDirections[MAX_LIGHTS];
    vec4 EnvironmentLightPowers[MAX_LIGHTS];
    vec4 LightDirections[MAX_LIGHTS];
    vec4 LightColors[MAX_LIGHTS];
    ivec4 Counts;
    vec4 Environment;
    ivec4 Resolution;
};

layout(push_constant) uniform RayTracingPush
{
    int Step;
};

layout(binding = 2) uniform sampler2D DepthMap;
layout(binding = 3) uniform sampler2D SurfaceMap;
layout(binding = 4) uniform sampler2D EnvironmentMap;
layout(binding = 5, rgba16f) uniform writeonly image2D OutDiffuse;
layout(binding = 6, rgba16f) uniform writeonly image2D OutSpecular;
layout(binding = 7, rgba16f) uniform writeonly image2D OutShadow;
layout(binding = 9) uniform sampler2D InDiffuse;
layout(binding = 10) uniform sampler2D InSpecular;
layout(binding = 11) uniform sampler2D InShadow;
layout(binding = 12) uniform sampler2D HistoryDiffuse;
layout(binding = 13) uniform sampler2D HistorySpecular;
layout(binding = 14) uniform sampler2D HistoryShadow;
layout(binding = 15) uniform sampler2D PreviousDepthMap;
layout(binding = 16) uniform sampler2D PreviousSurfaceMap;

vec3 OctahedralDecode(vec2 encoded)
{
    vec3 normal = vec3(encoded, 1.0 - abs(encoded.x) - abs(encoded.y));
    if (normal.z < 0.0)
    {
        normal.xy = (1.0 - abs(normal.yx)) * vec2(normal.x >= 0.0 ? 1.0 : -1.0, normal.y >= 0.0 ? 1.0 : -1.0);
    }

    return normalize(normal);
}

vec3 DecodeNormal(vec4 surface)
{
    return OctahedralDecode(unpackSnorm2x16(floatBitsToUint(surface.x)));
}

float DecodeRoughness(vec4 surface)
{
    return unpackUnorm2x16(floatBitsToUint(surface.y)).x;
}

vec2 DecodeMotion(vec4 surface)
{
    return unpackHalf2x16(floatBitsToUint(surface.z));
}

vec3 ReconstructPosition(ivec2 pixel, float depth)
{
    vec2 ndc = (vec2(pixel) + 0.5) / vec2(Resolution.xy) * 2.0 - 1.0;
    vec4 position = InverseViewProjection * vec4(ndc, depth * 2.0 - 1.0, 1.0);
    return position.xyz / position.w;
}

float LinearDepthDifference(float a, float b)
{
    return abs(a - b) / max(max(a, b), 1e-6);
}

float Luminance(vec3 color)
{
    return dot(color, vec3(0.2126, 0.7152, 0.0722));
}

vec3 StudioEnvironment(vec3 direction, float roughness)
{
    vec3 ground = vec3(0.035, 0.035, 0.038);
    vec3 horizon = vec3(0.22, 0.22, 0.23);
    vec3 sky = vec3(0.50, 0.52, 0.56);
    float up = direction.y;
    vec3 color = up >= 0.0 ? mix(horizon, sky, pow(up, 0.55)) : mix(horizon, ground, pow(-up, 0.35));
    float spread = mix(0.02, 0.9, roughness);
    float box = smoothstep(1.0 - spread, 1.0, dot(direction, normalize(vec3(0.48, 0.78, 0.40))));

    return color + vec3(1.6, 1.55, 1.45) * box * mix(1.0, 0.25, roughness);
}

vec3 SampleEnvironment(vec3 direction, float roughness)
{
    if (Counts.z == 0)
    {
        return StudioEnvironment(direction, roughness);
    }

    vec2 uv = vec2(atan(direction.z, direction.x) / (2.0 * PI) + 0.5, acos(clamp(direction.y, -1.0, 1.0)) / PI);
    float lod = roughness * max(Environment.x - 1.0, 0.0);
    return textureLod(EnvironmentMap, uv, lod).rgb * Environment.y;
}
