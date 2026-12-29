using System.Text;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class QueueProcessTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TimeoutStopsEvenAnOrphanedChildBeforeReportingFailure(bool parentExitsFirst)
    {
        var root = Directory.CreateTempSubdirectory("WinForge-fila-");
        try
        {
            // Executa somente dois processos inertes. A fila, os logs e os marcadores ficam na mídia de teste.
            Directory.CreateDirectory(Path.Combine(root.FullName, "sources"));
            string source = Path.Combine(root.FullName, "simulação.ps1");
            const string inert = """
                $ErrorActionPreference = 'Stop'
                $child = Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile -NonInteractive -Command Start-Sleep -Seconds 60'
                [IO.File]::WriteAllLines((Join-Path $PSScriptRoot 'pids.txt'), [string[]]@($PID,$child.Id))
                """;
            await File.WriteAllTextAsync(source, inert + (parentExitsFirst ? "\nexit 0" : "\nStart-Sleep -Seconds 60"), Encoding.UTF8);
            var app = await Provision.LocalAsync(source, default);
            await Provision.WriteAsync(root.FullName, new SetupOptions { CleanupInstallers = true },
                "x64", [app], [], new Progress<string>(), default);
            string oem = Path.Combine(root.FullName, @"sources\$OEM$");
            string scripts = Path.Combine(oem, @"$$\Setup\Scripts");
            string apps = Path.Combine(oem, @"$1\Setup\Apps");
            string script = Path.Combine(scripts, "WinForge.ps1");
            string log = Path.Combine(scripts, @"Temp\WinForge_Setup.log");
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            var isolated = (await File.ReadAllTextAsync(script))
                .Replace("$bin = Join-Path $env:SystemRoot 'System32'", "$bin = [Environment]::SystemDirectory")
                .Replace("$env:SystemRoot", "$PSScriptRoot")
                .Replace("$env:SystemDrive", "(Join-Path $PSScriptRoot '..\\..\\..\\$1')")
                .Replace("Local\\WinForge-FirstSignIn-v1", "Local\\WinForge-Test-" + Guid.NewGuid().ToString("N"))
                .Replace("[long]$plan.TimeoutMinutes * 60000", "9000");
            Assert.DoesNotContain("$env:System", isolated);
            Assert.Contains("$remaining = 9000", isolated);
            await File.WriteAllTextAsync(script, isolated, Encoding.UTF8);
            // Verifica os PIDs ainda no PowerShell externo. A limpeza do job do ProcessRunner
            // depois de sair não pode mascarar um filho esquecido pelo WinForge.ps1.
            string probe = $$"""
                $ErrorActionPreference = 'Stop'
                & '{{script.Replace("'", "''")}}'
                $status = $LASTEXITCODE
                $pids = [IO.File]::ReadAllLines('{{Path.Combine(apps, "pids.txt").Replace("'", "''")}}')
                foreach ($number in $pids) {
                    if (Get-Process -Id ([int]$number) -ErrorAction SilentlyContinue) { exit 90 }
                }
                exit $status
                """;
            string shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            var result = await ProcessRunner.RunAsync(shell, ["-NoProfile", "-NonInteractive", "-Command", probe],
                default, TimeSpan.FromSeconds(40));
            string report = File.Exists(log) ? await File.ReadAllTextAsync(log) : "";
            Assert.True(result.ExitCode == 1 && report.Contains("Prazo esgotado.") &&
                report.Contains("Nenhum processo ativo no job."), result.ExitCode + " " + result.StandardError + report);
            var ids = await File.ReadAllLinesAsync(Path.Combine(apps, "pids.txt"));
            Assert.Equal(2, ids.Length);
            Assert.Contains("Raiz PID " + ids[0] + ".", report);
            var active = report.Split("PIDs ativos antes do encerramento do job: ")[1].Split('.')[0].Split(", ");
            Assert.Contains(ids[1], active);
            Assert.Equal(!parentExitsFirst, active.Contains(ids[0]));
            Assert.Empty(Directory.EnumerateFiles(scripts, "*.done"));
            Assert.True(File.Exists(Path.Combine(apps, "001.ps1")));
        }
        finally { root.Delete(recursive: true); }
    }
}
