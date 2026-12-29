using System.Diagnostics;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class MountProcessTests
{
    [Theory]
    [InlineData("/Mount-Image", true)]
    [InlineData("/Remount-Image", true)]
    [InlineData("/Unmount-Image", false)]
    [InlineData("/Get-MountedImageInfo", false)]
    [InlineData("/Cleanup-Mountpoints", false)]
    [InlineData("/Get-ProvisionedAppxPackages", false)]
    public void OnlyMountAndRemountMayKeepTheServer(string command, bool expected)
    {
        Assert.Equal(expected, MediaEngine.NeedsMountServer([command, @"/MountDir:C:\Jobs\mount"]));
        Assert.False(MediaEngine.NeedsMountServer(["/Get-MountedImageInfo", command]));
    }

    // Dois processos comuns simulam o DISM e o servidor da montagem, sem tocar em WIMs.
    // Apenas o auxiliar escreve o PID. O pai só pode sair depois que o leitor recebeu
    // a linha pelo stdout herdado e abriu o handle do auxiliar, evitando corridas de PID.
    internal sealed class Probe : IDisposable
    {
        private readonly string name = "WinForge-Test-" + Guid.NewGuid().ToString("N");
        private readonly EventWaitHandle ready;
        private Process? worker;

        public Probe() => ready = new EventWaitHandle(false, EventResetMode.ManualReset, name);

        public Process Worker => worker ?? throw new InvalidOperationException("O auxiliar não escreveu no canal herdado.");

        public Task<ProcessResult> RunAsync(MountProcessLifetime lifetime, string finish,
            CancellationToken token = default, Action? onReady = null)
        {
            string script = $$"""
                $ErrorActionPreference = 'Stop'
                $gate = [Threading.EventWaitHandle]::OpenExisting('{{name}}')
                $start = [Diagnostics.ProcessStartInfo]::new()
                $start.FileName = "$PSHOME\powershell.exe"
                $start.UseShellExecute = $false
                $start.CreateNoWindow = $true
                $start.RedirectStandardInput = $true
                $start.Arguments = '-NoLogo -NoProfile -NonInteractive -Command "[Console]::Out.WriteLine($PID); [Console]::Out.Flush(); Start-Sleep -Seconds 60"'
                $worker = [Diagnostics.Process]::Start($start)
                if (-not $gate.WaitOne(15000)) { throw 'O leitor não confirmou o PID do auxiliar.' }
                {{finish}}
                """;
            string shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            return ProcessRunner.RunAsync(shell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", script],
                token, TimeSpan.FromSeconds(30), (line, error) =>
                {
                    if (error || !int.TryParse(line, out int pid)) return;
                    worker = Process.GetProcessById(pid);
                    _ = worker.SafeHandle;
                    ready.Set();
                    onReady?.Invoke();
                }, captureOutput: false, mountLifetime: lifetime);
        }

        public void Dispose()
        {
            worker?.Dispose();
            ready.Dispose();
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3010)]
    public async Task SuccessfulMountRetainsLiveWorkerUntilScopeEndsDespiteInheritedOutput(int status)
    {
        using var probe = new Probe();
        var lifetime = new MountProcessLifetime();
        await using (lifetime)
        {
            var result = await probe.RunAsync(lifetime, $"exit {status}");
            Assert.Equal(status, result.ExitCode);
            Assert.Equal(1, lifetime.Count);
            Assert.False(probe.Worker.HasExited);
        }
        Assert.True(probe.Worker.HasExited);
        Assert.Equal(0, lifetime.Count);
    }

    [Fact]
    public async Task FailedMountStopsWorkerBeforeReturningErrorCode()
    {
        using var probe = new Probe();
        await using var lifetime = new MountProcessLifetime();
        var result = await probe.RunAsync(lifetime, "exit 87");
        Assert.Equal(87, result.ExitCode);
        Assert.Equal(0, lifetime.Count);
        Assert.True(probe.Worker.HasExited);
    }

    [Fact]
    public async Task CancelledMountStopsWorkerBeforeReturningCancellation()
    {
        using var probe = new Probe();
        await using var lifetime = new MountProcessLifetime();
        using var source = new CancellationTokenSource();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            probe.RunAsync(lifetime, "Start-Sleep -Seconds 60", source.Token, source.Cancel));
        Assert.Equal(source.Token, error.CancellationToken);
        Assert.Equal(0, lifetime.Count);
        Assert.True(probe.Worker.HasExited);
    }

    [Fact]
    public async Task ReaderFailureStopsWorkerImmediatelyEvenForAMountCommand()
    {
        using var probe = new Probe();
        await using var lifetime = new MountProcessLifetime();
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            probe.RunAsync(lifetime, "Start-Sleep -Seconds 60", onReady: () => throw new InvalidDataException("Leitura interrompida.")));
        Assert.Equal(0, lifetime.Count);
        Assert.True(probe.Worker.HasExited);
    }
}
