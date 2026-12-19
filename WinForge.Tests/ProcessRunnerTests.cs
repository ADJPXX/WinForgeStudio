using System.Diagnostics;
using System.IO.Pipes;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class ProcessRunnerTests
{
    private static string Shell => Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
    private static string[] Script(string source) => ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", source];
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    private static void AssertExited(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            Assert.True(process.HasExited, $"O processo {id} ainda está ativo.");
        }
        catch (ArgumentException) { /* PID já removido da tabela de processos. */ }
    }

    [Fact]
    public async Task CancelledBeforeStartupDoesNotTryToLaunchATool()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ProcessRunner.RunAsync("inexistente.exe", [], cancellation.Token, Deadline));
        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    [Fact]
    public void ArgumentsPreserveEmptyValuesQuotesAndTrailingBackslashes()
    {
        var value = ProcessRunner.CommandLine(@"C:\Com espaços\ferramenta.exe",
            ["", @"C:\Meu disco\", "a\"b", "/English"]);
        Assert.Equal(""" "C:\Com espaços\ferramenta.exe" "" "C:\Meu disco\\" "a\"b" /English""".TrimStart(), value.ToString());
        Assert.Throws<ArgumentException>(() => ProcessRunner.CommandLine("dism.exe", []));
        Assert.Throws<ArgumentException>(() => ProcessRunner.CommandLine(Shell, ["foo\0bar"]));
    }

    [Fact]
    public void CommandLengthIncludesTheTerminatorAndQuoteEscaping()
    {
        const string exe = @"C:\app.exe";
        string full = new('x', 32766 - exe.Length - 3);
        Assert.Equal(32766, ProcessRunner.CommandLine(exe, [full]).Length);
        Assert.Throws<ArgumentException>(() => ProcessRunner.CommandLine(exe, [full + "x"]));
        Assert.Throws<ArgumentException>(() => ProcessRunner.CommandLine(exe, [full[..^1] + "\""]));
        Assert.Throws<ArgumentException>(() => ProcessRunner.CommandLine(exe, [full, ""]));
    }

    [Fact]
    public async Task PendingKernelWaitSurvivesDisposalOfTheProcessWrapper()
    {
        using var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        using var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        using var error = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        using var job = Win32JobObject.Create();
        using var childInput = input.ClientSafePipeHandle;
        using var childOutput = output.ClientSafePipeHandle;
        using var childError = error.ClientSafePipeHandle;
        using var child = job.Start(Shell, ProcessRunner.CommandLine(Shell, Script("Start-Sleep -Seconds 30")),
            Environment.SystemDirectory, childInput, childOutput, childError);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var wait = Win32JobObject.WaitForSignalAsync(child, timeout.Token);
        Assert.False(wait.IsCompleted);
        child.Dispose();
        job.Dispose();
        await wait;
    }

    [Fact]
    public async Task UnterminatedLongLineIsLimitedBeforeBuildingTheWholeString()
    {
        const string oversized = "[Console]::Out.Write(('x' * 1048577)); Start-Sleep -Seconds 40";
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ProcessRunner.RunAsync(Shell, Script(oversized), default, Deadline, captureOutput: false));
    }

    [Fact]
    public async Task RecognizesSplitCrLfLoneCrAndUnterminatedLastLine()
    {
        const string output = """
            [Console]::Out.Write(('a' * 4095) + [char]13)
            [Console]::Out.Flush()
            [Console]::Out.Write([string][char]10 + 'b' + [char]13 + 'c' + [char]10 + [char]10 + 'fim')
            """;
        var result = await ProcessRunner.RunAsync(Shell, Script(output), default, Deadline);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Join(Environment.NewLine, new string('a', 4095), "b", "c", "", "fim", ""), result.StandardOutput);
    }

    [Fact]
    public async Task DrainsBothPipesUnderPressureAndPreservesExitCode()
    {
        const string write = """
            $line = 'z' * 4096
            for ($i = 0; $i -lt 128; $i++) {
                [Console]::Error.WriteLine($line)
                [Console]::Out.WriteLine($line)
            }
            [Console]::Error.WriteLine('fim erro')
            [Console]::Out.WriteLine('fim texto')
            exit 37
            """;
        int stdout = 0, stderr = 0;
        var result = await ProcessRunner.RunAsync(Shell, Script(write), default, Deadline, (_, error) =>
        {
            if (error) Interlocked.Increment(ref stderr);
            else Interlocked.Increment(ref stdout);
        });
        Assert.Equal(37, result.ExitCode);
        Assert.Equal(129, stdout);
        Assert.Equal(129, stderr);
        Assert.EndsWith("fim erro", result.StandardError.TrimEnd());
        Assert.EndsWith("fim texto", result.StandardOutput.TrimEnd());
        Assert.True(result.StandardError.Length <= 16384);
        Assert.True(result.StandardOutput.Length >= 4096 * 128);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ParentAndGrandchildHaveExitedBeforeReturning(bool cancel)
    {
        // O filho de teste, sem elevação, cria um neto que viveria mais 40 segundos.
        const string spawn = """
            $ErrorActionPreference = 'Stop'
            $child = Start-Process -FilePath "$PSHOME\powershell.exe" -ArgumentList '-NoProfile -NonInteractive -Command Start-Sleep -Seconds 40' -WindowStyle Hidden -PassThru
            [Console]::WriteLine(('{0},{1}' -f $PID, $child.Id))
            """;
        using var cancellation = new CancellationTokenSource();
        int[] ids = [];
        var command = Script(spawn + (cancel ? "\nStart-Sleep -Seconds 40" : ""));
        var task = ProcessRunner.RunAsync(Shell, command, cancellation.Token, Deadline, (line, error) =>
        {
            if (error || !line.Contains(',')) return;
            ids = line.Split(',').Select(int.Parse).ToArray();
            if (cancel) cancellation.Cancel();
        });
        if (cancel)
        {
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
            Assert.Equal(cancellation.Token, error.CancellationToken);
        }
        else Assert.Equal(0, (await task).ExitCode);
        Assert.Equal(2, ids.Length);
        Assert.All(ids, AssertExited);
    }

    [Fact]
    public async Task ReaderFailureEndsTheProcessWithoutWaitingForTheCommandTimeout()
    {
        int pid = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => ProcessRunner.RunAsync(Shell,
            Script("[Console]::WriteLine($PID); Start-Sleep -Seconds 40"), default, Deadline, (line, error) =>
            {
                if (error) return;
                pid = int.Parse(line);
                throw new InvalidDataException("Falha simulada do observador.");
            }));
        Assert.True(pid > 0);
        AssertExited(pid);
    }

    [Fact]
    public async Task TimeoutIsDistinctFromUserCancellation()
    {
        await Assert.ThrowsAsync<TimeoutException>(() =>
            ProcessRunner.RunAsync(Shell, Script("Start-Sleep -Seconds 40"), default, TimeSpan.FromMilliseconds(300)));
    }

    [Fact]
    public async Task ClosingTheOnlyJobHandleTerminatesTheChildWithoutManagedKill()
    {
        using var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        using var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        using var error = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        using var job = Win32JobObject.Create();
        using var childInput = input.ClientSafePipeHandle;
        using var childOutput = output.ClientSafePipeHandle;
        using var childError = error.ClientSafePipeHandle;
        using var child = job.Start(Shell, ProcessRunner.CommandLine(Shell, Script("Start-Sleep -Seconds 40")),
            Environment.SystemDirectory, childInput, childOutput, childError);
        Assert.False(child.HasExited);
        job.Dispose();
        Assert.True(job.IsClosed);
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(child.HasExited);
    }
}
