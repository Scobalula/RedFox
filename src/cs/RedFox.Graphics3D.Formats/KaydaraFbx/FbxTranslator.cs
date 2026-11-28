using RedFox.Graphics3D.IO;

namespace RedFox.Graphics3D.Formats.KaydaraFbx;

/// <summary>
/// Provides read and write translation for Kaydara FBX documents, including ASCII and binary variants.
/// </summary>
public sealed class FbxTranslator : SceneTranslator
{
    /// <summary>
    /// The <see cref="SceneTranslatorOptions"/> key that writes ASCII instead of <see cref="FbxWriteOptions.Format"/> when set to <see langword="true"/>.
    /// </summary>
    public const string WriteAsciiOption = "KaydaraFbx.WriteAscii";

    /// <inheritdoc/>
    public override string Name => "KaydaraFBX";

    /// <inheritdoc/>
    public override bool CanRead => true;

    /// <inheritdoc/>
    public override bool CanWrite => true;

    /// <inheritdoc/>
    public override IReadOnlyList<string> Extensions => [".fbx"];

    /// <inheritdoc/>
    public override ReadOnlySpan<byte> MagicValue => FbxBinarySerializer.Header[..21];

    /// <summary>
    /// Gets or sets the options used when writing FBX files.
    /// </summary>
    public FbxWriteOptions WriteOptions { get; set; } = new();

    /// <inheritdoc/>
    public override bool IsValid(string filePath, string extension, SceneTranslationContext context, ReadOnlySpan<byte> startOfFile)
    {
        return IsValid(filePath, extension, context);
    }

    /// <inheritdoc/>
    public override void Read(Scene scene, Stream stream, SceneTranslationContext context, CancellationToken? token)
    {
        FbxSceneImporter.Import(FbxDocumentIO.Read(stream), scene, context.SourceDirectoryPath);
    }

    /// <inheritdoc/>
    public override void Write(Scene scene, Stream stream, SceneTranslationContext context, CancellationToken? token)
    {
        FbxDocument document = FbxSceneExporter.Export(context.GetSelection(scene), WriteOptions, context.TargetDirectoryPath);
        FbxDocumentIO.Write(stream, document, context.Options.Get<bool>(WriteAsciiOption));
    }
}
