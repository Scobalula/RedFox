#version 460
precision highp float;

layout(std140, binding = 1) uniform WireframeFragmentUniforms
{
    vec4 WireframeColor;
};

layout(location = 0) out vec4 FragColor;

void main()
{
    FragColor = vec4(WireframeColor.rgb * WireframeColor.a, WireframeColor.a);
}
