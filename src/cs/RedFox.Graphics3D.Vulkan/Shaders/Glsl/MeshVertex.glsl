precision highp float;
precision highp int;
precision highp sampler2D;
precision highp usampler2D;

#ifdef NORMAL_LINES
layout(binding = 16) uniform sampler2D NormalPositionBuffer;
layout(binding = 17) uniform sampler2D NormalDirectionBuffer;
#else
layout (location = 0) in vec3 Positions;
layout (location = 1) in vec3 Normals;
#endif

layout(std140, binding = 0) uniform MeshVertexUniforms
{
    float NormalLength;
    mat4 Model;
    mat4 NormalMatrix;
    mat4 SceneAxis;
    mat4 View;
    mat4 Projection;
    float ClipDepthBias;
    int UVLayerCount;
    int UVLayerIndex;
    int SkinInfluenceCount;
    int SkinningMode;
    int MorphTargetCount;
    int HasTangents;
    int CaptureVertices;
    int HasPreviousVertices;
    mat4 PreviousViewProjection;
};

layout(binding = 18) uniform sampler2D UVLayerBuffer;
layout(binding = 19) uniform usampler2D BoneIndexBuffer;
layout(binding = 20) uniform sampler2D BoneWeightBuffer;
layout(binding = 21) uniform sampler2D SkinTransformBuffer;
layout(binding = 22) uniform sampler2D MorphDeltaBuffer;
layout(binding = 23) uniform sampler2D MorphWeightBuffer;
layout(binding = 24) uniform sampler2D TangentBuffer;

layout(std430, binding = 32) buffer CapturedVertexBuffer
{
    float CapturedVertices[];
};

layout(std430, binding = 33) readonly buffer PreviousVertexBuffer
{
    float PreviousVertices[];
};

layout(location = 4) out vec4 CurrentClipPosition;
layout(location = 5) out vec4 PreviousClipPosition;
layout(location = 0) out vec3 WorldPosition;
layout(location = 1) out vec3 WorldNormal;
layout(location = 2) out vec4 WorldTangent;
layout(location = 3) out vec2 TextureCoordinate;

const int SkinningModeLinear = 0;
const int SkinningModeDualQuaternion = 1;

ivec2 GetLinearTextureCoordinate(ivec2 textureDimensions, int index)
{
    int width = max(textureDimensions.x, 1);
    return ivec2(index % width, index / width);
}

uvec4 FetchUIntBufferTexel(usampler2D textureSampler, int index)
{
    return texelFetch(textureSampler, GetLinearTextureCoordinate(textureSize(textureSampler, 0), index), 0);
}

vec4 FetchFloatBufferTexel(sampler2D textureSampler, int index)
{
    return texelFetch(textureSampler, GetLinearTextureCoordinate(textureSize(textureSampler, 0), index), 0);
}

vec4 QuaternionMultiply(vec4 a, vec4 b)
{
    return vec4(
        a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
        a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
        a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w,
        a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);
}

vec4 QuaternionConjugate(vec4 q)
{
    return vec4(-q.xyz, q.w);
}

vec3 RotateVectorByQuaternion(vec3 value, vec4 q)
{
    vec4 valueQuat = vec4(value, 0.0);
    vec4 rotatedQuat = QuaternionMultiply(QuaternionMultiply(q, valueQuat), QuaternionConjugate(q));
    return rotatedQuat.xyz;
}

vec4 QuaternionFromMatrix(mat3 matrix)
{
    mat3 m = transpose(matrix);

    float trace = m[0][0] + m[1][1] + m[2][2];
    vec4 result;

    if (trace > 0.0)
    {
        float s = sqrt(trace + 1.0) * 2.0;
        result.w = 0.25 * s;
        result.x = (m[2][1] - m[1][2]) / s;
        result.y = (m[0][2] - m[2][0]) / s;
        result.z = (m[1][0] - m[0][1]) / s;
        return result;
    }

    if (m[0][0] > m[1][1] && m[0][0] > m[2][2])
    {
        float s = sqrt(1.0 + m[0][0] - m[1][1] - m[2][2]) * 2.0;
        result.w = (m[2][1] - m[1][2]) / s;
        result.x = 0.25 * s;
        result.y = (m[0][1] + m[1][0]) / s;
        result.z = (m[0][2] + m[2][0]) / s;
        return result;
    }

    if (m[1][1] > m[2][2])
    {
        float s = sqrt(1.0 + m[1][1] - m[0][0] - m[2][2]) * 2.0;
        result.w = (m[0][2] - m[2][0]) / s;
        result.x = (m[0][1] + m[1][0]) / s;
        result.y = 0.25 * s;
        result.z = (m[1][2] + m[2][1]) / s;
        return result;
    }

    float sLast = sqrt(1.0 + m[2][2] - m[0][0] - m[1][1]) * 2.0;
    result.w = (m[1][0] - m[0][1]) / sLast;
    result.x = (m[0][2] + m[2][0]) / sLast;
    result.y = (m[1][2] + m[2][1]) / sLast;
    result.z = 0.25 * sLast;
    return result;
}

void BuildDualQuaternion(mat4 transform, out vec4 rotationQuaternion, out vec4 dualQuaternion)
{
    rotationQuaternion = normalize(QuaternionFromMatrix(mat3(transform)));
    vec3 translation = transform[3].xyz;
    vec4 translationQuaternion = vec4(translation, 0.0);
    dualQuaternion = 0.5 * QuaternionMultiply(translationQuaternion, rotationQuaternion);
}

vec3 TransformPositionByDualQuaternion(vec3 position, vec4 rotationQuaternion, vec4 dualQuaternion)
{
    vec3 rotatedPosition = RotateVectorByQuaternion(position, rotationQuaternion);
    vec4 translationQuaternion = QuaternionMultiply(dualQuaternion, QuaternionConjugate(rotationQuaternion));
    vec3 translation = 2.0 * translationQuaternion.xyz;
    return rotatedPosition + translation;
}

mat4 LoadSkinTransform(uint boneIndex)
{
    int rowIndex = int(boneIndex) * 4;
    return mat4(
        FetchFloatBufferTexel(SkinTransformBuffer, rowIndex + 0),
        FetchFloatBufferTexel(SkinTransformBuffer, rowIndex + 1),
        FetchFloatBufferTexel(SkinTransformBuffer, rowIndex + 2),
        FetchFloatBufferTexel(SkinTransformBuffer, rowIndex + 3));
}

vec2 ResolveTextureCoordinate(uint vertexIndex)
{
    if (UVLayerCount <= 0)
    {
        return vec2(0.0);
    }

    int layerIndex = clamp(UVLayerIndex, 0, UVLayerCount - 1);
    int bufferIndex = (int(vertexIndex) * UVLayerCount) + layerIndex;
    return FetchFloatBufferTexel(UVLayerBuffer, bufferIndex).xy;
}

void ResolveMorphedVertex(uint vertexIndex, inout vec3 position, inout vec3 normal)
{
    int baseIndex = int(vertexIndex) * MorphTargetCount;
    for (int targetIndex = 0; targetIndex < MorphTargetCount; targetIndex++)
    {
        float weight = FetchFloatBufferTexel(MorphWeightBuffer, targetIndex).x;
        if (weight == 0.0)
        {
            continue;
        }

        int deltaIndex = (baseIndex + targetIndex) * 2;
        position += FetchFloatBufferTexel(MorphDeltaBuffer, deltaIndex).xyz * weight;
        normal += FetchFloatBufferTexel(MorphDeltaBuffer, deltaIndex + 1).xyz * weight;
    }
}

void ResolveSkinnedVertex(uint vertexIndex, vec3 sourcePosition, vec3 sourceNormal, vec3 sourceTangent, out vec3 outputPosition, out vec3 outputNormal, out vec3 outputTangent)
{
    outputPosition = sourcePosition;
    outputNormal = sourceNormal;
    outputTangent = sourceTangent;

    if (SkinInfluenceCount <= 0)
    {
        return;
    }

    outputPosition = vec3(0.0);
    outputNormal = vec3(0.0);
    outputTangent = vec3(0.0);
    float totalWeight = 0.0;

    vec4 blendedRotationQuaternion = vec4(0.0);
    vec4 blendedDualQuaternion = vec4(0.0);
    bool hasQuaternionReference = false;
    vec4 quaternionReference = vec4(0.0);

    int baseIndex = int(vertexIndex) * SkinInfluenceCount;
    for (int influenceIndex = 0; influenceIndex < SkinInfluenceCount; influenceIndex++)
    {
        float weight = FetchFloatBufferTexel(BoneWeightBuffer, baseIndex + influenceIndex).x;
        if (weight <= 0.0)
        {
            continue;
        }

        uint boneIndex = FetchUIntBufferTexel(BoneIndexBuffer, baseIndex + influenceIndex).x;
        mat4 transform = LoadSkinTransform(boneIndex);

        if (SkinningMode == SkinningModeDualQuaternion)
        {
            vec4 rotationQuaternion;
            vec4 dualQuaternion;
            BuildDualQuaternion(transform, rotationQuaternion, dualQuaternion);

            if (!hasQuaternionReference)
            {
                quaternionReference = rotationQuaternion;
                hasQuaternionReference = true;
            }
            else if (dot(rotationQuaternion, quaternionReference) < 0.0)
            {
                rotationQuaternion = -rotationQuaternion;
                dualQuaternion = -dualQuaternion;
            }

            blendedRotationQuaternion += rotationQuaternion * weight;
            blendedDualQuaternion += dualQuaternion * weight;
        }
        else
        {
            outputPosition += (transform * vec4(sourcePosition, 1.0)).xyz * weight;
            outputNormal += (mat3(transform) * sourceNormal) * weight;
            outputTangent += (mat3(transform) * sourceTangent) * weight;
        }

        totalWeight += weight;
    }

    if (totalWeight <= 0.0)
    {
        outputPosition = sourcePosition;
        outputNormal = sourceNormal;
        outputTangent = sourceTangent;
        return;
    }

    if (SkinningMode == SkinningModeDualQuaternion)
    {
        float quaternionLength = length(blendedRotationQuaternion);
        if (quaternionLength > 1e-8)
        {
            vec4 normalizedRotationQuaternion = blendedRotationQuaternion / quaternionLength;
            vec4 normalizedDualQuaternion = blendedDualQuaternion / quaternionLength;
            outputPosition = TransformPositionByDualQuaternion(sourcePosition, normalizedRotationQuaternion, normalizedDualQuaternion);
            outputNormal = RotateVectorByQuaternion(sourceNormal, normalizedRotationQuaternion);
            outputTangent = RotateVectorByQuaternion(sourceTangent, normalizedRotationQuaternion);
            return;
        }

        outputPosition = sourcePosition;
        outputNormal = sourceNormal;
        outputTangent = sourceTangent;
        return;
    }

    outputPosition /= totalWeight;
    outputNormal /= totalWeight;
    outputTangent /= totalWeight;
}

void main()
{
#ifdef NORMAL_LINES
    int vertexIndex = gl_VertexIndex / 2;
    vec3 morphedPosition = FetchFloatBufferTexel(NormalPositionBuffer, vertexIndex).xyz;
    vec3 morphedNormal = FetchFloatBufferTexel(NormalDirectionBuffer, vertexIndex).xyz;
#else
    int vertexIndex = gl_VertexIndex;
    vec3 morphedPosition = Positions;
    vec3 morphedNormal = Normals;
#endif
    ResolveMorphedVertex(uint(vertexIndex), morphedPosition, morphedNormal);

    vec4 tangent = HasTangents != 0 ? FetchFloatBufferTexel(TangentBuffer, vertexIndex) : vec4(0.0);

    vec3 resolvedPosition;
    vec3 resolvedNormal;
    vec3 resolvedTangent;
    ResolveSkinnedVertex(uint(vertexIndex), morphedPosition, morphedNormal, tangent.xyz, resolvedPosition, resolvedNormal, resolvedTangent);

    mat4 worldMatrix = SceneAxis * Model;
    vec4 worldPosition = worldMatrix * vec4(resolvedPosition, 1.0);
    WorldPosition = worldPosition.xyz;
    WorldNormal = normalize(mat3(NormalMatrix) * resolvedNormal);

    float handedness = tangent.w < 0.0 ? -1.0 : 1.0;
    WorldTangent = HasTangents != 0 ? vec4(mat3(worldMatrix) * resolvedTangent, determinant(mat3(worldMatrix)) < 0.0 ? -handedness : handedness) : vec4(0.0);
    TextureCoordinate = ResolveTextureCoordinate(uint(vertexIndex));

#ifdef NORMAL_LINES
    worldPosition.xyz += WorldNormal * NormalLength * float(gl_VertexIndex % 2);
#endif
    vec4 viewPosition = View * worldPosition;
    gl_Position = Projection * viewPosition;

    int captureOffset = vertexIndex * 8;
    if (CaptureVertices != 0)
    {
        CapturedVertices[captureOffset + 0] = worldPosition.x;
        CapturedVertices[captureOffset + 1] = worldPosition.y;
        CapturedVertices[captureOffset + 2] = worldPosition.z;
        CapturedVertices[captureOffset + 3] = WorldNormal.x;
        CapturedVertices[captureOffset + 4] = WorldNormal.y;
        CapturedVertices[captureOffset + 5] = WorldNormal.z;
        CapturedVertices[captureOffset + 6] = TextureCoordinate.x;
        CapturedVertices[captureOffset + 7] = TextureCoordinate.y;
    }

    vec3 previousPosition = HasPreviousVertices != 0 ? vec3(PreviousVertices[captureOffset], PreviousVertices[captureOffset + 1], PreviousVertices[captureOffset + 2]) : worldPosition.xyz;
    CurrentClipPosition = gl_Position;
    PreviousClipPosition = PreviousViewProjection * vec4(previousPosition, 1.0);
    if (ClipDepthBias != 0.0)
    {
        vec4 biasedPosition = Projection * vec4(viewPosition.xy, viewPosition.z * (1.0 - ClipDepthBias), 1.0);
        gl_Position.z = biasedPosition.z / biasedPosition.w * gl_Position.w;
    }
}