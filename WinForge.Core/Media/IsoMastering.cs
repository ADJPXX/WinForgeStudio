using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WinForge.Core;

public enum IsoWriter { Auto, Imapi2, Oscdimg }

public sealed record IsoOptions(IsoWriter Writer = IsoWriter.Auto, string Label = "WINFORGE")
{
    public void Validate()
    {
        if (!Enum.IsDefined(Writer))
            throw new ArgumentOutOfRangeException(nameof(Writer), Writer, "Gravador de ISO desconhecido.");
        if (string.IsNullOrEmpty(Label) || Label.Length > 15 ||
            Label.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_')))
            throw new ArgumentException("Use de 1 a 15 caracteres no rótulo da ISO. São aceitos letras ASCII, números, ponto e sublinhado.",
                nameof(Label));
    }
}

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

    internal static string[] IsoArguments(string source, string output, IsoOptions? options = null)
    {
        options ??= new IsoOptions();
        options.Validate();
        return
        [
            "-m", "-h", "-o", "-u2", "-udfver102", "-l" + options.Label, "-yoorder.txt",
            "-bootdata:2#p0,e,bEtfsboot.com#pEF,e,bEfisys.bin", source, output
        ];
    }

    private static string UefiBootImage(string media, bool noPrompt)
    {
        string file = noPrompt ? "efisys_noprompt.bin" : "efisys.bin";
        string embedded = ValidateMediaPath(Path.Combine(media, @"efi\microsoft\boot", file));
        if (File.Exists(embedded)) return embedded;
        // O ADK deve fornecer um carregador da mesma arquitetura da mídia, não da máquina local.
        bool x64 = File.Exists(ValidateMediaPath(Path.Combine(media, @"efi\boot\bootx64.efi")));
        bool x86 = File.Exists(ValidateMediaPath(Path.Combine(media, @"efi\boot\bootia32.efi")));
        if (x64 && x86)
            throw new InvalidDataException($"A mídia tem duas arquiteturas EFI. Forneça {file} na própria mídia para evitar um carregador ambíguo.");
        string? arch = x64 ? "amd64" : x86 ? "x86" : null;
        if (arch == "amd64" && RuntimeInformation.OSArchitecture == Architecture.X64)
        {
            var system = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                @"Boot\DVD\EFI\en-US", file);
            if (File.Exists(system)) return ExistingFile(system, ".bin");
        }
        if (arch is not null && FindOscdimg() is { } tool)
        {
            string tools = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(tool)!, @"..\.."));
            string adk = Path.Combine(tools, arch, "Oscdimg", file);
            if (File.Exists(adk)) return ExistingFile(adk, ".bin");
        }
        throw new FileNotFoundException($"Carregador UEFI {file} indisponível. Confira a mídia de instalação. " +
                                        (noPrompt ? "Desmarque a opção de iniciar sem confirmação." : ""));
    }

    private static readonly string[] BootOrder =
    [
        @"boot\bcd", @"boot\boot.sdi", @"boot\bootfix.bin", @"boot\bootsect.exe", @"boot\etfsboot.com",
        @"boot\memtest.exe", "bootmgr", "bootmgr.efi", @"efi\boot\bootx64.efi", @"efi\boot\bootia32.efi",
        @"efi\microsoft\boot\bcd", @"efi\microsoft\boot\efisys.bin", @"efi\microsoft\boot\efisys_noprompt.bin",
        @"sources\boot.wim"
    ];

    internal static (string Bios, string Uefi) BootFiles(string media, bool noPrompt)
    {
        var bios = ExistingFile(Path.Combine(media, @"boot\etfsboot.com"), ".com");
        var uefi = UefiBootImage(media, noPrompt);
        CheckBootLength(new FileInfo(bios).Length, "BIOS");
        CheckBootLength(new FileInfo(uefi).Length, "UEFI");
        return (bios, uefi);
    }

    // Os campos de tamanho do catálogo El Torito são contadores de 16 bits em unidades de 512 bytes.
    private static int CheckBootLength(long length, string platform)
    {
        if (length <= 0 || length > ushort.MaxValue * 512L || length % 512 != 0)
            throw new InvalidDataException($"Tamanho inválido do carregador {platform} ({length} bytes). " +
                "Use uma imagem com 1 a 65535 setores inteiros de 512 bytes.");
        return (int)(length / 512);
    }

    private void DescribeBootFiles(string media, string bios, string uefi, CancellationToken ct)
    {
        void Describe(string platform, string path, string origin)
        {
            ct.ThrowIfCancellationRequested();
            using var image = File.OpenRead(path);
            int sectors = CheckBootLength(image.Length, platform);
            string digest = Convert.ToHexString(SHA256.HashData(image));
            Report("Inicialização", $"{platform} • {origin} • {path} • {sectors} setores • SHA-256 {digest}");
        }

        Describe("BIOS", bios, "mídia");
        bool embedded = IsInside(media, uefi);
        Describe("UEFI", uefi, embedded ? "mídia" :
            IsInside(Environment.GetFolderPath(Environment.SpecialFolder.Windows), uefi) ? "Windows local" : "ADK");
        if (!embedded)
            Report("Aviso", "O carregador UEFI é externo à mídia. Confirme a versão e a compatibilidade com o Secure Boot.");

        foreach (string relative in new[] { "bootmgr", @"boot\bcd", @"efi\microsoft\boot\bcd" })
        {
            var file = new FileInfo(ValidateMediaPath(Path.Combine(media, relative)));
            if (!file.Exists || file.Length == 0)
                Report("Aviso", $"Arquivo de inicialização ausente ou vazio na mídia • {relative}");
        }

        // Os arquivos .bin são imagens de disco. Metadados de versão e assinatura ficam nos executáveis EFI.
        int? build = null;
        bool hasLoader = false;
        foreach (string relative in new[] { "bootmgr.efi", @"efi\boot\bootx64.efi", @"efi\boot\bootia32.efi", @"efi\boot\bootaa64.efi" })
        {
            ct.ThrowIfCancellationRequested();
            string file = ValidateMediaPath(Path.Combine(media, relative));
            if (!File.Exists(file)) continue;
            hasLoader |= relative != "bootmgr.efi";
            var version = FileVersionInfo.GetVersionInfo(file);
            if (version.FileBuildPart > 0)
            {
                if (build.HasValue && build != version.FileBuildPart)
                    Report("Aviso", $"Versões de inicialização EFI divergentes na mídia • {build} e {version.FileBuildPart}.");
                build ??= version.FileBuildPart;
                Report("Inicialização", $"{relative} • versão {version.FileVersion}");
            }
            try
            {
                using var signer = X509Certificate.CreateFromSignedFile(file);
                Report("Inicialização", $"{relative} • certificado incorporado de {signer.Subject}. A cadeia de confiança não foi validada.");
            }
            catch (CryptographicException ex)
            {
                Report("Aviso", $"{relative} • assinatura incorporada ausente ou ilegível (0x{ex.HResult:X8}).");
            }
        }
        if (!hasLoader) Report("Aviso", @"Nenhum carregador em efi\boot foi encontrado para conferir versão e assinatura.");
    }

    public Task<string> BuildIsoAsync(string mediaDir, string output, bool noPrompt, CancellationToken ct) =>
        BuildIsoAsync(mediaDir, output, noPrompt, new IsoOptions(), ct);

    public Task<string> BuildIsoAsync(string mediaDir, string output, bool noPrompt, IsoOptions options, CancellationToken ct) =>
        BuildIsoAsync(mediaDir, output, noPrompt, options, ct, new IsoTelemetry());

    internal Task<string> BuildIsoAsync(string mediaDir, string output, bool noPrompt, IsoOptions options, CancellationToken ct,
        IsoTelemetry telemetry, IReadOnlyDictionary<string, string>? prepared = null) =>
        Task.Run(async () =>
        {
            RequireAdmin();
            return await MasterAsync(mediaDir, output, noPrompt, options, ct, telemetry, prepared).ConfigureAwait(false);
        }, ct);

    internal Task<string> MasterAsync(string mediaDir, string output, bool noPrompt, CancellationToken ct) =>
        MasterAsync(mediaDir, output, noPrompt, new IsoOptions(), ct);

    // Só a indisponibilidade da classe ou da interface permite outra tentativa.
    // Falhas de leitura, validação, acesso, memória ou espaço permanecem com o gravador original.
    internal static bool CanUseOscdimg(IsoWriter writer, COMException error, CancellationToken ct) =>
        writer == IsoWriter.Auto && !ct.IsCancellationRequested && unchecked((uint)error.HResult) is
            0x80040154 or 0x80040111 or 0x800401F3 or // classe ausente, indisponível ou não registrada
            0x80004002 or 0x80004001 or               // interface ou operação não implementada
            0x80020003 or 0x80020006 or               // membro ou nome desconhecido em IDispatch
            0x8002801D or 0x80029C4A;                 // biblioteca de tipos não registrada ou indisponível

    internal async Task<string> MasterAsync(string mediaDir, string output, bool noPrompt, IsoOptions options,
        CancellationToken ct, IsoTelemetry? telemetry = null, IReadOnlyDictionary<string, string>? prepared = null)
    {
        telemetry ??= new IsoTelemetry();
        telemetry.Notify ??= message => Report("Gerar ISO", message);
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        mediaDir = ValidateMediaPath(mediaDir);
        if (!Paths.Equals(Path.GetExtension(output), ".iso") || IsInside(mediaDir, output))
            throw new ArgumentException("Escolha uma saída .iso fora da pasta da mídia.", nameof(output));
        using var source = MediaPathLease.Folder(mediaDir);
        output = Vacant(output);
        using var destination = MediaPathLease.Parent(output);
        ValidateMedia(mediaDir, allowSplit: true);
        long total = SafeFiles(mediaDir, ct).Sum(file => file.Length);
        CheckOutputSpace(output, checked(total + 64L * 1024 * 1024), total);
        var (bios, uefi) = BootFiles(mediaDir, noPrompt);
        DescribeBootFiles(mediaDir, bios, uefi, ct);
        string temp = Path.Combine(Path.GetDirectoryName(output)!, $".wf-{Guid.NewGuid():N}.iso");
        Exception? failure = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            string? hash = null;
            string? tool = null;
            if (options.Writer != IsoWriter.Oscdimg)
            {
                Report("Gerar ISO", $"IMAPI2 • UDF 1.02 • rótulo {options.Label}");
                try
                {
                    hash = await WindowsIso.WriteAsync(mediaDir, bios, uefi, temp, options,
                        n => Report("Gerar ISO", $"Gravação e SHA-256 • {n}% • {telemetry.WrittenBytes:N0} de {telemetry.ExpectedBytes:N0} bytes", n), ct,
                        telemetry.Notify, telemetry).ConfigureAwait(false);
                }
                catch (COMException ex) when (ct.IsCancellationRequested)
                {
                    throw new OperationCanceledException("Gravação pelo IMAPI2 cancelada.", ex, ct);
                }
                catch (COMException ex) when (unchecked((uint)ex.HResult) == 0xC0AAB138)
                {
                    throw new IOException("IMAPI2 não inicializou o arquivo temporário (0xC0AAB138). " +
                        "Confira o espaço livre e o acesso a TEMP e à pasta de trabalho. " +
                        "Se o ADK estiver instalado, selecione Oscdimg em Construir e tente novamente.", ex);
                }
                catch (COMException ex) when (CanUseOscdimg(options.Writer, ex, ct))
                {
                    tool = FindOscdimg() ?? throw new IOException(
                        $"IMAPI2 indisponível (0x{ex.HResult:X8}) e Oscdimg não encontrado no ADK. {ex.Message}", ex);
                    Report("Gerar ISO", $"IMAPI2 indisponível (0x{ex.HResult:X8}). Tentando Oscdimg do ADK.");
                    await Failure.RetrySharingAsync(() => DeleteTemporaryFile(temp)).ConfigureAwait(false);
                }
            }
            else
            {
                tool = FindOscdimg() ?? throw new FileNotFoundException("Oscdimg não encontrado. Instale as ferramentas de implantação do ADK ou escolha IMAPI2.");
            }
            if (tool is not null)
            {
                ct.ThrowIfCancellationRequested();
                tool = ExistingFile(tool, ".exe");
                Report("Gerar ISO", $"Oscdimg • {tool} • versão {FileVersionInfo.GetVersionInfo(tool).FileVersion} • rótulo {options.Label}");
                long started = Stopwatch.GetTimestamp();
                try { await RunOscdimgAsync(tool, mediaDir, temp, bios, uefi, options, ct).ConfigureAwait(false); }
                finally { telemetry.Record("Oscdimg", Stopwatch.GetElapsedTime(started)); }
            }
            ct.ThrowIfCancellationRequested();
            using (var check = File.OpenRead(ExistingFile(temp, ".iso")))
            {
                MediaPathLease.VerifyHandle(check.SafeFileHandle, temp);
                long install = InstallFiles(mediaDir).Sum(path => new FileInfo(path).Length);
                if (check.Length < checked(install + new FileInfo(Path.Combine(mediaDir, @"sources\boot.wim")).Length))
                    throw new InvalidDataException("A imagem de saída está incompleta.");
                VerifyBootImages(check, bios, uefi, ct);
                Report("Inicialização", "Catálogo El Torito verificado • BIOS e UEFI.", 100);
                long started = Stopwatch.GetTimestamp();
                try { UdfVerifier.Verify(check, mediaDir, message => Report("Verificar ISO", message), ct, prepared); }
                finally { telemetry.Record("UdfVerifier", Stopwatch.GetElapsedTime(started)); }
                if (hash == null)
                {
                    check.Position = 0;
                    telemetry.Bytes(check.Length, check.Length);
                    started = Stopwatch.GetTimestamp();
                    try { hash = await HashAsync(check, ct).ConfigureAwait(false); }
                    finally { telemetry.Record("SHA-256", Stopwatch.GetElapsedTime(started)); }
                }
            }
            ct.ThrowIfCancellationRequested();
            PublishFile(temp, output);
            telemetry.Writer = tool == null ? IsoWriter.Imapi2 : IsoWriter.Oscdimg;
            Report("Gerar ISO", $"Gravador usado • {telemetry.Writer} • {telemetry.WrittenBytes:N0} bytes • " +
                $"segunda tentativa por 0xC0AAB138 • {(telemetry.StashRetry ? "sim" : "não")}");
            Report("SHA-256", hash, 100);
            return hash;
        }
        catch (Exception ex) { failure = ex; throw; }
        finally
        {
            await Failure.CleanupAsync(failure, () =>
                Failure.RetrySharingAsync(() => DeleteTemporaryFile(temp))).ConfigureAwait(false);
        }
    }

    private async Task RunOscdimgAsync(string tool, string mediaDir, string temp, string bios, string uefi,
        IsoOptions options, CancellationToken ct)
    {
        // -bootdata e -yo exigem nomes sem espaços ou delimitadores.
        string parent = Path.GetDirectoryName(temp)!;
        string stage = Path.Combine(parent, $".master-{Guid.NewGuid():N}");
        CreateExclusiveDirectory(stage);
        Exception? failure = null;
        try
        {
            using var staging = MediaPathLease.Folder(stage);
            File.Copy(bios, Path.Combine(stage, "Etfsboot.com"));
            File.Copy(uefi, Path.Combine(stage, "Efisys.bin"));
            File.WriteAllLines(Path.Combine(stage, "order.txt"),
                BootOrder.Where(file => File.Exists(Path.Combine(mediaDir, file))), Encoding.ASCII);
            await ExecuteAsync(tool, IsoArguments(mediaDir, temp, options), "Gerar ISO", ct, stage).ConfigureAwait(false);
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
    internal static void ValidateBootCatalog(Stream stream) => _ = ReadBootCatalog(stream);

    // Um catálogo com checksum válido ainda pode apontar para dados errados, por
    // exemplo para o carregador com confirmação quando o usuário escolheu o outro.
    internal static void VerifyBootImages(Stream stream, string bios, string uefi, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var (legacyStart, efiStart, legacySectors, efiSectors) = ReadBootCatalog(stream);
        using var legacyParent = MediaPathLease.Parent(bios);
        using var efiParent = MediaPathLease.Parent(uefi);
        using var legacy = File.OpenRead(bios);
        using var efi = File.OpenRead(uefi);
        MediaPathLease.VerifyHandle(legacy.SafeFileHandle, bios);
        MediaPathLease.VerifyHandle(efi.SafeFileHandle, uefi);
        if (legacySectors != CheckBootLength(legacy.Length, "BIOS") || efiSectors != CheckBootLength(efi.Length, "UEFI"))
            throw new InvalidDataException("A contagem de setores do catálogo não corresponde ao tamanho dos carregadores BIOS e UEFI.");
        if (legacy.Length > stream.Length - legacyStart ||
            efi.Length > stream.Length - efiStart ||
            (legacyStart < efiStart + efi.Length && efiStart < legacyStart + legacy.Length))
            throw new InvalidDataException("As imagens de inicialização da ISO estão vazias, incompletas ou sobrepostas.");
        Compare(legacy, legacyStart, "BIOS");
        Compare(efi, efiStart, "UEFI");

        void Compare(FileStream expected, long start, string type)
        {
            stream.Position = start;
            Span<byte> source = stackalloc byte[8192];
            Span<byte> output = stackalloc byte[8192];
            while (expected.Position < expected.Length)
            {
                ct.ThrowIfCancellationRequested();
                int size = (int)Math.Min(source.Length, expected.Length - expected.Position);
                expected.ReadExactly(source[..size]);
                stream.ReadExactly(output[..size]);
                if (!source[..size].SequenceEqual(output[..size]))
                    throw new InvalidDataException($"O carregador {type} da ISO diverge da mídia selecionada.");
            }
        }
    }

    private static (long Legacy, long Efi, ushort LegacySectors, ushort EfiSectors) ReadBootCatalog(Stream stream)
    {
        const int sector = 2048;
        if (stream.Length < 19L * sector || stream.Length % sector != 0)
            throw new InvalidDataException("A ISO está truncada ou contém um setor incompleto.");
        Span<byte> data = stackalloc byte[sector];
        stream.Position = 17L * sector;
        stream.ReadExactly(data);
        if (!data.StartsWith("\0CD001\u0001EL TORITO SPECIFICATION"u8))
            throw new InvalidDataException("O descritor de inicialização El Torito está ausente.");
        long catalog = sector * (long)BinaryPrimitives.ReadUInt32LittleEndian(data[71..]);
        if (catalog < 18L * sector || catalog > stream.Length - sector)
            throw new InvalidDataException("O catálogo de inicialização aponta para uma posição inválida.");
        stream.Position = catalog;
        stream.ReadExactly(data);
        int sum = 0;
        for (int n = 0; n < 32; n += 2) sum += BinaryPrimitives.ReadUInt16LittleEndian(data[n..]);
        if (data[0] != 1 || data[1] != 0 || data[30] != 0x55 || data[31] != 0xAA || (sum & 0xFFFF) != 0)
            throw new InvalidDataException("Cabeçalho ou soma de verificação inválida no catálogo de boot.");
        if (data[64] is not (0x90 or 0x91) || data[65] != 0xEF ||
            BinaryPrimitives.ReadUInt16LittleEndian(data[66..]) != 1)
            throw new InvalidDataException("O catálogo não contém uma única entrada na seção UEFI.");
        Span<long> starts = stackalloc long[2], ends = stackalloc long[2];
        for (int i = 0; i < 2; i++)
        {
            int entry = i == 0 ? 32 : 96;
            starts[i] = BinaryPrimitives.ReadUInt32LittleEndian(data[(entry + 8)..]) * (long)sector;
            ends[i] = starts[i] + Math.Max(1, (int)BinaryPrimitives.ReadUInt16LittleEndian(data[(entry + 6)..])) * 512L;
            if (data[entry] != 0x88 || data[entry + 1] != 0 || starts[i] < 18L * sector ||
                ends[i] > stream.Length || (starts[i] <= catalog && ends[i] > catalog))
                throw new InvalidDataException("Entrada BIOS ou UEFI inconsistente no catálogo de boot.");
        }
        if (starts[0] < ends[1] && starts[1] < ends[0])
            throw new InvalidDataException("As entradas BIOS e UEFI do catálogo de boot se sobrepõem.");
        return (starts[0], starts[1], BinaryPrimitives.ReadUInt16LittleEndian(data[38..]),
            BinaryPrimitives.ReadUInt16LittleEndian(data[102..]));
    }
}
