using System.Buffers;

namespace BD.WTTS.Services.Implementation;

/// <summary>仅缓冲可注入的 HTML。未知长度的响应越过上限后，立即转为透传。</summary>
sealed class ScriptResponseBuffer(Stream destination) : DelegatingStream(destination)
{
    const int maxBody = 4 * 1024 * 1024;
    const int maxDecoded = 8 * 1024 * 1024;

    public MemoryStream? Buffered { get; private set; } = new();

    public static bool CanBuffer(int status, string? contentType, string encoding, long? length)
    {
        if (status != 200 || length is 0 or > maxBody || string.IsNullOrEmpty(contentType))
            return false;
        var separator = contentType.IndexOf(';');
        return contentType.AsSpan(0, separator < 0 ? contentType.Length : separator).Trim()
            .Equals("text/html", StringComparison.OrdinalIgnoreCase)
            && encoding is "" or "identity" or "br" or "gzip" or "deflate";
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
    {
        if (Buffered is { } body)
        {
            if (body.Length + source.Length <= maxBody)
            {
                await body.WriteAsync(source, cancellationToken);
                return;
            }

            Buffered = null;
            using (body)
            {
                body.Position = 0;
                await body.CopyToAsync(Inner, cancellationToken);
            }
        }
        await Inner.WriteAsync(source, cancellationToken);
    }

    public override Task FlushAsync(CancellationToken cancellationToken)
        => Buffered == null ? Inner.FlushAsync(cancellationToken) : Task.CompletedTask;

    // YARP 使用异步写入。禁止同步写入绕过缓冲区、打乱已接收的字节顺序。
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Write(ReadOnlySpan<byte> source) => throw new NotSupportedException();
    public override void Flush() => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            Buffered?.Dispose();
        base.Dispose(disposing);
    }

    public static async Task<ReadOnlyMemory<byte>?> ReadDecodedAsync(Stream source, CancellationToken cancellationToken)
    {
        using var decoded = new MemoryStream();
        var chunk = ArrayPool<byte>.Shared.Rent(32768);
        try
        {
            while (true)
            {
                var read = await source.ReadAsync(chunk.AsMemory(), cancellationToken);
                if (read == 0)
                    return decoded.GetBuffer().AsMemory(0, (int)decoded.Length);
                if (decoded.Length + read > maxDecoded)
                    return null;
                decoded.Write(chunk, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }
}
