using Microsoft.Extensions.DependencyInjection;
using WinForge.UI;

namespace WinForge.Tests;

public sealed class ShutdownTests
{
    // O contexto de uma janela encerrada não despacha mais continuações.
    // Liberar eventuais tarefas enfileiradas no finally evita travar o testhost se houver regressão.
    private sealed class PausedContext : SynchronizationContext
    {
        private readonly TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Posts;

        public override void Post(SendOrPostCallback callback, object? state)
        {
            Interlocked.Increment(ref Posts);
            _ = resume.Task.ContinueWith(_ => callback(state), TaskScheduler.Default);
        }

        internal void Resume() => resume.TrySetResult();
    }

    internal static async Task WithoutDispatcher(Action close)
    {
        var dispatcher = new PausedContext();
        var work = Task.Run(() =>
        {
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(dispatcher);
            try { close(); }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
        });
        try
        {
            await work.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, dispatcher.Posts);
        }
        finally { dispatcher.Resume(); }
    }

    private sealed class LastWriter(ConsoleModel log) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            log.Report(new("Encerramento", "Última linha antes da descarga do log"));
        }
    }

    [Fact]
    public async Task ContainerDisposalDrainsAndReleasesTheLogWithoutDispatcher()
    {
        var folder = Directory.CreateTempSubdirectory("WinForge-Exit-");
        try
        {
            var services = new ServiceCollection()
                .AddSingleton(_ => ConsoleModel.StartSession(folder.FullName))
                .AddSingleton(logs => new LastWriter(logs.GetRequiredService<ConsoleModel>()))
                .BuildServiceProvider();
            var log = services.GetRequiredService<ConsoleModel>();
            _ = services.GetRequiredService<LastWriter>();
            await WithoutDispatcher(() => App.DisposeOnExit(services));
            Assert.Null(log.FileError);
            using var stream = File.Open(Assert.IsType<string>(log.LogFile), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            using var reader = new StreamReader(stream);
            Assert.Contains("Última linha antes da descarga do log", await reader.ReadToEndAsync());
        }
        finally { folder.Delete(recursive: true); }
    }
}
