#version 460
precision highp float;

void main()
{
    vec2 positions[3] = vec2[](
        vec2(-1.0, -1.0),
        vec2(-1.0, 3.0),
        vec2(3.0, -1.0));

    gl_Position = vec4(positions[gl_VertexIndex], 0.0, 1.0);
}
