#version 460
precision highp float;
precision highp int;
precision highp sampler2D;

layout(binding = 40) uniform sampler2D SourceTexture;
layout(std140, binding = 1) uniform SkyboxRotationFragmentUniforms
{
    vec2 TargetSize;
    float SourceLod;
    float RotationOffset;
};

layout(location = 0) out vec4 FragColor;

void main()
{
    vec2 uv = gl_FragCoord.xy / TargetSize;
    FragColor = textureLod(SourceTexture, vec2(uv.x + RotationOffset, uv.y), SourceLod);
}
