using RedFox.Graphics3D.IO;

namespace RedFox.Graphics3D.Formats.MayaAscii;

/// <summary>
/// Provides write-only translation for Maya ASCII (.ma) scene files.
/// </summary>
public sealed class MayaAsciiTranslator : SceneTranslator
{
    /// <summary>
    /// Gets the write options that control how the scene is exported to the Maya ASCII format.
    /// </summary>
    public MayaAsciiWriteOptions WriteOptions { get; set; } = new();

    /// <summary>
    /// The <see cref="SceneTranslatorOptions"/> key that overrides <see cref="MayaAsciiWriteOptions.LinearUnit"/>.
    /// </summary>
    public const string LinearUnitOption = "MayaAscii.LinearUnit";

    /// <summary>
    /// The <see cref="SceneTranslatorOptions"/> key that overrides <see cref="MayaAsciiWriteOptions.AngularUnit"/>.
    /// </summary>
    public const string AngularUnitOption = "MayaAscii.AngularUnit";

    /// <summary>
    /// The <see cref="SceneTranslatorOptions"/> key that overrides <see cref="MayaAsciiWriteOptions.TimeUnit"/>.
    /// </summary>
    public const string TimeUnitOption = "MayaAscii.TimeUnit";

    /// <summary>
    /// The <see cref="SceneTranslatorOptions"/> key that overrides <see cref="MayaAsciiWriteOptions.UpAxis"/>.
    /// </summary>
    public const string UpAxisOption = "MayaAscii.UpAxis";

    /// <inheritdoc/>
    public override string Name => "MayaASCII";

    /// <inheritdoc/>
    public override bool CanRead => false;

    /// <inheritdoc/>
    public override bool CanWrite => true;

    /// <inheritdoc/>
    public override IReadOnlyList<string> Extensions => [".ma"];

    /// <summary>
    /// Throws <see cref="NotSupportedException"/> because this translator does not support reading Maya ASCII files.
    /// </summary>
    /// <param name="scene">Unused.</param>
    /// <param name="stream">Unused.</param>
    /// <param name="context">Unused.</param>
    /// <param name="token">Unused.</param>
    /// <exception cref="NotSupportedException">Always thrown. This translator is write-only.</exception>
    public override void Read(Scene scene, Stream stream, SceneTranslationContext context, CancellationToken? token) => throw new NotSupportedException("MayaAsciiTranslator does not support reading Maya ASCII files.");

    /// <summary>
    /// Writes the specified scene to the output stream as a Maya ASCII (.ma) file.
    /// </summary>
    /// <param name="scene">The scene to export. Must not be <see langword="null"/>.</param>
    /// <param name="stream">The output stream to write the Maya ASCII data to. Must be writable.</param>
    /// <param name="context">The translation context. The <see cref="SceneTranslatorOptions.WriteRawVertices"/> setting is forwarded to the writer.</param>
    /// <param name="token">An optional cancellation token. Currently unused but reserved for future support.</param>
    public override void Write(Scene scene, Stream stream, SceneTranslationContext context, CancellationToken? token)
    {
        token?.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(stream);

        MayaAsciiWriteOptions writeOptions = new()
        {
            LinearUnit = context.Options.TryGet(LinearUnitOption, out string? linearUnit) && Enum.TryParse(linearUnit, true, out MayaLinearUnit parsedLinearUnit) ? parsedLinearUnit : WriteOptions.LinearUnit,
            AngularUnit = context.Options.TryGet(AngularUnitOption, out string? angularUnit) && Enum.TryParse(angularUnit, true, out MayaAngularUnit parsedAngularUnit) ? parsedAngularUnit : WriteOptions.AngularUnit,
            TimeUnit = context.Options.TryGet(TimeUnitOption, out string? timeUnit) && Enum.TryParse(timeUnit, true, out MayaTimeUnit parsedTimeUnit) ? parsedTimeUnit : WriteOptions.TimeUnit,
            UpAxis = context.Options.TryGet(UpAxisOption, out string? upAxis) && Enum.TryParse(upAxis, true, out MayaUpAxis parsedUpAxis) ? parsedUpAxis : WriteOptions.UpAxis,
            WriteAnimations = WriteOptions.WriteAnimations,
            WriteMaterials = WriteOptions.WriteMaterials,
            WriteNormals = WriteOptions.WriteNormals,
            WriteVertexColors = WriteOptions.WriteVertexColors,
            WriteRawVertices = context.Options.WriteRawVertices,
        };

        MayaAsciiWriter writer = new(stream, writeOptions);
        writer.Write(context.GetSelection(scene), context.Name, context.TargetDirectoryPath, token ?? CancellationToken.None);
    }
}
