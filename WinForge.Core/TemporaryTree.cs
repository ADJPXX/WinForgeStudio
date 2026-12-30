namespace WinForge.Core;

/// <summary>Exclui exclusivamente cópias temporárias, sem seguir links nem atravessar montagens.</summary>
internal static class TemporaryTree
{
    internal static bool Exists(string path)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
        MediaPathLease.CheckEntry(path, attributes);
        if (!attributes.HasFlag(FileAttributes.Directory))
            throw new IOException("Um arquivo substituiu a pasta temporária. " + path);
        return true;
    }

    internal static void Delete(string parent, string target, bool workspace = false)
    {
        parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        if (!string.Equals(Path.GetDirectoryName(target), parent, StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(target).StartsWith("mount-", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Destino fora da área temporária autorizada.");
        if (!Exists(target)) return;
        if (File.GetAttributes(parent).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("A pasta de trabalho foi redirecionada.");
        using (var lease = workspace ? WimMountManager.Acquire(target) : null)
        {
            if (workspace && StudioSession.HasMount(target))
                throw new IOException("A sessão ainda contém uma montagem ou hive pendente.");
            var pending = new Stack<(string path, bool visited)>();
            pending.Push((target, false));
            while (pending.TryPop(out var item))
            {
                if (File.GetAttributes(item.path).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Pasta redirecionada no espaço temporário. " + item.path);
                if (item.visited)
                {
                    if (item.path != target) Directory.Delete(item.path, recursive: false);
                    continue;
                }
                pending.Push((item.path, true));
                foreach (string path in Directory.GetFileSystemEntries(item.path))
                {
                    var attributes = File.GetAttributes(path);
                    if (attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException("Link no espaço temporário. " + path);
                    if (workspace && item.path == target)
                    {
                        string name = Path.GetFileName(path);
                        if (name.Equals(".winforge", StringComparison.OrdinalIgnoreCase)) continue;
                        if (name.StartsWith("mount-", StringComparison.OrdinalIgnoreCase))
                            throw new IOException("A pasta de montagem foi preservada para recuperação.");
                    }
                    if (attributes.HasFlag(FileAttributes.Directory)) pending.Push((path, false));
                    else if (attributes.HasFlag(FileAttributes.ReadOnly))
                    {
                        // Limpar o atributo pelo nome também alteraria os demais hard links.
                        using var entry = new ResidueEntry(path, delete: true);
                        entry.Delete();
                    }
                    else File.Delete(path);
                }
            }
        }

        string marker = Path.Combine(target, ".winforge");
        if (workspace) File.Delete(marker);
        try { Directory.Delete(target, recursive: false); }
        catch (IOException) when (workspace && Directory.Exists(target))
        {
            // A última remoção também pode sofrer uma violação de compartilhamento.
            if (!File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint) && !File.Exists(marker))
            {
                using var restore = File.Open(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                restore.Write(System.Text.Encoding.ASCII.GetBytes(Path.GetFileName(target)));
                restore.Flush(flushToDisk: true);
            }
            throw;
        }
    }
}

