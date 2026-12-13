#version 460
precision highp float;
precision highp int;

layout(location = 0) in vec3 WorldPosition;
layout(location = 1) in vec4 ColorValue;

layout(std140, binding = 1) uniform SkeletonFragmentUniforms
{
    vec3 CameraPosition;
    float FadeStartDistance;
    float FadeEndDistance;
};

layout(location = 0) out vec4 FragColor;

void main()
{
    vec4 color = ColorValue;

    if (FadeEndDistance > FadeStartDistance)
    {
        float dist = distance(CameraPosition, WorldPosition);
        float t = clamp((dist - FadeStartDistance) / (FadeEndDistance - FadeStartDistance), 0.0, 1.0);
        color.a *= 1.0 - t;
    }

    if (color.a <= 0.01)
    {
        discard;
    }

    FragColor = color;
}