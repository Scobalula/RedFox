layout(std140, binding = 5) uniform RayTracingUniforms
{
    int RayTracingSurfacePass;
    int HasRayTracedDiffuseMap;
};
layout(binding = 64) uniform highp sampler2D RayTracedDiffuseMap;
layout(binding = 65) uniform highp sampler2D RayTracedSpecularMap;
layout(binding = 66) uniform highp sampler2D RayTracedShadowMap;

layout(location = 4) in vec4 CurrentClipPosition;
layout(location = 5) in vec4 PreviousClipPosition;

const float RayTracedDepthTolerance = 0.00001;

vec2 OctahedralEncode(vec3 normal)
{
    normal /= abs(normal.x) + abs(normal.y) + abs(normal.z);
    vec2 encoded = normal.z >= 0.0 ? normal.xy : (1.0 - abs(normal.yx)) * vec2(normal.x >= 0.0 ? 1.0 : -1.0, normal.y >= 0.0 ? 1.0 : -1.0);
    return encoded;
}

vec4 EncodeRayTracingSurface(vec3 normal, float roughness, float metallic)
{
    vec2 motion = (CurrentClipPosition.xy / CurrentClipPosition.w - PreviousClipPosition.xy / PreviousClipPosition.w) * 0.5;
    float previousDepth = PreviousClipPosition.z / PreviousClipPosition.w * 0.5 + 0.5;
    return vec4(uintBitsToFloat(packSnorm2x16(OctahedralEncode(normalize(normal)))), uintBitsToFloat(packUnorm2x16(vec2(roughness, metallic))), uintBitsToFloat(packHalf2x16(motion)), previousDepth);
}

bool HasRayTracedLighting()
{
    if (HasRayTracedDiffuseMap == 0)
    {
        return false;
    }

    return gl_FragCoord.z <= texelFetch(SceneDepthMap, ivec2(gl_FragCoord.xy), 0).r + RayTracedDepthTolerance;
}

vec3 FetchRayTracedDiffuse()
{
    return texelFetch(RayTracedDiffuseMap, ivec2(gl_FragCoord.xy), 0).rgb;
}

vec3 FetchRayTracedSpecular()
{
    return texelFetch(RayTracedSpecularMap, ivec2(gl_FragCoord.xy), 0).rgb;
}

vec4 FetchRayTracedShadows()
{
    return texelFetch(RayTracedShadowMap, ivec2(gl_FragCoord.xy), 0);
}
