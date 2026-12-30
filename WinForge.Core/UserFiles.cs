using System.Text;

namespace WinForge.Core;

/// <summary>Publica arquivos do usuário somente depois de gravar e fechar a cópia no mesmo volume.</summary>
public static class UserFiles
{
    internal static void ValidatePath(string full)
    {
        StudioSession.RequireExternalPath(full);
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root) || full.AsSpan(root.Length).Contains(':'))
            throw new InvalidDataException("Selecione um arquivo comum, sem fluxo de dados alternativo.");
    }

    public static Task ExportLogAsync(string path, IReadOnlyList<string> lines, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string full = Path.GetFullPath(path);
        if (!Path.GetExtension(full).Equals(".log", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Escolha um arquivo com a extensão .log.");
        ValidatePath(full);
        return ReplaceAsync(full, async (stream, token) =>
        {
            await using var writer = new StreamWriter(stream, Encoding.UTF8, 65536, leaveOpen: true);
            foreach (var line in lines)
            {
                token.ThrowIfCancellationRequested();
                await writer.WriteLineAsync(line.AsMemory(), token).ConfigureAwait(false);
            }
        }, ct);
    }

    public static Task SaveInventoryScriptAsync(string path, CancellationToken ct)
    {
        string full = Path.GetFullPath(path);
        if (!Path.GetExtension(full).Equals(".ps1", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Escolha um arquivo novo com a extensão .ps1.");
        ValidatePath(full);
        return ReplaceAsync(full, async (stream, token) =>
        {
            using var script = typeof(UserFiles).Assembly.GetManifestResourceStream("Export-WinForgeApps.ps1")
                ?? throw new InvalidDataException("O script de inventário está ausente desta compilação.");
            await script.CopyToAsync(stream, token).ConfigureAwait(false);
        }, ct, overwrite: false);
    }

    internal static async Task ReplaceAsync(string full, Func<Stream, CancellationToken, Task> write, CancellationToken ct,
        bool overwrite = true)
    {
        ct.ThrowIfCancellationRequested();
        using var destination = MediaPathLease.ForFile(full, out string canonical);
        full = canonical;
        ValidatePath(full);
        string temp = Path.Combine(Path.GetDirectoryName(full)!, $".winforge-{Guid.NewGuid():N}.tmp");
        bool pending = false;
        Exception? failure = null;
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                pending = true;
                MediaPathLease.VerifyHandle(file.SafeFileHandle, temp);
                await write(file, ct).ConfigureAwait(false);
                await file.FlushAsync(ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, full, overwrite);
            pending = false;
        }
        catch (Exception ex) { failure = ex; throw; }
        finally
        {
            if (pending)
                await Failure.CleanupAsync(failure, () => Failure.RetrySharingAsync(() => File.Delete(temp))).ConfigureAwait(false);
        }
    }
}
