using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Text.RegularExpressions;

[assembly: InternalsVisibleTo("WinForge.Tests")]

namespace WinForge.Core;

public sealed record MediaProgress(string Stage, string Message, double? Percent = null)
{
    // Dois comandos consecutivos podem compartilhar a etapa, mas não a barra de progresso.
    public bool ResetPercent { get; init; }
}
public sealed record Edition(int Index, string Name, string Version, string Architecture, long SizeBytes)
{
    public string EditionId { get; init; } = "";
    // Lista estável de etiquetas separadas por ';'. Vazia se o DISM não confirmou a lista.
    public string Languages { get; init; } = "";
    public bool? WimBootable { get; init; }
}
public sealed record Component(string Kind, string Name, string State, bool Locked, string Technical)
{
    public bool Active => State is "Provisioned" or "Installed" or "Enabled";
}

/// <summary>As alterações de componentes só são admitidas dentro do callback de uma montagem desta instância.</summary>
public sealed partial class MediaEngine(IProgress<MediaProgress>? progress = null)
{
    private const long GiB = 1L << 30;
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private static readonly Regex Percentage = new(@"(\d{1,3}(?:[.,]\d+)?)\s*%", RegexOptions.CultureInvariant);

    private void Report(string stage, string message, double? percent = null) =>
        Report(new MediaProgress(stage, message, percent));

    private void Report(MediaProgress update)
    {
        // Um observador indisponível durante o fechamento não pode impedir a recuperação.
        try { progress?.Report(update); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    public static void RequireAdmin()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("Abra o WinForge Studio como administrador para trabalhar com imagens offline.");
    }

    public static void CheckSpace(string path, long bytes) => CheckOutputSpace(path, bytes, 0);

    internal static void CheckOutputSpace(string path, long bytes, long largestFile)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        var drive = new DriveInfo(ValidateMediaPath(path)[..3]);
        EnsureSpace(drive.Name, drive.DriveFormat, drive.AvailableFreeSpace, bytes, largestFile);
    }

    internal static void EnsureSpace(string volume, string format, long available, long bytes, long largestFile)
    {
        if (largestFile > uint.MaxValue && (Paths.Equals(format, "FAT32") || Paths.Equals(format, "FAT")))
            throw new IOException($"A estimativa por arquivo ultrapassa o limite de 4 GiB menos 1 byte de {format} em {volume}. " +
                                  "Escolha um volume NTFS ou exFAT.");
        if (available < bytes)
            throw new IOException($"Em {volume} há {available / (double)GiB:N1} GiB livres. " +
                                  $"Esta etapa precisa de pelo menos {bytes / (double)GiB:N1} GiB.");
    }

    // A extração original já ocupa espaço. Somar só as novas cópias que coexistem
    // em cada fase. O temporário da saída é publicado por renomeação no mesmo volume.
    internal static (long Workspace, long Destination, long File) BuildSpace(bool sameVolume, bool iso,
        bool serviceInstall, long archive, long media, long bootScratch, long apps, long download)
    {
        checked
        {
            long work = serviceInstall ? archive : 0;
            long mount = serviceInstall ? work + Math.Max(4 * GiB, work + GiB) : 0;
            long staged = work + (iso ? media + archive + apps : 0);
            long file = iso ? media + archive + apps + 64L * 1024 * 1024 : archive;
            long output = file + GiB;
            long peak = Math.Max(media + Math.Max(bootScratch, mount), staged + download);
            if (iso || serviceInstall) peak = Math.Max(6 * GiB, peak);
            return sameVolume ? (Math.Max(peak, staged + output), 0, file) : (peak, output, file);
        }
    }

    internal Task CheckBuildSpaceAsync(string workspace, ImageSource source, string output,
        StudioProfile profile, IReadOnlyList<Software> apps, bool serviceInstall, CancellationToken ct) =>
        Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            bool iso = Paths.Equals(Path.GetExtension(output), ".iso");
            long archive = new FileInfo(ExistingFile(source.Install, ".wim", ".esd")).Length;
            long media = 0, bootScratch = 0, installers = 0, download = 0;
            checked
            {
                foreach (string path in profile.Updates)
                {
                    ct.ThrowIfCancellationRequested();
                    archive += new FileInfo(PackagePath(path, workspace)).Length;
                }
                foreach (var driver in profile.Drivers)
                {
                    var (_, bytes) = MeasureDrivers(driver.Path, workspace, ct);
                    if (driver.Install) archive += bytes;
                    if (driver.Boot) media += bytes;
                }
                if (profile.FeatureSource is { } folder && profile.Components.Any(c => c.Enable))
                    archive += MeasureFeatures(folder, workspace, ct);
                if (iso)
                {
                    foreach (var file in SafeFiles(source.Media!, ct))
                        if (!SamePath(source.Install, file.FullName)) media += file.Length;
        if (profile.Setup.Partition || profile.Drivers.Any(d => d.Boot) || Provision.BootEdits(profile.Setup).Length != 0)
                        bootScratch = Math.Max(4 * GiB, new FileInfo(Path.Combine(source.Media!, @"sources\boot.wim")).Length + GiB);
                    foreach (var app in apps)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (Provision.Catalog.Any(c => c.Source == app.Source))
                        {
                            long reserve = app.Source.StartsWith("winget:", StringComparison.Ordinal)
                                ? Provision.WingetLimit : Provision.HttpsLimit;
                            installers += reserve;
                            download = Math.Max(download, reserve);
                        }
                        else installers += new FileInfo(ValidateMediaPath(app.Source)).Length;
                    }
                }
            }
            ct.ThrowIfCancellationRequested();
            string workRoot = ValidateMediaPath(workspace)[..3], outputRoot = ValidateDestination(output)[..3];
            var plan = BuildSpace(Paths.Equals(workRoot, outputRoot), iso, serviceInstall, archive, media,
                bootScratch, installers, download);
            void Check(string path, long bytes, long file)
            {
                if (bytes == 0) return;
                Report("Espaço", $"Pico adicional estimado em {path[..3]} • {bytes / (double)GiB:N1} GiB. " +
                    "A compressão e os downloads podem mudar o tamanho final.");
                CheckOutputSpace(path, bytes, file);
            }
            long splitReserve = iso && profile.SplitWim ? checked(archive + GiB) : 0;
            Check(workspace, checked(plan.Workspace + splitReserve), plan.Destination == 0 ? plan.File : 0);
            Check(output, plan.Destination, plan.File);
        }, ct);

    internal static string ValidateMediaPath(string path) => MediaPathLease.Validate(path);

    private static string ExistingFile(string path, params string[] extensions)
    {
        path = ValidateMediaPath(path);
        if (!extensions.Contains(Path.GetExtension(path), Paths))
            throw new ArgumentException($"Formato inválido. Use {string.Join(" ou ", extensions)}.", nameof(path));
        if (!File.Exists(path)) throw new FileNotFoundException("Arquivo ausente ou inacessível.", path);
        return path;
    }

    internal static string ValidateDestination(string path)
    {
        path = ValidateMediaPath(path);
        if (Path.GetFileName(path).Length == 0)
            throw new ArgumentException("Escolha um nome de destino válido.", nameof(path));
        if (Path.Exists(path)) throw new IOException($"O destino já existe. Selecione um caminho novo. {path}");
        return path;
    }

    private static string Vacant(string path)
    {
        path = ValidateDestination(path);
        using var parent = MediaPathLease.Parent(path, create: true);
        return ValidateDestination(path);
    }

    internal static void PublishFile(string temp, string destination)
    {
        using var parent = MediaPathLease.Parent(destination);
        temp = ValidateMediaPath(temp);
        destination = ValidateDestination(destination);
        if (!SamePath(Path.GetDirectoryName(temp)!, Path.GetDirectoryName(destination)!))
            throw new IOException("Publique o arquivo na mesma pasta do temporário verificado.");
        File.Move(temp, destination);
    }

    internal static void DeleteTemporaryFile(string temp)
    {
        using var parent = MediaPathLease.Parent(temp);
        File.Delete(ValidateMediaPath(temp));
    }

    // Usada somente para comparação, sem substituir o caminho fornecido ao sistema de arquivos.
    private static string Comparable(string value)
    {
        if (!value.StartsWith(@"\\?\", StringComparison.Ordinal) &&
            !value.StartsWith(@"\\.\", StringComparison.Ordinal)) return value;
        if (value.AsSpan(4).StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + value[8..];
        return value.Length >= 7 && char.IsAsciiLetter(value[4]) && value[5] == ':' && value[6] == '\\'
            ? value[4..] : value;
    }

    internal static bool SamePath(string first, string second) =>
        Paths.Equals(Normalize(Comparable(first)), Normalize(Comparable(second)));

    internal static bool IsInside(string root, string path)
    {
        string relative = Path.GetRelativePath(Comparable(root), Comparable(path));
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(@"..\", StringComparison.Ordinal);
    }

    // Esta porta de entrada é exclusiva para o ciclo de vida das hives temporárias.
    // Alterações DISM passam por métodos tipados, nunca por comandos importados de um perfil.
    internal Task<string> RunAsync(string exe, IEnumerable<string> args, string stage, CancellationToken ct)
    {
        var list = args.ToArray();
        if (!Paths.Equals(exe, "reg.exe") || list is not (["load", _, _] or ["unload", _]) ||
            !Regex.IsMatch(list[1], @"\AHKLM\\WinForge_[0-9a-f]{32}\z") ||
            (list.Length == 3 && !Path.IsPathFullyQualified(list[2])))
            throw new ArgumentException("Apenas hives offline temporárias do WinForge são aceitas.");
        ct.ThrowIfCancellationRequested();
        if (list.Length == 3 && !_active.Keys.Any(mount =>
            Enum.GetValues<KnowledgeBase.Hive>().Any(kind =>
                SamePath(Path.Combine(mount, OfflineRegistry.HiveFile(kind)), list[2]))))
            throw new InvalidOperationException("A hive solicitada não pertence a uma montagem ativa do WinForge.");
        return ExecuteAsync(Path.Combine(Environment.SystemDirectory, "reg.exe"), list, stage, ct);
    }

    private Task<string> DismAsync(string stage, CancellationToken ct, params string[] args) =>
        ExecuteAsync(Path.Combine(Environment.SystemDirectory, "dism.exe"), ["/English", ..args], stage, ct);

    internal static double? ReadPercentage(string line)
    {
        // A maior parte das linhas de /Get-* contém metadados, sem indicação de progresso.
        if (!line.Contains('%')) return null;
        var percent = Percentage.Match(line);
        return percent.Success && double.TryParse(percent.Groups[1].Value.Replace(',', '.'),
            NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value)
            ? Math.Clamp(value, 0, 100) : null;
    }

    internal static string CommandErrorTail(string stdout, string stderr)
    {
        // O inventário pode ter milhões de caracteres. Ler de trás para a frente
        // reserva espaço para o diagnóstico de stderr sem copiar a listagem inteira.
        const int maxLines = 8;
        int remaining = 4096;
        var lines = new List<string>(maxLines);
        void Collect(string output)
        {
            var text = output.AsSpan();
            while (remaining > 0 && lines.Count < maxLines)
            {
                text = text.TrimEnd("\r\n");
                if (text.IsEmpty) break;
                int start = Math.Max(0, text.Length - remaining);
                start += text[start..].LastIndexOfAny('\r', '\n') + 1;
                if (char.IsLowSurrogate(text[start])) start++;
                if (start == text.Length) break;
                lines.Add(text[start..].ToString());
                remaining -= text.Length - start + Environment.NewLine.Length;
                text = text[..start];
            }
        }
        Collect(stderr);
        Collect(stdout);
        lines.Reverse();
        return string.Join(Environment.NewLine, lines);
    }

    private static bool IsListing(string[] args) =>
        args.Any(a => a.StartsWith("/Get-", StringComparison.OrdinalIgnoreCase));

    internal MountProgress? WatchDism(string[] args, string stage, CancellationToken ct, TimeProvider? clock = null) =>
        progress == null ? null : new MountProgress(stage, Report, ct, clock ?? TimeProvider.System, IsListing(args));

    private async Task<string> ExecuteAsync(
        string path, string[] args, string stage, CancellationToken ct, string? workingDir = null,
        MountProcessLifetime? mountLifetime = null)
    {
        ct.ThrowIfCancellationRequested();
        RequireAdmin();
        string tool = Path.GetFileName(path);
        bool dism = Paths.Equals(tool, "dism.exe");
        bool registry = Paths.Equals(tool, "reg.exe");
        bool listing = dism && IsListing(args);
        string command = registry ? "reg.exe • Registro offline" : $"{tool} {string.Join(" ", args)}";
        Report(new MediaProgress(stage, command, dism ? null : 0) { ResetPercent = dism });
        var monitor = dism ? WatchDism(args, stage, ct) : null;
        void OnLine(string line, bool _)
        {
            if (registry || progress == null) return;
            if (monitor != null) monitor.Output(line);
            else if (!string.IsNullOrWhiteSpace(line)) Report(stage, line.Trim(), ReadPercentage(line));
        }

        // Limites também valem para operações de recuperação sem cancelamento interativo.
        bool recovery = dism && args.Any(arg => arg is "/Discard" or "/Cleanup-Wim" or "/Cleanup-Mountpoints" or "/Remount-Image");
        TimeSpan timeout = registry ? TimeSpan.FromSeconds(45) : recovery ? TimeSpan.FromMinutes(10) :
            listing ? TimeSpan.FromMinutes(15) : TimeSpan.FromHours(4);
        long started = Stopwatch.GetTimestamp();
        ProcessResult result;
        using (monitor)
            result = await ProcessRunner.RunAsync(path, args, ct, timeout, OnLine, workingDir,
                captureOutput: listing, mountLifetime: mountLifetime).ConfigureAwait(false);
        var (code, stdout, stderr) = result;
        string elapsed = $"{Stopwatch.GetElapsedTime(started).TotalSeconds:N2} s";
        if (code != 0 && !(dism && code == 3010))
        {
            string tail = CommandErrorTail(stdout, stderr);
            string error = $"{stage} • {tool} retornou {code} (0x{code:X8}) após {elapsed}. {tail}".TrimEnd();
            if (dism && args.Contains("/Get-ProvisionedAppxPackages"))
                throw new AppxQueryException(error, code);
            if (dism) throw new DismFailure(error, code);
            throw new InvalidOperationException(error);
        }
        Report(stage, $"Concluído em {elapsed}." + (code == 3010 ? " Reinicialização pendente na imagem." : ""), 100);
        return stdout;
    }
}
