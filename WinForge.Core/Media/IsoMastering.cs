using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WinForge.Core;

public sealed partial class MediaEngine
{
    public static string? FindOscdimg()
    {
        var roots = new List<string>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var kits = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Kits\Installed Roots");
            if (kits?.GetValue("KitsRoot10") is string root && Path.IsPathFullyQualified(root)) roots.Add(root);
        }
        roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Windows Kits\10"));
        return roots.Distinct(Paths)
            .SelectMany(root => new[] { "amd64", "x86" }.Select(arch => Path.Combine(root,
                @"Assessment and Deployment Kit\Deployment Tools", arch, "Oscdimg", "oscdimg.exe")))
            .FirstOrDefault(File.Exists);
    }

    internal static string[] IsoArguments(string source, string output) =>
    [
        "-m", "-h", "-o", "-u2", "-udfver102", "-lWINFORGE", "-yoorder.txt",
        "-bootdata:2#p0,e,bEtfsboot.com#pEF,e,bEfisys.bin", source, output
    ];

    private static string UefiBootImage(string media, bool noPrompt)
    {
        string file = noPrompt ? "efisys_noprompt.bin" : "efisys.bin";
        string embedded = Path.Combine(media, @"efi\microsoft\boot", file);
        if (File.Exists(embedded)) return embedded;
        // O ADK deve fornecer um carregador da mesma arquitetura da mídia, não da máquina local.
        string? arch = File.Exists(Path.Combine(media, @"efi\boot\bootx64.efi")) ? "amd64" :
            File.Exists(Path.Combine(media, @"efi\boot\bootia32.efi")) ? "x86" : null;
        if (arch == "amd64" && RuntimeInformation.OSArchitecture == Architecture.X64)
        {
            var system = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                @"Boot\DVD\EFI\en-US", file);
            if (File.Exists(system)) return system;
        }
        if (arch is not null && FindOscdimg() is { } tool)
        {
            string tools = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(tool)!, @"..\.."));
            string adk = Path.Combine(tools, arch, "Oscdimg", file);
            if (File.Exists(adk)) return adk;
        }
        throw new FileNotFoundException($"Carregador UEFI {file} indisponível. Confira a mídia de instalação. " +
                                        (noPrompt ? "Desmarque a opção de iniciar sem confirmação." : ""));
    }

    private static readonly string[] BootOrder =
    [
        @"boot\bcd", @"boot\boot.sdi", @"boot\bootfix.bin", @"boot\bootsect.exe", @"boot\etfsboot.com",
        @"boot\memtest.exe", "bootmgr", "bootmgr.efi", @"efi\boot\bootx64.efi", @"efi\boot\bootia32.efi",
        @"efi\microsoft\boot\bcd", @"efi\microsoft\boot\efisys.bin", @"sources\boot.wim"
    ];

    internal static (string Bios, string Uefi) BootFiles(string media, bool noPrompt) =>
        (ExistingFile(Path.Combine(media, @"boot\etfsboot.com"), ".com"), UefiBootImage(media, noPrompt));

    public Task<string> BuildIsoAsync(string mediaDir, string output, bool noPrompt, CancellationToken ct) =>
        Task.Run(async () =>
        {
            RequireAdmin();
            return await MasterAsync(mediaDir, output, noPrompt, ct).ConfigureAwait(false);
        }, ct);

    internal async Task<string> MasterAsync(string mediaDir, string output, bool noPrompt, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        mediaDir = Normalize(mediaDir);
        if (!Paths.Equals(Path.GetExtension(output), ".iso") || IsInside(mediaDir, output))
            throw new ArgumentException("Escolha uma saída .iso fora da pasta da mídia.", nameof(output));
        output = Vacant(output);
        ValidateMedia(mediaDir);
        long total = SafeFiles(mediaDir, ct).Sum(path => new FileInfo(path).Length);
        CheckSpace(output, total + 64 * 1024 * 1024);
        var (bios, uefi) = BootFiles(mediaDir, noPrompt);
        Report("Inicialização", $"BIOS • {bios} | UEFI • {uefi}");
        string temp = Path.Combine(Path.GetDirectoryName(output)!, $".wf-{Guid.NewGuid():N}.iso");
        Exception? failure = null;
        try
        {
            string hash;
            try
            {
                Report("Gerar ISO", "Preparando mídia UDF com o Windows (IMAPI2).");
                hash = WindowsIso.Write(mediaDir, bios, uefi, temp,
                    n => Report("Gerar ISO", $"Gravação e SHA-256 • {n}%", n), ct);
            }
            catch (COMException ex) when (!ct.IsCancellationRequested)
            {
                Report("Gerar ISO", $"Falha do IMAPI2 (0x{ex.HResult:X8}) • {ex.Message}");
                if (FindOscdimg() is not { } tool)
                    throw new IOException($"O Windows não conseguiu criar a imagem UDF (0x{ex.HResult:X8}). {ex.Message}", ex);
                await Failure.RetrySharingAsync(() => File.Delete(temp)).ConfigureAwait(false);
                Report("Gerar ISO", "Usando o Oscdimg já instalado como alternativa.");
                await RunOscdimgAsync(tool, mediaDir, temp, bios, uefi, ct).ConfigureAwait(false);
                await using var input = File.OpenRead(temp);
                hash = await HashAsync(input, ct).ConfigureAwait(false);
            }
            using (var check = File.OpenRead(temp))
            {
                string sources = Path.Combine(mediaDir, "sources");
                var install = new FileInfo(Path.Combine(sources, "install.wim"));
                if (!install.Exists) install = new FileInfo(Path.Combine(sources, "install.esd"));
                if (check.Length < install.Length + new FileInfo(Path.Combine(sources, "boot.wim")).Length)
                    throw new InvalidDataException("A imagem de saída está incompleta.");
                ValidateBootCatalog(check);
            }
            Report("Inicialização", "Catálogo El Torito verificado • BIOS e UEFI.", 100);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, output);
            Report("SHA-256", hash, 100);
            return hash;
        }
        catch (Exception ex) { failure = ex; throw; }
        finally
        {
            await Failure.CleanupAsync(failure, () =>
                Failure.RetrySharingAsync(() => File.Delete(temp))).ConfigureAwait(false);
        }
    }

    private async Task RunOscdimgAsync(string tool, string mediaDir, string temp, string bios, string uefi, CancellationToken ct)
    {
        // -bootdata e -yo exigem nomes sem espaços ou delimitadores.
        string parent = Path.GetDirectoryName(mediaDir)!;
        string stage = Path.Combine(parent, $".master-{Guid.NewGuid():N}");
        CreateExclusiveDirectory(stage);
        Exception? failure = null;
        try
        {
            File.Copy(bios, Path.Combine(stage, "Etfsboot.com"));
            File.Copy(uefi, Path.Combine(stage, "Efisys.bin"));
            File.WriteAllLines(Path.Combine(stage, "order.txt"),
                BootOrder.Where(file => File.Exists(Path.Combine(mediaDir, file))), Encoding.ASCII);
            await ExecuteAsync(tool, IsoArguments(mediaDir, temp), "Gerar ISO", ct, stage).ConfigureAwait(false);
        }
        catch (Exception ex) { failure = ex; throw; }
        finally
        {
            await Failure.CleanupAsync(failure, () =>
                Failure.RetrySharingAsync(() => TemporaryTree.Delete(parent, stage))).ConfigureAwait(false);
        }
    }

    internal async Task<string> HashAsync(Stream stream, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[1024 * 1024];
        int read, last = -1;
        while ((read = await stream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) != 0)
        {
            hash.AppendData(buffer, 0, read);
            int percent = (int)(100.0 * stream.Position / stream.Length);
            if (percent != last) Report("SHA-256", $"Lendo mídia • {percent}%", percent);
            last = percent;
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>Verificação estrutural da saída dual. Não substitui um boot de teste.</summary>
    internal static void ValidateBootCatalog(Stream stream)
    {
        const int sector = 2048;
        Span<byte> data = stackalloc byte[sector];
        stream.Position = 17L * sector;
        stream.ReadExactly(data);
        if (!data.StartsWith("\0CD001\u0001EL TORITO SPECIFICATION"u8))
            throw new InvalidDataException("O descritor de inicialização El Torito está ausente.");
        stream.Position = sector * (long)BinaryPrimitives.ReadUInt32LittleEndian(data[71..]);
        stream.ReadExactly(data);
        int sum = 0;
        for (int n = 0; n < 32; n += 2) sum += BinaryPrimitives.ReadUInt16LittleEndian(data[n..]);
        if (data[0] != 1 || data[1] != 0 || data[30] != 0x55 || data[31] != 0xAA || (sum & 0xFFFF) != 0)
            throw new InvalidDataException("Cabeçalho ou soma de verificação inválida no catálogo de boot.");
        if (data[64] is not (0x90 or 0x91) || data[65] != 0xEF ||
            BinaryPrimitives.ReadUInt16LittleEndian(data[66..]) == 0)
            throw new InvalidDataException("O catálogo não contém uma seção UEFI.");
        foreach (int entry in new[] { 32, 96 })
        {
            uint block = BinaryPrimitives.ReadUInt32LittleEndian(data[(entry + 8)..]);
            if (data[entry] != 0x88 || data[entry + 1] != 0 || block == 0 || block * (long)sector + Math.Max(1, (int)BinaryPrimitives.ReadUInt16LittleEndian(data[(entry + 6)..])) * 512L > stream.Length)
                throw new InvalidDataException("Entrada BIOS ou UEFI inconsistente no catálogo de boot.");
        }
    }
}
