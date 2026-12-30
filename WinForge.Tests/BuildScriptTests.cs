using System.Security.Cryptography;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class BuildScriptTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("WinForge-Build-");
    private string Destination => Path.Combine(root.FullName, "caller", "saida [x64]");

    public void Dispose() => root.Delete(true);

    [Fact]
    public async Task RelativeOutputBelongsToCallerAndBothChecksumsMatchThePublishedBytes()
    {
        var result = await RunBuildAsync();
        Assert.True(result.ExitCode == 0, result.StandardError + result.StandardOutput);
        Assert.Contains("restore\r\nbuild\r\ntest\r\nrun\r\npublish", result.StandardOutput);
        var exe = Path.Combine(Destination, "WinForge.Studio.exe");
        string digest = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(exe)));
        foreach (var path in new[] { exe + ".sha256", Path.Combine(Destination, "SHA256SUMS.txt") })
            Assert.Equal($"{digest}  WinForge.Studio.exe", Assert.Single(await File.ReadAllLinesAsync(path)));
    }

    [Theory]
    [InlineData("test")]
    [InlineData("run")]
    public async Task FailingTestsOrHandleCheckPreventPublishing(string failingStep)
    {
        var result = await RunBuildAsync(failingStep);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains($"dotnet {failingStep} falhou", result.StandardError);
        Assert.DoesNotContain("publish", result.StandardOutput);
        Assert.False(Directory.Exists(Destination));
    }

    [Theory]
    [InlineData("stale")]
    [InlineData("empty")]
    [InlineData("incomplete")]
    public async Task SuccessfulExitWithoutFreshPassingResultsCannotPublish(string evidence)
    {
        var result = await RunBuildAsync(evidence);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("Relatorio TRX", result.StandardError);
        Assert.DoesNotContain("publish", result.StandardOutput);
        Assert.False(Directory.Exists(Destination));
    }

    private async Task<ProcessResult> RunBuildAsync(string failingStep = "")
    {
        var source = root.CreateSubdirectory("source");
        root.CreateSubdirectory("caller");
        await using (var script = typeof(BuildScriptTests).Assembly.GetManifestResourceStream("build.ps1")!)
        await using (var file = File.Create(Path.Combine(source.FullName, "build.ps1")))
            await script.CopyToAsync(file);

        // O substituto é local ao processo filho. Não há SDK no PATH nem build recursivo.
        // O diretório do processo, o do script e a localização do PowerShell são distintos.
        string command = $$"""
            $ErrorActionPreference = 'Stop'
            $env:PATH = $PSHOME
            function dotnet {
                [Console]::WriteLine($args[0])
                $global:LASTEXITCODE = [int]($args[0] -eq '{{failingStep}}')
                if ($args[0] -eq 'test' -and ($args -notcontains '-p:SelfContained=true' -or
                    $args -notcontains 'win-x64' -or $args -contains '--no-build' -or $env:DOTNET_ROLL_FORWARD)) {
                    throw 'A suite exige o testhost autocontido, sem roll-forward.'
                }
                if ($args[0] -eq 'test') {
                    $dir = $args[[Array]::IndexOf($args, '--results-directory') + 1]
                    [void][IO.Directory]::CreateDirectory($dir)
                    $name = ($args | Where-Object { $_ -like 'trx;LogFileName=*' }).Substring('trx;LogFileName='.Length)
                    $good = '<TestRun><Results><UnitTestResult outcome="Passed"/></Results><ResultSummary outcome="Completed"><Counters total="1" passed="1" executed="1" failed="0"/></ResultSummary></TestRun>'
                    [IO.File]::WriteAllText((Join-Path $dir 'WinForge.trx'), $good)
                    if ('{{failingStep}}' -eq 'stale') { return }
                    if ('{{failingStep}}' -eq 'empty') { $good = $good.Replace('"1"', '"0"') }
                    if ('{{failingStep}}' -eq 'incomplete') { $good = $good.Replace('outcome="Passed"', 'outcome="Failed"') }
                    [IO.File]::WriteAllText((Join-Path $dir $name), $good)
                }
                if ($args[0] -eq 'run' -and ($args -notcontains '--no-build' -or
                    $args -notcontains '--quick' -or $args -notcontains 'tools\WinForge.HandleCheck\WinForge.HandleCheck.csproj')) {
                    throw 'Comando de diagnostico invalido.'
                }
                if ($args[0] -eq 'publish') {
                    $target = $args[[Array]::IndexOf($args, '-o') + 1]
                    [void][IO.Directory]::CreateDirectory($target)
                    [IO.File]::WriteAllBytes((Join-Path $target 'WinForge.Studio.exe'), [byte[]](0, 10, 20, 255))
                }
            }
            Set-Location -LiteralPath '.\caller'
            & '..\source\build.ps1' -Output '.\saida [x64]'
            """;
        var shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        return await ProcessRunner.RunAsync(shell, ["-NoProfile", "-NonInteractive", "-Command", command],
            default, TimeSpan.FromSeconds(30), workingDirectory: root.FullName);
    }
}
