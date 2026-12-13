using System.Net;
using System.Net.Sockets;
using BD.WTTS.Services.Implementation;

namespace BD.WTTS.UnitTest;

public sealed class NetworkTestTransferTest
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task OpeningUrlWaitsForBodyAndHonorsTheClientTimeout(bool timeout)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new BodyHandler(new StreamingContent(started, finish)))
        {
            Timeout = TimeSpan.FromSeconds(timeout ? 1 : 10),
            MaxResponseContentBufferSize = 1,
        };
        var request = new NetworkTestService().TestOpenUrlAsync("http://test.invalid/", () => client);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(request.IsCompleted, Is.False);
        if (!timeout)
            finish.SetResult();
        var result = await request.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(result.Success, Is.EqualTo(!timeout));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task DownloadReadsUntilEofAndRejectsTruncatedContent(bool truncated)
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var result = new NetworkTestService().TestDownloadSpeedAsync($"http://{server.LocalEndpoint}/", deadline.Token);
        using (var client = await server.AcceptTcpClientAsync(deadline.Token))
        using (var stream = client.GetStream())
        {
            using var reader = new StreamReader(stream, leaveOpen: true);
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync(deadline.Token))) { }
            var length = truncated ? "Content-Length: 1024\r\n" : string.Empty;
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\n{length}Connection: close\r\n\r\ndata"), deadline.Token);
        }
        var sample = await result.WaitAsync(deadline.Token);
        Assert.That(sample.Success, Is.EqualTo(!truncated));
        if (!truncated)
            Assert.That(sample.Rate, Is.Positive);
    }

    sealed class BodyHandler(HttpContent content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    }

    sealed class StreamingContent(TaskCompletionSource started, TaskCompletionSource finish) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken token)
        {
            await stream.WriteAsync("body"u8.ToArray(), token);
            started.TrySetResult();
            await finish.Task.WaitAsync(token);
        }

        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }
}
