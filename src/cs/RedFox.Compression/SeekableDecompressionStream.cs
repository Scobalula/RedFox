namespace RedFox.Compression;

/// <summary>
/// Provides seekable, read-only access to a decompression stream, decompressing only as far as the data that has been read.
/// </summary>
public sealed class SeekableDecompressionStream : Stream
{
    private readonly Stream _source;
    private readonly int _length;
    private byte[] _buffer;
    private int _decompressed;
    private long _position;
    private bool _disposed;

    /// <inheritdoc/>
    public override bool CanRead => !_disposed;

    /// <inheritdoc/>
    public override bool CanSeek => !_disposed;

    /// <inheritdoc/>
    public override bool CanWrite => false;

    /// <inheritdoc/>
    public override long Length => _length;

    /// <inheritdoc/>
    public override long Position { get => _position; set => Seek(value, SeekOrigin.Begin); }

    /// <summary>
    /// Initializes a new instance of the <see cref="SeekableDecompressionStream"/> class.
    /// </summary>
    /// <param name="source">The decompression stream to read from, which is disposed with this stream.</param>
    /// <param name="length">The decompressed length of the data.</param>
    public SeekableDecompressionStream(Stream source, int length)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        _source	= source;
        _length	= length;
        _buffer	= new byte[Math.Min(length, 4096)];
    }

    /// <inheritdoc/>
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <inheritdoc/>
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        int count	= (int)Math.Min(buffer.Length, Math.Max(0, _length - _position));
        int end		= (int)_position + count;

        if (count == 0)
        {
            return 0;
        }

        if (end > _decompressed)
        {
            if (end > _buffer.Length)
            {
                Array.Resize(ref _buffer, (int)Math.Min(_length, Math.Max(end, (long)_buffer.Length * 2)));
            }

            _source.ReadExactly(_buffer.AsSpan(_decompressed, end - _decompressed));
            _decompressed = end;
        }

        _buffer.AsSpan((int)_position, count).CopyTo(buffer);
        _position += count;

        return count;
    }

    /// <inheritdoc/>
    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        long position = origin switch
        {
            SeekOrigin.Begin	=> offset,
            SeekOrigin.Current	=> checked(_position + offset),
            SeekOrigin.End		=> checked(_length + offset),
            _					=> throw new ArgumentOutOfRangeException(nameof(origin))
        };

        if (position < 0)
        {
            throw new IOException("Seek is before the start of the stream.");
        }

        return _position = position;
    }

    /// <inheritdoc/>
    public override void Flush() => ObjectDisposedException.ThrowIf(_disposed, this);

    /// <inheritdoc/>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (!_disposed && disposing)
        {
            _source.Dispose();
        }

        _disposed = true;
        base.Dispose(disposing);
    }
}
