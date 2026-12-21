using WinForge.Core;

namespace WinForge.Tests;

public sealed class MountProgressTests
{
    private sealed class Messages : List<MediaProgress>, IProgress<MediaProgress>
    {
        public void Report(MediaProgress value) => Add(value);
    }

    // Os disparos são explícitos para também simular um callback já enfileirado no descarte.
    private sealed class Clock : TimeProvider, ITimer
    {
        private TimerCallback? tick;
        private object? state;
        private long seconds;
        public bool Stopped { get; private set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => seconds;

        public override ITimer CreateTimer(TimerCallback callback, object? value, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(TimeSpan.FromSeconds(15), dueTime);
            Assert.True(period > TimeSpan.Zero);
            tick = callback;
            state = value;
            return this;
        }

        public void At(long elapsed)
        {
            seconds = elapsed;
            tick?.Invoke(state);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
        public void Dispose() => Stopped = true;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    [Theory]
    [InlineData("/Mount-Image")]
    [InlineData("/Unmount-Image")]
    public void SilentDismKeepsTheLastActualProgressAndRestartsTheIntervalAfterOutput(string command)
    {
        var messages = new Messages();
        var clock = new Clock();
        using var watch = new MediaEngine(messages).WatchMount(["/English", command, "/Index:4"], "Etapa", default, clock);
        Assert.NotNull(watch);
        clock.At(10);
        watch.Output("94.0%", 94);
        clock.At(24);
        Assert.Single(messages);
        clock.At(25);
        Assert.Equal("Etapa", messages[^1].Stage);
        Assert.Contains("Aguardando o DISM", messages[^1].Message);
        Assert.Contains("25 s", messages[^1].Message);
        Assert.Equal(94d, messages[^1].Percent);
        var firstNotice = messages[^1];
        clock.At(39);
        Assert.Same(firstNotice, messages[^1]);
        clock.At(40);
        Assert.Contains("40 s", messages[^1].Message);
        watch.Output("96.5%", 96.5);
        clock.At(54);
        watch.Output("Mensagem do DISM", null);
        clock.At(55);
        Assert.Equal("Mensagem do DISM", messages[^1].Message);
        clock.At(69);
        Assert.Equal(96.5, messages[^1].Percent);
    }

    [Fact]
    public void NoPercentageIsInventedAndCancellationStopsQueuedCallbacksBeforeProcessCleanup()
    {
        var messages = new Messages();
        var clock = new Clock();
        using var source = new CancellationTokenSource();
        using var watch = new MediaEngine(messages).WatchMount(["/English", "/Mount-Image"], "Montar", source.Token, clock);
        clock.At(15);
        Assert.Null(Assert.Single(messages).Percent);
        source.Cancel();
        Assert.True(clock.Stopped);
        clock.At(30);
        Assert.Single(messages);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EndOfScopeStopsPendingCallbacksEvenOnFailure(bool fail)
    {
        var messages = new Messages();
        var clock = new Clock();
        void Run()
        {
            using var watch = new MediaEngine(messages).WatchMount(["/English", "/Unmount-Image"], "Desmontar", default, clock);
            if (fail) throw new IOException("Falha simulada.");
        }
        if (fail) Assert.Throws<IOException>(Run);
        else Run();
        Assert.True(clock.Stopped);
        clock.At(90);
        Assert.Empty(messages);
    }

    [Fact]
    public void InventoryExportAndProcessesWithoutObserversDoNotStartTimers()
    {
        var engine = new MediaEngine(new Messages());
        Assert.Null(engine.WatchMount(["/English", "/Get-ProvisionedAppxPackages"], "Apps", default));
        Assert.Null(engine.WatchMount(["/English", "/Export-Image"], "Exportar", default));
        Assert.Null(new MediaEngine().WatchMount(["/English", "/Mount-Image"], "Montar", default));
    }
}
