using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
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

    private static string UefiBootImage(string media, string tool, bool noPrompt)
    {
        string file = noPrompt ? "efisys_noprompt.bin" : "efisys.bin";
        string embedded = Path.Combine(media, @"efi\microsoft\boot", file);
        if (File.Exists(embedded)) return embedded;
        // O ADK deve fornecer um carregador da mesma arquitetura da mídia, não da máquina local.
        string? arch = File.Exists(Path.Combine(media, @"efi\boot\bootx64.efi")) ? "amd64" :
            File.Exists(Path.Combine(media, @"efi\boot\bootia32.efi")) ? "x86" : null;
        if (arch is not null)
        {
            string tools = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(tool)!, @"..\.."));
            string adk = Path.Combine(tools, arch, "Oscdimg", file);
            if (File.Exists(adk)) return adk;
        }
        throw new FileNotFoundException($"Carregador UEFI {file} indisponível na mídia e no ADK. " +
                                        (noPrompt ? "Desmarque a opção de iniciar sem confirmação." : ""));
    }

    private static readonly string[] BootOrder =
    [
        @"boot\bcd", @"boot\boot.sdi", @"boot\bootfix.bin", @"boot\bootsect.exe", @"boot\etfsboot.com",
        @"boot\memtest.exe", "bootmgr", "bootmgr.efi", @"efi\boot\bootx64.efi", @"efi\boot\bootia32.efi",
        @"efi\microsoft\boot\bcd", @"efi\microsoft\boot\efisys.bin", @"sources\boot.wim"
    ];

    public Task<string> BuildIsoAsync(string mediaDir, string output, bool noPrompt, CancellationToken ct) =>
        Task.Run(async () =>
        {
            RequireAdmin();
            mediaDir = Normalize(mediaDir);
            if (!Paths.Equals(Path.GetExtension(output), ".iso") || IsInside(mediaDir, output))
                throw new ArgumentException("Escolha uma saída .iso fora da pasta da mídia.", nameof(output));
            output = Vacant(output);
            ValidateMedia(mediaDir);
            string tool = FindOscdimg() ?? throw new FileNotFoundException(
                "Instale as Ferramentas de Implantação do Windows ADK (oscdimg.exe).");
            long total = SafeFiles(mediaDir, ct).Sum(path => new FileInfo(path).Length);
            CheckSpace(output, total + 64 * 1024 * 1024);
            string bios = ExistingFile(Path.Combine(mediaDir, @"boot\etfsboot.com"), ".com");
            string uefi = UefiBootImage(mediaDir, tool, noPrompt);
            Report("Inicialização", $"BIOS • {bios} | UEFI • {uefi}");

            // -bootdata e -yo não aceitam espaços ou delimitadores internos. Reservar uma
            // pasta fora da árvore de origem e apontar os dois argumentos a nomes relativos.
            string stage = Path.Combine(Path.GetDirectoryName(mediaDir)!, $".master-{Guid.NewGuid():N}");
            string temp = Path.Combine(Path.GetDirectoryName(output)!, $".wf-{Guid.NewGuid():N}.iso");
            CreateExclusiveDirectory(stage);
            string biosCopy = Path.Combine(stage, "Etfsboot.com");
            string uefiCopy = Path.Combine(stage, "Efisys.bin");
            string order = Path.Combine(stage, "order.txt");
            Exception? failure = null;
            try
            {
                File.Copy(bios, biosCopy);
                File.Copy(uefi, uefiCopy);
                // Arquivo ANSI com quebra de linha final. Manter o bootstrap no início de mídias grandes.
                File.WriteAllLines(order, BootOrder.Where(file => File.Exists(Path.Combine(mediaDir, file))), Encoding.ASCII);
                await ExecuteAsync(tool, IsoArguments(mediaDir, temp), "Gerar ISO", ct, stage).ConfigureAwait(false);
                string hash;
                await using (var stream = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read,
                                 131072, FileOptions.Asynchronous))
                {
                    ValidateBootCatalog(stream);
                    Report("Inicialização", "Catálogo El Torito verificado • BIOS e UEFI.", 100);
                    stream.Position = 0;
                    hash = await HashAsync(stream, ct).ConfigureAwait(false);
                }
                ct.ThrowIfCancellationRequested();
                File.Move(temp, output);
                Report("SHA-256", hash, 100);
                return hash;
            }
            catch (Exception ex) { failure = ex; throw; }
            finally
            {
                await Failure.CleanupAsync(failure, async () =>
                {
                    var cleanup = Task.WhenAll(
                        Failure.RetrySharingAsync(() => File.Delete(temp)),
                        Failure.RetrySharingAsync(() => TemporaryTree.Delete(Path.GetDirectoryName(mediaDir)!, stage)));
                    try { await cleanup.ConfigureAwait(false); }
                    catch { throw cleanup.Exception!.Flatten(); }
                }).ConfigureAwait(false);
            }
        }, ct);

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

    /// <summary>Verificação estrutural da saída dual do Oscdimg. Não substitui um boot de teste.</summary>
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
            if (data[entry] != 0x88 || data[entry + 1] != 0 || block == 0 || block * (long)sector >= stream.Length)
                throw new InvalidDataException("Entrada BIOS ou UEFI inconsistente no catálogo de boot.");
        }
    }
}
