using System.Numerics;

namespace RedFox.Graphics3D;

/// <summary>
/// Describes a bright area of a skybox that lights the scene like a lamp.
/// </summary>
/// <param name="Direction">The direction towards the light.</param>
/// <param name="Power">The color and strength of the light.</param>
/// <param name="MajorAxis">The direction the light is widest along.</param>
/// <param name="HalfAngles">Half the light's angular size along and across its widest direction.</param>
public readonly record struct EnvironmentLight(Vector3 Direction, Vector3 Power, Vector3 MajorAxis, Vector2 HalfAngles);
