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
    [InlineData("/Remount-Image")]
    [InlineData("/Export-Image")]
    [InlineData("/Add-Package")]
    [InlineData("/Add-Driver")]
    [InlineData("/Disable-Feature")]
    [InlineData("/Cleanup-Mountpoints")]
    public void DismMeasuresTimeSinceTheLastPercentageChange(string command)
    {
        var messages = new Messages();
        var clock = new Clock();
        using var watch = new MediaEngine(messages).WatchDism(["/English", command], "Etapa", default, clock);
        Assert.NotNull(watch);
        clock.At(10);
        watch.Output("94.0%");
        clock.At(24);
        Assert.Single(messages);
        clock.At(25);
        Assert.Equal("Etapa", messages[^1].Stage);
        Assert.Contains("Aguardando o DISM", messages[^1].Message);
        Assert.Contains("25 s nesta etapa", messages[^1].Message);
        Assert.Contains("94% sem alteração há 15 s", messages[^1].Message);
        Assert.Equal(94d, messages[^1].Percent);
        var firstNotice = messages[^1];
        clock.At(39);
        Assert.Same(firstNotice, messages[^1]);
        clock.At(40);
        Assert.Contains("40 s nesta etapa", messages[^1].Message);
        Assert.Contains("há 30 s", messages[^1].Message);
        clock.At(45);
        watch.Output("96.5%");
        clock.At(59);
        watch.Output("Mensagem do DISM");
        clock.At(60);
        Assert.Contains("Mensagem do DISM", messages[^1].Message);
        Assert.Contains("há 15 s", messages[^1].Message);
        Assert.Equal(96.5, messages[^1].Percent);
    }

    [Fact]
    public void RepeatedProgressDoesNotHideTheLastUsefulLineOrFloodTheLog()
    {
        var messages = new Messages();
        var clock = new Clock();
        using var watch = new MediaEngine(messages).WatchDism(["/English", "/Unmount-Image", "/Commit"],
            "Salvar imagem", default, clock);
        Assert.NotNull(watch);
        watch.Output("Saving image");
        watch.Output("[==== 94.0% ]");
        clock.At(14);
        watch.Output("  Committing changes  ");
        for (int i = 0; i < 10_000; i++)
        {
            watch.Output("[=====94,0% ]");
            watch.Output("Committing changes");
        }
        watch.Output("   ");
        clock.At(15);
        Assert.Equal(4, messages.Count);
        Assert.Contains("Committing changes", messages[^1].Message);
        Assert.Contains("94% sem alteração há 15 s", messages[^1].Message);
        clock.At(127);
        Assert.Contains("há 127 s", messages[^1].Message);
        Assert.Equal(94d, messages[^1].Percent);
    }

    [Theory]
    [InlineData("/Get-ProvisionedAppxPackages")]
    [InlineData("/get-features")]
    [InlineData("/Get-MountedImageInfo")]
    [InlineData("/Get-ImageInfo")]
    public void ListingsExposeOnlyStandaloneProgressBars(string command)
    {
        var messages = new Messages();
        var clock = new Clock();
        using var watch = new MediaEngine(messages).WatchDism(["/English", "/Image:X", command], "Listar", default, clock);
        Assert.NotNull(watch);
        for (int i = 0; i < 10_000; i++) watch.Output("PackageName : Privado");
        watch.Output("Name : Privado 99%");
        watch.Output("[===50%] Privado");
        clock.At(15);
        Assert.Null(Assert.Single(messages).Percent);
        Assert.Contains("sem percentual informado", messages[^1].Message);
        watch.Output("   [=== 64,5% ]   ");
        watch.Output(@"Mount Dir : C:\Privado\94%");
        clock.At(30);
        Assert.Equal(3, messages.Count);
        Assert.Equal(64.5, messages[^1].Percent);
        Assert.All(messages, item => Assert.DoesNotContain("Privado", item.Message));
    }

    [Fact]
    public void HeartbeatKeepsAShortUtf16SafeExcerptWithoutInventingProgress()
    {
        var messages = new Messages();
        var clock = new Clock();
        using var watch = new MediaEngine(messages).WatchDism(["/English", "/Export-Image"], "Exportar", default, clock);
        Assert.NotNull(watch);
        watch.Output(new string('x', 239) + "\U0001F4BE" + new string('z', 5000));
        clock.At(15);
        Assert.Null(messages[^1].Percent);
        Assert.EndsWith(new string('x', 239) + "…", messages[^1].Message);
    }

    [Fact]
    public void NoPercentageIsInventedAndCancellationStopsQueuedCallbacksBeforeProcessCleanup()
    {
        var messages = new Messages();
        var clock = new Clock();
        using var source = new CancellationTokenSource();
        using var watch = new MediaEngine(messages).WatchDism(["/English", "/Mount-Image"], "Montar", source.Token, clock);
        Assert.NotNull(watch);
        clock.At(15);
        Assert.Null(Assert.Single(messages).Percent);
        source.Cancel();
        Assert.True(clock.Stopped);
        watch.Output("95%");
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
            using var watch = new MediaEngine(messages).WatchDism(["/English", "/Unmount-Image"], "Desmontar", default, clock);
            if (fail) throw new IOException("Falha simulada.");
        }
        if (fail) Assert.Throws<IOException>(Run);
        else Run();
        Assert.True(clock.Stopped);
        clock.At(90);
        Assert.Empty(messages);
    }

    [Fact]
    public void ProcessesWithoutObserversDoNotStartTimers() =>
        Assert.Null(new MediaEngine().WatchDism(["/English", "/Mount-Image"], "Montar", default));
}
