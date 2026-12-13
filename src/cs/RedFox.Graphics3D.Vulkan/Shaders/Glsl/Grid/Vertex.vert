#version 460
precision highp float;
precision highp int;

layout(std140, binding = 0) uniform GridVertexUniforms
{
    mat4 View;
    mat4 Projection;
    mat4 InverseView;
    mat4 InverseProjection;
};

const vec2 GridPositions[4] = vec2[4](
    vec2(-1.0, -1.0),
    vec2(1.0, -1.0),
    vec2(1.0, 1.0),
    vec2(-1.0, 1.0)
);

const int GridIndices[6] = int[6](0, 1, 2, 2, 3, 0);

layout(location = 0) out vec3 NearPoint;
layout(location = 1) out vec3 FarPoint;

vec3 UnprojectPoint(vec2 position, float depth)
{
    vec4 unprojected = InverseView * InverseProjection * vec4(position, depth, 1.0);
    return unprojected.xyz / unprojected.w;
}

void main()
{
    int index = GridIndices[gl_VertexIndex];
    vec2 position = GridPositions[index];

    NearPoint = UnprojectPoint(position, -1.0);
    FarPoint = UnprojectPoint(position, 1.0);
    gl_Position = vec4(position, 0.0, 1.0);
}