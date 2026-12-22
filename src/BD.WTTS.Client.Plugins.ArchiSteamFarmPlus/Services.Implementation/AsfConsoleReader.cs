namespace BD.WTTS.Services.Implementation;

internal static class AsfConsoleReader
{
    public static async Task ReadAsync(TextReader reader, Action<string> write, Action<bool> setPrompt, Action onIdle)
    {
        var buffer = new char[4096];
        var line = new StringBuilder();
        try
        {
            while (true)
            {
                var read = reader.ReadAsync(buffer.AsMemory());
                int count;
                if (read.IsCompletedSuccessfully)
                    count = read.Result;
                else
                {
                    var pending = read.AsTask();
                    try
                    {
                        count = await pending.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                    }
                    catch (TimeoutException) when (!pending.IsFaulted)
                    {
                        // ASF writes interactive prompts without a newline and waits on stdin.
                        if (line.Length > 0 && line[^1] != '\r')
                        {
                            setPrompt(true);
                            FlushLine();
                        }
                        onIdle();
                        count = await pending.ConfigureAwait(false);
                    }
                }

                setPrompt(false);
                if (count == 0)
                    break;

                var start = 0;
                while (start < count)
                {
                    if (line.Length > 0 && line[^1] == '\r' && buffer[start] != '\n')
                        FlushLine();
                    var offset = buffer.AsSpan(start, count - start).IndexOfAny('\r', '\n');
                    if (offset < 0)
                    {
                        line.Append(buffer, start, count - start);
                        break;
                    }
                    var end = start + offset;
                    if (buffer[end] == '\r' && end + 1 < count && buffer[end + 1] == '\n')
                        end++;
                    line.Append(buffer, start, end - start + 1);
                    // Hold a trailing CR until the next read determines whether it belongs to a CRLF.
                    if (buffer[end] == '\n' || end + 1 < count)
                        FlushLine();
                    start = end + 1;
                }
            }
            if (line.Length > 0)
                FlushLine();
        }
        finally
        {
            setPrompt(false);
        }

        void FlushLine()
        {
            write(line.ToString());
            line.Clear();
        }
    }
}
