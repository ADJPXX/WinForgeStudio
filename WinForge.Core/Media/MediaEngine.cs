using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Text.RegularExpressions;

[assembly: InternalsVisibleTo("WinForge.Tests")]

namespace WinForge.Core;

public sealed record MediaProgress(string Stage, string Message, double? Percent = null);
public sealed record Edition(int Index, string Name, string Version, string Architecture, long SizeBytes);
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

    private void Report(string stage, string message, double? percent = null)
    {
        // Um observador indisponível durante o fechamento não pode impedir a recuperação.
        try { progress?.Report(new(stage, message, percent)); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    public static void RequireAdmin()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("Abra o WinForge Studio como administrador para trabalhar com imagens offline.");
    }

    public static void CheckSpace(string path, long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!);
        long available = drive.AvailableFreeSpace;
        if (available < bytes)
            throw new IOException($"Em {drive.Name} há {available / (double)GiB:N1} GiB livres. " +
                                  $"Esta etapa precisa de pelo menos {bytes / (double)GiB:N1} GiB.");
    }

    private static string ExistingFile(string path, params string[] extensions)
    {
        path = Path.GetFullPath(path);
        if (!extensions.Contains(Path.GetExtension(path), Paths))
            throw new ArgumentException($"Formato inválido. Use {string.Join(" ou ", extensions)}.", nameof(path));
        if (!File.Exists(path)) throw new FileNotFoundException("Arquivo ausente ou inacessível.", path);
        return path;
    }

    internal static string ValidateDestination(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string name = Path.GetFileName(path);
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.EndsWith('.') || name.EndsWith(' '))
            throw new ArgumentException("Escolha um nome de destino válido, sem fluxo de dados alternativo.", nameof(path));
        if (Path.Exists(path)) throw new IOException($"O destino já existe. Selecione um caminho novo. {path}");
        return path;
    }

    private static string Vacant(string path)
    {
        path = ValidateDestination(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new ArgumentException("Destino inválido."));
        return path;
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
    public Task<string> RunAsync(string exe, IEnumerable<string> args, string stage, CancellationToken ct)
    {
        var list = args.ToArray();
        if (!Paths.Equals(exe, "reg.exe") || list is not (["load", _, _] or ["unload", _]) ||
            !Regex.IsMatch(list[1], @"\AHKLM\\WinForge_[0-9a-f]{32}\z") ||
            (list.Length == 3 && !Path.IsPathFullyQualified(list[2])))
            throw new ArgumentException("Apenas hives offline temporárias do WinForge são aceitas.");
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

    internal MountProgress? WatchMount(string[] args, string stage, CancellationToken ct, TimeProvider? clock = null) =>
        progress != null && args is ["/English", "/Mount-Image" or "/Unmount-Image", ..]
            ? new MountProgress(stage, Report, ct, clock ?? TimeProvider.System) : null;

    private async Task<string> ExecuteAsync(
        string path, string[] args, string stage, CancellationToken ct, string? workingDir = null,
        MountProcessLifetime? mountLifetime = null)
    {
        ct.ThrowIfCancellationRequested();
        RequireAdmin();
        string tool = Path.GetFileName(path);
        bool dism = Paths.Equals(tool, "dism.exe");
        bool registry = Paths.Equals(tool, "reg.exe");
        bool listing = dism && args.Any(a => a.StartsWith("/Get-", StringComparison.OrdinalIgnoreCase));
        Report(stage, registry ? "reg.exe • Registro offline" : $"{tool} {string.Join(" ", args)}", 0);
        var monitor = dism ? WatchMount(args, stage, ct) : null;
        void OnLine(string line, bool errors)
        {
            if (registry || string.IsNullOrWhiteSpace(line)) return;
            double? percent = ReadPercentage(line);
            if (monitor != null) monitor.Output(line.Trim(), percent);
            else if (percent.HasValue || errors || !listing) Report(stage, line.Trim(), percent);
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
