using System.Numerics;
using RedFox.Graphics3D.Buffers;

namespace RedFox.Graphics3D;

/// <summary>
/// Builds unit-sized meshes with normals, UVs and tangents.
/// </summary>
public static class MeshShapeBuilder
{
    private const int Segments = 64;

    private const int Rings = 32;

    /// <summary>
    /// Builds a mesh of the shape.
    /// </summary>
    /// <param name="shape">The shape to build.</param>
    /// <param name="name">The mesh name.</param>
    /// <returns>The mesh.</returns>
    public static Mesh Build(MeshShape shape, string name)
    {
        List<Vector3> positions	= [];
        List<Vector3> normals	= [];
        List<Vector2> uvs		= [];
        List<int> indices		= [];

        switch (shape)
        {
            case MeshShape.Sphere:
                AddGrid(positions, normals, uvs, indices, Segments, Rings, (u, v) =>
                {
                    Vector3 normal = new(MathF.Sin(v * MathF.PI) * MathF.Cos(u * MathF.Tau), MathF.Cos(v * MathF.PI), MathF.Sin(v * MathF.PI) * MathF.Sin(u * MathF.Tau));
                    return (normal * 0.5f, normal);
                });
                break;
            case MeshShape.Cube:
                foreach (Vector3 axis in (Vector3[])[Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ])
                {
                    AddFace(positions, normals, uvs, indices, axis);
                }
                break;
            case MeshShape.Plane:
                AddFace(positions, normals, uvs, indices, Vector3.UnitY);
                break;
            case MeshShape.Cylinder:
                AddGrid(positions, normals, uvs, indices, Segments, 1, (u, v) =>
                {
                    Vector3 normal = new(MathF.Cos(u * MathF.Tau), 0f, MathF.Sin(u * MathF.Tau));
                    return (normal * 0.5f + new Vector3(0f, 0.5f - v, 0f), normal);
                });
                AddCap(positions, normals, uvs, indices, 0.5f);
                AddCap(positions, normals, uvs, indices, -0.5f);
                break;
            case MeshShape.Torus:
                AddGrid(positions, normals, uvs, indices, Segments, Rings, (u, v) =>
                {
                    Vector3 ring	= new(MathF.Cos(u * MathF.Tau), 0f, MathF.Sin(u * MathF.Tau));
                    Vector3 normal	= ring * MathF.Cos(v * MathF.Tau) - Vector3.UnitY * MathF.Sin(v * MathF.Tau);
                    return (ring * 0.35f + normal * 0.15f, normal);
                });
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(shape), shape, "Unknown mesh shape.");
        }

        Mesh mesh = new()
        {
            Name		= name,
            Positions	= new DataBuffer<float>([.. positions.SelectMany(value => (float[])[value.X, value.Y, value.Z])], 1, 3),
            Normals		= new DataBuffer<float>([.. normals.SelectMany(value => (float[])[value.X, value.Y, value.Z])], 1, 3),
            UVLayers	= new DataBuffer<float>([.. uvs.SelectMany(value => (float[])[value.X, value.Y])], 1, 2),
            FaceIndices	= new DataBuffer<int>([.. indices]),
        };

        mesh.GenerateTangents();
        return mesh;
    }

    private static void AddGrid(List<Vector3> positions, List<Vector3> normals, List<Vector2> uvs, List<int> indices, int columns, int rows, Func<float, float, (Vector3 Position, Vector3 Normal)> point)
    {
        int start = positions.Count;

        for (int row = 0; row <= rows; row++)
        {
            for (int column = 0; column <= columns; column++)
            {
                (Vector3 position, Vector3 normal) = point(column / (float)columns, row / (float)rows);

                positions.Add(position);
                normals.Add(normal);
                uvs.Add(new Vector2(column / (float)columns, row / (float)rows));
            }
        }

        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                int corner = start + row * (columns + 1) + column;
                indices.AddRange([corner, corner + 1, corner + columns + 1, corner + 1, corner + columns + 2, corner + columns + 1]);
            }
        }
    }

    private static void AddFace(List<Vector3> positions, List<Vector3> normals, List<Vector2> uvs, List<int> indices, Vector3 normal)
    {
        Vector3 up		= MathF.Abs(normal.Y) > 0.5f ? Vector3.UnitZ * -MathF.Sign(normal.Y) : Vector3.UnitY;
        Vector3 right	= Vector3.Cross(up, normal);
        int start		= positions.Count;

        foreach (Vector2 corner in (Vector2[])[new(0f, 0f), new(1f, 0f), new(1f, 1f), new(0f, 1f)])
        {
            positions.Add(normal * 0.5f + right * (corner.X - 0.5f) + up * (0.5f - corner.Y));
            normals.Add(normal);
            uvs.Add(corner);
        }

        indices.AddRange([start, start + 2, start + 1, start, start + 3, start + 2]);
    }

    private static void AddCap(List<Vector3> positions, List<Vector3> normals, List<Vector2> uvs, List<int> indices, float height)
    {
        Vector3 normal	= Vector3.UnitY * MathF.Sign(height);
        int center		= positions.Count;

        positions.Add(new Vector3(0f, height, 0f));
        normals.Add(normal);
        uvs.Add(new Vector2(0.5f));

        for (int column = 0; column <= Segments; column++)
        {
            float angle = column / (float)Segments * MathF.Tau;

            positions.Add(new Vector3(MathF.Cos(angle) * 0.5f, height, MathF.Sin(angle) * 0.5f));
            normals.Add(normal);
            uvs.Add(new Vector2(MathF.Cos(angle) * 0.5f + 0.5f, MathF.Sin(angle) * 0.5f + 0.5f));
        }

        for (int column = 0; column < Segments; column++)
        {
            if (height > 0f)
            {
                indices.AddRange([center, center + column + 2, center + column + 1]);
            }
            else
            {
                indices.AddRange([center, center + column + 1, center + column + 2]);
            }
        }
    }
}
