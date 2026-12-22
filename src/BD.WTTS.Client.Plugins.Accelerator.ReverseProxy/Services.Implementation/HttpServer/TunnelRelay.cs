using System.IO.Pipelines;
using System.Net.Sockets;

namespace BD.WTTS.Services.Implementation;

static class TunnelRelay
{
    static readonly TimeSpan drainIdleTimeout = TimeSpan.FromSeconds(30);

    public static async Task CopyAsync(NetworkStream connection, IDuplexPipe transport, CancellationToken cancellationToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var upload = transport.Input.CopyToAsync(connection, lifetime.Token);
        var download = DownloadAsync(connection, transport.Output, upload, lifetime);
        var first = await Task.WhenAny(download, upload);
        try
        {
            if (first == upload && upload.IsCompletedSuccessfully && !download.IsCompleted)
            {
                // 客户端发完请求后仍可能等待响应。将半关闭传给上游，给尾包留出时间。
                connection.Socket.Shutdown(SocketShutdown.Send);
                lifetime.CancelAfter(drainIdleTimeout);
                await download;
            }
        }
        finally
        {
            lifetime.Cancel();
            try
            {
                await Task.WhenAll(download, upload);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && first.IsCompletedSuccessfully)
            {
                // 上游正常关闭，取消仍在等待客户端数据的读取。
            }
        }
    }

    static async Task DownloadAsync(NetworkStream connection, PipeWriter output, Task upload, CancellationTokenSource lifetime)
    {
        var token = lifetime.Token;
        while (true)
        {
            var read = await connection.ReadAsync(output.GetMemory(16 * 1024), token);
            if (read == 0)
                return;
            output.Advance(read);
            // 半关闭之后只限制空闲时间，仍有数据的下载不受总时长限制。
            if (upload.IsCompletedSuccessfully)
                lifetime.CancelAfter(drainIdleTimeout);
            var result = await output.FlushAsync(token);
            if (result.IsCanceled || result.IsCompleted)
                return;
        }
    }
}
