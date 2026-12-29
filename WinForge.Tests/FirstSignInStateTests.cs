using System.Text;
using System.Text.Json;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class FirstSignInStateTests
{
    private const string MutexName = @"Local\WinForge-FirstSignIn-v1";

    // O PowerShell executa o controle de fluxo real. Todas as operações de pacote
    // são trocadas por funções locais antes da gravação do script de teste.
    private static async Task<ProcessResult> RunAsync(DirectoryInfo root, bool status = false)
    {
        var apps = AppExclusions.Resolve(["appx-whatsapp", "appx-spotify", "appx-adobe-express", "appx-netflix"]);
        var script = AppExclusions.Script(apps)
            .Replace("""Import-Module "$PSHOME\Modules\Appx\Appx.psd1" -ErrorAction Stop""", """
                function Get-FixturePackage {
                    foreach ($name in @('5319275A.WhatsAppDesktop_cv1g1gvanyjgm',
                                         'AdobeSystemsIncorporated.AdobeCreativeCloudExpress_ynb6jyjzte8ga',
                                         'SpotifyAB.SpotifyMusic_zpdnekdrzrea0',
                                         '4DF9E0F8.Netflix_123456789abcd','Unexpected.App_123456789abcd')) {
                        [pscustomobject]@{
                            PackageFamilyName=$name; PackageFullName=$name.Replace('_','_1.2.3.4_x64__')
                            IsFramework=$false; IsResourcePackage=$false; NonRemovable=($name -like 'Adobe*')
                        }
                    }
                }
                function Remove-FixturePackage([string]$Package) {
                    Add-Content -LiteralPath "$PSScriptRoot\requests.txt" -Value $Package
                    if ($Package -like 'Spotify*') {
                        if (Test-Path -LiteralPath "$PSScriptRoot\stop") { exit 57 }
                        if (Test-Path -LiteralPath "$PSScriptRoot\fail") { throw 'Falha temporária de teste.' }
                    }
                }
                """)
            .Replace(@"Appx\Get-AppxPackage", "Get-FixturePackage")
            .Replace(@"Appx\Remove-AppxPackage", "Remove-FixturePackage")
            .Replace("$env:SystemRoot", "$PSScriptRoot")
            .Replace("$env:LOCALAPPDATA", "$PSScriptRoot")
            .Replace(MutexName, MutexName + "-" + root.Name)
            .Replace(".WaitOne(60000)", ".WaitOne(200)");
        Assert.DoesNotContain("AppxPackage", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"\Appx\", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("$env:", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("function Remove-FixturePackage", script);
        var path = Path.Combine(root.FullName, "FirstSignInApps.ps1");
        await File.WriteAllTextAsync(path, script, new UTF8Encoding(true));
        var shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        List<string> args = ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "RemoteSigned", "-File", path];
        if (status) args.Add("-Status");
        return await ProcessRunner.RunAsync(shell, args, default, TimeSpan.FromSeconds(30));
    }

    [Theory]
    [InlineData("stop", 57, "em andamento")]
    [InlineData("fail", 1, "com falhas")]
    public async Task RestartOnlyRetriesUnfinishedFamiliesAndNeverOverwritesExistingSystemLog(
        string condition, int exitCode, string phase)
    {
        var root = Directory.CreateTempSubdirectory("WFAccountState");
        try
        {
            var temp = root.CreateSubdirectory("Temp");
            var state = Path.Combine(root.FullName, "WinForge-Apps.state.json");
            var signal = Path.Combine(root.FullName, condition);
            var log = Path.Combine(temp.FullName, "WinForge_Apps_Summary.log");
            await File.WriteAllTextAsync(log, "conteúdo prévio");
            await File.WriteAllTextAsync(signal, "");
            var first = await RunAsync(root);
            Assert.True(first.ExitCode == exitCode, $"{first.ExitCode} {first.StandardError} {first.StandardOutput}");
            using var incomplete = JsonDocument.Parse(await File.ReadAllBytesAsync(state));
            Assert.Equal(phase, incomplete.RootElement.GetProperty("situacao").GetString());
            var counts = incomplete.RootElement.GetProperty("resumo");
            Assert.Equal(1, counts.GetProperty("removidos").GetInt32());
            Assert.Equal(1, counts.GetProperty(condition == "stop" ? "pendentes" : "falhas").GetInt32());

            File.Delete(signal);
            var second = await RunAsync(root);
            Assert.True(second.ExitCode == 0, second.StandardError + second.StandardOutput +
                await File.ReadAllTextAsync(Path.Combine(root.FullName, "WinForge-Apps.log")));
            var saved = await File.ReadAllBytesAsync(state);
            using var complete = JsonDocument.Parse(saved);
            Assert.Equal("concluido", complete.RootElement.GetProperty("situacao").GetString());
            counts = complete.RootElement.GetProperty("resumo");
            Assert.Equal(2, counts.GetProperty("removidos").GetInt32());
            Assert.Equal(1, counts.GetProperty("preservados").GetInt32());
            Assert.Equal(1, counts.GetProperty("ausentes").GetInt32());
            Assert.Equal(0, counts.GetProperty("falhas").GetInt32());
            Assert.Equal(0, counts.GetProperty("pendentes").GetInt32());
            var check = await RunAsync(root, status: true);
            Assert.True(check.ExitCode == 0, check.StandardError);
            Assert.Contains(complete.RootElement.GetProperty("plano").GetString()!, check.StandardOutput);
            Assert.Equal(saved, await File.ReadAllBytesAsync(state));
            Assert.Equal("conteúdo prévio", await File.ReadAllTextAsync(log));
            Assert.Contains(temp.EnumerateFiles("WinForge_Apps_Summary-*.log"),
                file => File.ReadAllText(file.FullName).Contains("WinForge_Setup"));
            Assert.Equal(new[]
            {
                "5319275A.WhatsAppDesktop_1.2.3.4_x64__cv1g1gvanyjgm",
                "SpotifyAB.SpotifyMusic_1.2.3.4_x64__zpdnekdrzrea0",
                "SpotifyAB.SpotifyMusic_1.2.3.4_x64__zpdnekdrzrea0"
            }, await File.ReadAllLinesAsync(Path.Combine(root.FullName, "requests.txt")));
            Assert.Empty(root.EnumerateFiles("*.tmp"));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task BusyQueueLeavesPendingWorkAndAnUnrelatedPlanCannotAuthorizeRemoval()
    {
        var root = Directory.CreateTempSubdirectory("WFBusySignIn");
        try
        {
            using var release = new ManualResetEventSlim();
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var owner = Task.Run(() =>
            {
                using var mutex = new Mutex(true, MutexName + "-" + root.Name);
                ready.SetResult();
                try { return release.Wait(TimeSpan.FromSeconds(40)); }
                finally { mutex.ReleaseMutex(); }
            });
            try
            {
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
                var busy = await RunAsync(root);
                Assert.Equal(1, busy.ExitCode);
            }
            finally { release.Set(); Assert.True(await owner); }

            var state = Path.Combine(root.FullName, "WinForge-Apps.state.json");
            using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(state));
            Assert.Equal(4, document.RootElement.GetProperty("resumo").GetProperty("pendentes").GetInt32());
            const string otherPlan = """{"versao":1,"plano":"outro","familias":{"Unexpected.App_123456789abcd":"pendente"}}""";
            await File.WriteAllTextAsync(state, otherPlan);
            var mismatch = await RunAsync(root);
            Assert.Equal(1, mismatch.ExitCode);
            Assert.Equal(otherPlan, await File.ReadAllTextAsync(state));
            Assert.False(File.Exists(Path.Combine(root.FullName, "requests.txt")));
            var log = await File.ReadAllTextAsync(Path.Combine(root.FullName, "WinForge-Apps.log"));
            Assert.Contains("Fila de programas ocupada", log);
            Assert.Contains("estado não corresponde", log);
        }
        finally { root.Delete(true); }
    }
}
