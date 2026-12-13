#version 460
precision highp float;
precision highp int;
precision highp sampler2D;

layout(location = 0) in vec3 WorldPosition;
layout(location = 1) in vec3 WorldNormal;
layout(location = 3) in vec2 TextureCoordinate;

#define MAX_LIGHTS 4
#define PI 3.14159265

layout(std140, binding = 1) uniform DefaultFragmentUniforms
{
    vec3 AmbientColor;
    int LightCount;
    vec4 LightDirectionsAndIntensity[MAX_LIGHTS];
    vec3 LightColors[MAX_LIGHTS];
    int EnvironmentLightCount;
    vec4 EnvironmentLightDirections[MAX_LIGHTS];
    vec3 EnvironmentLightPowers[MAX_LIGHTS];
    vec3 CameraPosition;
    int UseViewBasedLighting;
    int UseFlatShading;
    int HasDiffuseMap;
    int UVLayerCount;
    vec4 BaseColor;
    float MaterialSpecularStrength;
    float MaterialSpecularPower;
    int DepthPrepass;
};
layout(binding = 40) uniform sampler2D DiffuseMap;

layout(location = 0) out vec4 FragColor;

#include "Shadows.glsl"
#include "AmbientOcclusion.glsl"
#include "RayTracing.glsl"

void main()
{
    if (ShadowPass != 0 || (DepthPrepass != 0 && RayTracingSurfacePass == 0))
    {
        FragColor = vec4(0.0);
        return;
    }

    vec3 normal = normalize(WorldNormal);

    if (!gl_FrontFacing)
    {
        normal = -normal;
    }

    if (DepthPrepass != 0)
    {
        FragColor = EncodeRayTracingSurface(normal, 1.0, 0.0);
        return;
    }

    bool rayTraced = HasRayTracedLighting();
    vec4 rayTracedShadows = rayTraced ? FetchRayTracedShadows() : vec4(1.0);

    vec3 viewDirection = normalize(CameraPosition - WorldPosition);
    vec3 ambient = rayTraced ? FetchRayTracedDiffuse() : AmbientColor * ScreenSpaceOcclusion();
    vec4 surfaceColor = BaseColor;

    if (HasDiffuseMap != 0 && UVLayerCount > 0)
    {
        surfaceColor *= texture(DiffuseMap, TextureCoordinate);
    }

    if (UseFlatShading != 0)
    {
        FragColor = surfaceColor;
        return;
    }

    if (UseViewBasedLighting != 0)
    {
        float facing = max(dot(normal, viewDirection), 0.0);
        vec3 lit = (ambient + vec3(facing)) * surfaceColor.rgb;
        FragColor = vec4(lit, surfaceColor.a);
        return;
    }

    vec3 diffuse = vec3(0.0);
    vec3 specular = vec3(0.0);

    int count = clamp(LightCount, 0, MAX_LIGHTS);
    for (int i = 0; i < count; i++)
    {
        vec3 lightDirection = normalize(-LightDirectionsAndIntensity[i].xyz);
        float lightIntensity = LightDirectionsAndIntensity[i].w;
        float nDotL = max(dot(normal, lightDirection), 0.0);
        diffuse += LightColors[i] * (lightIntensity * nDotL);

        if (nDotL > 0.0)
        {
            vec3 reflected = reflect(-lightDirection, normal);
            float spec = pow(max(dot(viewDirection, reflected), 0.0), MaterialSpecularPower);
            specular += LightColors[i] * (lightIntensity * spec * MaterialSpecularStrength);
        }
    }

    int environmentCount = clamp(EnvironmentLightCount, 0, MAX_LIGHTS);
    for (int i = 0; i < environmentCount; i++)
    {
        vec3 lightDirection = EnvironmentLightDirections[i].xyz;
        float nDotL = max(dot(normal, lightDirection), 0.0);
        if (nDotL <= 0.0)
        {
            continue;
        }

        float visibility = rayTraced ? rayTracedShadows[i] : (i < ShadowCount ? ShadowVisibility(i, WorldPosition, normal) : 1.0);
        vec3 lightColor = EnvironmentLightPowers[i] / PI * visibility;
        vec3 reflected = reflect(-lightDirection, normal);
        float spec = pow(max(dot(viewDirection, reflected), 0.0), MaterialSpecularPower);
        diffuse += lightColor * nDotL;
        specular += lightColor * (spec * MaterialSpecularStrength);
    }

    vec3 lit = ((ambient + diffuse) * surfaceColor.rgb) + specular;
    FragColor = vec4(lit, surfaceColor.a);
}