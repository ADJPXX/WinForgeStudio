using System.Text;

namespace WinForge.Core;

public static partial class Provision
{
    private enum PartitionRole { System, Reserved, Windows, Recovery }

    // Cada grupo cria exatamente uma partição. InstallTo acompanha a posição de Windows.
    private static readonly (PartitionRole Role, string[] Commands)[] PartitionLayout =
    [
        (PartitionRole.System, ["create partition efi size=300", "format quick fs=fat32 label=\"System\""]),
        (PartitionRole.Reserved, ["create partition msr size=16"]),
        (PartitionRole.Windows, ["create partition primary", "shrink minimum=1536", "format quick fs=ntfs label=\"Windows\""]),
        (PartitionRole.Recovery, ["create partition primary", "format quick fs=ntfs label=\"Recovery\"",
            "set id=\"de94bba4-06d1-4d40-a16a-bfd50179d6ac\"", "gpt attributes=0x8000000000000001"])
    ];

    internal static int WindowsPartitionNumber => PartitionLayout
        .Select((partition, index) => (partition.Role, Number: index + 1))
        .Single(item => item.Role == PartitionRole.Windows).Number;

    internal static string DiskPlan(SetupOptions options)
    {
        if (!options.Partition) return "";
        if (!Confirmed(options)) throw new ArgumentException("Confirme o apagamento do disco para preparar o layout GPT.");
        return $"select disk {options.DiskNumber}\r\nclean\r\nconvert gpt\r\n" +
            string.Join("\r\n", PartitionLayout.SelectMany(item => item.Commands)) + "\r\n";
    }

    // O arquivo de comandos e o script são embutidos no índice de instalação do WinPE.
    // Não pesquisar mídias externas por letra, nem preparar o disco no computador de construção.
    private static string WinPeScript(string disk) => $$"""
        @echo off
        setlocal EnableExtensions DisableDelayedExpansion
        if /i not "%SystemRoot%"=="X:\Windows" exit /b 10
        if /i not "%~dp0"=="X:\Windows\System32\" exit /b 11
        if not "%~1"=="{{disk}}" exit /b 12
        if not exist "%~dp0WinForge-Partition.txt" exit /b 13
        X:\Windows\System32\reg.exe query HKLM\SYSTEM\CurrentControlSet\Control\MiniNT >nul 2>&1 || exit /b 14
        X:\Windows\System32\wpeutil.exe UpdateBootInfo || exit /b 15
        set "WFUEFI="
        for /f "tokens=1,2,3" %%A in ('X:\Windows\System32\reg.exe query HKLM\SYSTEM\CurrentControlSet\Control /v PEFirmwareType') do if /i "%%A"=="PEFirmwareType" if /i "%%B"=="REG_DWORD" if /i "%%C"=="0x2" set "WFUEFI=1"
        if not defined WFUEFI (
          echo WinForge: a instalacao automatica exige firmware UEFI. Disco preservado.
          exit /b 16
        )
        X:\Windows\System32\diskpart.exe /s "%~dp0WinForge-Partition.txt" >"X:\Windows\Temp\WinForge-Partition.log" 2>&1
        set "WFRESULT=%errorlevel%"
        type "X:\Windows\Temp\WinForge-Partition.log"
        exit /b %WFRESULT%
        """.ReplaceLineEndings("\r\n") + "\r\n";

    internal static async Task WritePartitionAsync(string mount, SetupOptions options, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string commands = DiskPlan(options);
        if (commands.Length == 0) return;
        const string prefix = @"Windows\System32\WinForge-Partition.";
        string plan = OfflineRegistry.VerifiedPath(mount, prefix + "txt");
        string runner = OfflineRegistry.VerifiedPath(mount, prefix + "cmd");
        if (Path.Exists(plan) || Path.Exists(runner))
            throw new IOException("O boot.wim já contém um plano de particionamento do WinForge. Use mídia original.");
        await WriteNewAsync(plan, commands, ct).ConfigureAwait(false);
        await WriteNewAsync(runner, WinPeScript(options.DiskNumber), ct).ConfigureAwait(false);

        static async Task WriteNewAsync(string path, string value, CancellationToken token)
        {
            await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(value), token).ConfigureAwait(false);
        }
    }
}
