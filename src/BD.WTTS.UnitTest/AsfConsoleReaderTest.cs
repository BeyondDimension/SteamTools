using System.IO.Pipes;
using BD.WTTS.Services.Implementation;

namespace BD.WTTS.UnitTest;

public sealed class AsfConsoleReaderTest
{
    [Test]
    public async Task PreservesTerminatorsAcrossBufferBoundariesAndFlushesAtEof()
    {
        var first = new string('a', 4095);
        var lines = new List<string>();
        using var input = new StringReader(first + "\r\n\n二\r三\n😀");
        await AsfConsoleReader.ReadAsync(input, lines.Add, _ => { }, () => Assert.Fail("Unexpected idle"));
        Assert.That(lines, Is.EqualTo(new[] { first + "\r\n", "\n", "二\r", "三\n", "😀" }));
    }

    [Test]
    public async Task DeliversPromptWhilePipeIsOpenAndResumesAfterInput()
    {
        var pipeName = Guid.NewGuid().ToString();
        using var server = new NamedPipeServerStream(pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.In, PipeOptions.Asynchronous);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await Task.WhenAll(server.WaitForConnectionAsync(deadline.Token), client.ConnectAsync(deadline.Token));
        using var reader = new StreamReader(client);
        var prompt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = new List<string>();
        var promptState = false;
        var reading = AsfConsoleReader.ReadAsync(reader, writes.Add, value => promptState = value, () => prompt.TrySetResult());
        await server.WriteAsync("Input: "u8.ToArray(), deadline.Token);
        await prompt.Task.WaitAsync(deadline.Token);
        Assert.That(promptState, Is.True);
        Assert.That(writes, Is.EqualTo(new[] { "Input: " }));
        await server.WriteAsync("ok\n"u8.ToArray(), deadline.Token);
        server.Dispose();
        await reading.WaitAsync(deadline.Token);
        Assert.That(promptState, Is.False);
        Assert.That(writes, Is.EqualTo(new[] { "Input: ", "ok\n" }));
    }
}
