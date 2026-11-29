using RedFox.Graphics3D.Skeletal;

namespace RedFox.Graphics3D;

/// <summary>
/// Resamples animations to a new frame rate.
/// </summary>
public static class AnimationResampler
{
    /// <summary>
    /// Resamples the skeletal animation in place so it plays at the given frame rate with keys on whole frames.
    /// </summary>
    /// <param name="animation">The animation to resample.</param>
    /// <param name="framerate">The new frame rate.</param>
    /// <exception cref="InvalidOperationException">Thrown when the animation has no frame rate.</exception>
    public static void Resample(SkeletonAnimation animation, float framerate)
    {
        float scale = GetScale(animation, framerate);

        foreach (SkeletonAnimationTrack track in animation.Tracks)
        {
            track.TranslationCurve	= ResampleVector3(track.TranslationCurve, scale);
            track.RotationCurve		= ResampleQuaternion(track.RotationCurve, scale);
            track.ScaleCurve		= ResampleVector3(track.ScaleCurve, scale);

            foreach (AnimationCurve curve in track.CustomCurves?.Values ?? Enumerable.Empty<AnimationCurve>())
            {
                for (int i = 0; i < curve.KeyFrameCount; i++)
                {
                    curve.Keys!.Set(i, 0, 0, curve.GetKeyTime(i) * scale);
                }
            }
        }

        ResampleActions(animation, scale, framerate);
    }

    /// <summary>
    /// Resamples the morph animation in place so it plays at the given frame rate with keys on whole frames.
    /// </summary>
    /// <param name="animation">The animation to resample.</param>
    /// <param name="framerate">The new frame rate.</param>
    /// <exception cref="InvalidOperationException">Thrown when the animation has no frame rate.</exception>
    public static void Resample(MorphAnimation animation, float framerate)
    {
        float scale = GetScale(animation, framerate);

        foreach (MorphAnimationTrack track in animation.Tracks)
        {
            track.WeightCurve = ResampleScalar(track.WeightCurve, scale);
        }

        ResampleActions(animation, scale, framerate);
    }

    private static float GetScale(Animation animation, float framerate)
    {
        ArgumentNullException.ThrowIfNull(animation);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(framerate);

        if (animation.Framerate <= 0)
        {
            throw new InvalidOperationException($"Animation '{animation.Name}' has no frame rate, so it cannot be resampled.");
        }

        return framerate / animation.Framerate;
    }

    private static void ResampleActions(Animation animation, float scale, float framerate)
    {
        foreach (AnimationAction action in animation.Actions ?? [])
        {
            for (int i = 0; i < action.KeyFrames.Count; i++)
            {
                AnimationKeyFrame<float, object?> keyFrame = action.KeyFrames[i];

                keyFrame.Frame		= MathF.Round(keyFrame.Frame * scale);
                action.KeyFrames[i]	= keyFrame;
            }
        }

        animation.Framerate = framerate;
    }

    private static AnimationCurve? ResampleScalar(AnimationCurve? curve, float scale)
    {
        if (curve is not { KeyFrameCount: > 0 })
        {
            return curve;
        }

        AnimationCurve resampled = new(curve.TransformSpace, curve.TransformType);

        resampled.BlendWeight = curve.BlendWeight;

        for (int frame = (int)MathF.Floor(curve.StartTime * scale); frame <= (int)MathF.Ceiling(curve.EndTime * scale); frame++)
        {
            resampled.Add(frame, curve.SampleScalar(frame / scale));
        }

        return resampled;
    }

    private static AnimationCurve? ResampleVector3(AnimationCurve? curve, float scale)
    {
        if (curve is not { KeyFrameCount: > 0 })
        {
            return curve;
        }

        AnimationCurve resampled = AnimationCurve.CreateVector3(curve.TransformSpace, curve.TransformType);

        resampled.BlendWeight = curve.BlendWeight;

        for (int frame = (int)MathF.Floor(curve.StartTime * scale); frame <= (int)MathF.Ceiling(curve.EndTime * scale); frame++)
        {
            resampled.Add(frame, curve.SampleVector3(frame / scale));
        }

        return resampled;
    }

    private static AnimationCurve? ResampleQuaternion(AnimationCurve? curve, float scale)
    {
        if (curve is not { KeyFrameCount: > 0 })
        {
            return curve;
        }

        AnimationCurve resampled = AnimationCurve.CreateQuaternion(curve.TransformSpace, curve.TransformType);

        resampled.BlendWeight = curve.BlendWeight;

        for (int frame = (int)MathF.Floor(curve.StartTime * scale); frame <= (int)MathF.Ceiling(curve.EndTime * scale); frame++)
        {
            resampled.Add(frame, curve.SampleQuaternion(frame / scale));
        }

        return resampled;
    }
}
