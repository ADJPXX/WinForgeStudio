using System.Text;
using System.Threading.Channels;

namespace WinForge.UI;

// Um arquivo exclusivo por execução. A gravação nunca bloqueia a leitura dos pipes do DISM.
internal sealed class SessionLog : IAsyncDisposable
{
    internal static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinForge", "Logs");
    private readonly Channel<string> channel;
    private readonly Task pump;
    internal string FileName { get; }
    private volatile string? error;
    internal string? Error => error;
    private long omitted;

    internal SessionLog(string folder)
    {
        channel = Channel.CreateBounded<string>(new BoundedChannelOptions(2048)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest
        }, _ => Interlocked.Increment(ref omitted));
        Directory.CreateDirectory(folder);
        FileName = Path.Combine(folder, $"WinForge-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log");
        var stream = new FileStream(FileName, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        pump = Task.Run(() => WriteAsync(stream));
        Write($"WinForge Studio • {DateTimeOffset.Now:O} • {Environment.OSVersion} • .NET {Environment.Version}");
    }

    internal void Write(string text)
    {
        if (error == null) channel.Writer.TryWrite(text);
    }

    private async Task WriteAsync(FileStream stream)
    {
        try
        {
            using (stream)
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                while (await channel.Reader.WaitToReadAsync().ConfigureAwait(false))
                {
                    long count = Interlocked.Exchange(ref omitted, 0);
                    if (count != 0) writer.WriteLine($"Fila cheia. {count} linhas anteriores omitidas.");
                    for (int i = 0; i < 128 && channel.Reader.TryRead(out var line); i++) writer.WriteLine(line);
                    writer.Flush();
                }
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            channel.Writer.TryComplete();
        }
    }

    public ValueTask DisposeAsync()
    {
        channel.Writer.TryComplete();
        return new ValueTask(pump);
    }
}
