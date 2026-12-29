using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace WinForge.Core;

internal sealed record ResidueSnapshot(long Bytes, string Fingerprint)
{
    internal int Count { get; init; }
}

/// <summary>Conserva apenas os ancestrais da entrada atual. Na exclusão, grava uma
/// prova privada fora do resíduo e compara toda a árvore após a segunda consulta
/// DISM. Cada objeto é identificado novamente pelo handle que receberá a disposição.</summary>
internal sealed class ResidueTree : IDisposable
{
    internal const int MaxEntries = 4_000_000;
    private const int MaxDepth = 256;
    private const long MaxManifestBytes = 2L << 30;

    // Tamanho do nome (zero fecha uma pasta), UTF-16, volume, ID de 128 bits,
    // criação, escrita, tamanho e atributos. Cada registro cabe em um único buffer.
    private const int Fields = 6 * sizeof(ulong) + sizeof(uint);
    private const int MaxRecord = sizeof(ushort) + 255 * sizeof(char) + Fields;
    private readonly byte[] current = new byte[MaxRecord], approved = new byte[MaxRecord];
    private ResidueEntry? root;
    private MediaPathLease? parent;
    private FileStream? manifest;
    private ResidueSnapshot? snapshot;

    private static IOException Changed() =>
        new("A pasta isolada mudou. Atualize a lista de resíduos antes de confirmar.");

    private static IOException Limit(int count, string maximum) =>
        new($"Inspeção interrompida após {count:N0} entradas lidas. Limite de {maximum}. A pasta foi preservada.");

    internal ResidueSnapshot Inspect(string path, ResidueOrigin? origin, bool delete, CancellationToken ct,
        int maxEntries = MaxEntries, Action<int, long>? progress = null)
    {
        ct.ThrowIfCancellationRequested();
        if (root != null) throw new InvalidOperationException("Já existe uma inspeção pendente.");
        if (delete && origin == null) throw new IOException("Falta a procedência do resíduo.");
        if (maxEntries is <= 0 or > MaxEntries) throw new ArgumentOutOfRangeException(nameof(maxEntries));
        try
        {
            parent = MediaPathLease.Parent(path);
            root = new ResidueEntry(path, delete);
            if (!root.Directory || origin != null &&
                (root.Identity != origin.Identity || origin.Folder != Path.GetFileName(path)))
                throw new IOException("A pasta isolada foi substituída. Identidade física divergente.");

            if (delete)
            {
                string file = Path.Combine(Path.GetDirectoryName(path)!, $".residue-{Guid.NewGuid():N}.tmp");
                manifest = new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                    64 * 1024, FileOptions.DeleteOnClose | FileOptions.SequentialScan);
            }
            snapshot = Scan(root, maxEntries, verify: false, ct, progress);
            return snapshot;
        }
        finally
        {
            // Nunca manter handles entre a listagem na UI e a confirmação.
            if (!delete || snapshot == null) Dispose();
        }
    }

    private ResidueSnapshot Scan(ResidueEntry top, int maxEntries, bool verify, CancellationToken ct,
        Action<int, long>? progress)
    {
        long bytes = 0, encoded = 0;
        int count = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        progress?.Invoke(0, 0);
        Visit(top, 1);
        if (verify && manifest!.Position != manifest.Length) throw Changed();
        progress?.Invoke(count, bytes);
        ct.ThrowIfCancellationRequested();
        return new(bytes, Convert.ToHexString(hash.GetHashAndReset())) { Count = count };

        void Append(int length)
        {
            encoded += length;
            if (encoded > MaxManifestBytes) throw Limit(count, $"{MaxManifestBytes:N0} bytes de manifesto");
            var record = current.AsSpan(0, length);
            hash.AppendData(record);
            if (manifest == null) return;
            if (verify)
            {
                manifest.ReadExactly(approved.AsSpan(0, length));
                if (!record.SequenceEqual(approved.AsSpan(0, length))) throw Changed();
            }
            else manifest.Write(record);
        }

        void Visit(ResidueEntry item, int depth)
        {
            ct.ThrowIfCancellationRequested();
            Append(Encode(item));
            bytes = checked(bytes + item.Length);
            if (++count % 512 == 0) progress?.Invoke(count, bytes);
            if (!item.Directory) return;

            // A ordem retornada pelo volume faz parte da prova. Se mudar, a
            // confirmação é invalidada. Não ordenar todos os nomes em memória.
            foreach (string child in Directory.EnumerateFileSystemEntries(item.Path))
            {
                ct.ThrowIfCancellationRequested();
                if (count >= maxEntries) throw Limit(count, $"{maxEntries:N0} entradas");
                if (depth >= MaxDepth) throw Limit(count, $"{MaxDepth:N0} níveis de pastas");
                CheckName(Path.GetFileName(child));
                using var entry = new ResidueEntry(child, delete: manifest != null);
                Visit(entry, depth + 1);
            }
            item.RequireUnchanged();
            BinaryPrimitives.WriteUInt16LittleEndian(current, 0);
            Append(sizeof(ushort));
        }
    }

    private static void CheckName(string name)
    {
        if (!MediaPathLease.ValidName(name))
            throw new IOException("Nome inválido na pasta isolada. " + name);
        if (name.Equals(WimMountManager.JournalName, StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("mount-", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith(".wf-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith(".hive-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Há um diário, marcador de hive ou pasta de montagem no resíduo. " + name);
    }

    private int Encode(ResidueEntry item)
    {
        var name = Path.GetFileName(item.Path.AsSpan());
        if (name.Length is 0 or > 255) throw Changed();
        BinaryPrimitives.WriteUInt16LittleEndian(current, (ushort)name.Length);
        var buffer = current.AsSpan(sizeof(ushort));
        var text = MemoryMarshal.AsBytes(name);
        text.CopyTo(buffer);
        buffer = buffer[text.Length..];
        BinaryPrimitives.WriteUInt64LittleEndian(buffer, item.Identity.Volume);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer[8..], item.Identity.Low);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer[16..], item.Identity.High);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer[24..], item.Created);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer[32..], item.Written);
        BinaryPrimitives.WriteInt64LittleEndian(buffer[40..], item.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer[48..], (uint)item.Attributes);
        return sizeof(ushort) + text.Length + Fields;
    }

    internal static void RequireNoMarkers(string folder)
    {
        WimMountManager.EnsureUnloaded(folder);
        if (WimMountManager.HasPending(folder) || Directory.EnumerateFileSystemEntries(folder, "mount-*").Any())
            throw new IOException("Há uma montagem ou um diário pendente. Use Limpar agora antes de excluir resíduos.");
    }

    internal void Delete(CancellationToken ct, Action<int, long>? progress = null, Action<int, long>? verifying = null)
    {
        if (root == null || manifest == null || snapshot == null)
            throw new InvalidOperationException("Falta uma inspeção completa para exclusão.");
        var confirmed = snapshot;
        snapshot = null;
        ct.ThrowIfCancellationRequested();
        manifest.Position = 0;
        // Antes de remover a primeira entrada, inclusive se só a última mudou.
        if (Scan(root, MaxEntries, verify: true, ct, verifying) != confirmed) throw Changed();
        manifest.Position = 0;
        progress?.Invoke(0, 0);
        ct.ThrowIfCancellationRequested();
        int count = 0;
        long bytes = 0;
        if (NextName() != Path.GetFileName(root.Path)) throw Changed();
        root.RequireUnchanged();
        Remove(root, 1);
        if (count != confirmed.Count || bytes != confirmed.Bytes || manifest.Position != manifest.Length)
            throw Changed();
        progress?.Invoke(count, bytes);
        try { _ = File.GetAttributes(root.Path); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        throw new IOException("A pasta isolada permanece em uso. Atualize a lista de resíduos.");

        string? NextName()
        {
            manifest.ReadExactly(approved.AsSpan(0, sizeof(ushort)));
            int chars = BinaryPrimitives.ReadUInt16LittleEndian(approved);
            if (chars == 0) return null;
            if (chars > 255) throw Changed();
            var buffer = approved.AsSpan(sizeof(ushort), chars * sizeof(char) + Fields);
            manifest.ReadExactly(buffer);
            return new string(MemoryMarshal.Cast<byte, char>(buffer[..(chars * sizeof(char))]));
        }

        void Remove(ResidueEntry item, int depth)
        {
            ct.ThrowIfCancellationRequested();
            int length = Encode(item);
            if (!current.AsSpan(0, length).SequenceEqual(approved.AsSpan(0, length))) throw Changed();
            if (item.Directory)
            {
                while (NextName() is { } name)
                {
                    ct.ThrowIfCancellationRequested();
                    if (depth >= MaxDepth) throw Changed();
                    CheckName(name);
                    using var child = new ResidueEntry(Path.Combine(item.Path, name), delete: true);
                    Remove(child, depth + 1);
                }
            }
            // Uma nova entrada não autorizada impede a remoção não recursiva do pai.
            ct.ThrowIfCancellationRequested();
            item.Delete();
            bytes += item.Length;
            if (++count % 512 == 0) progress?.Invoke(count, bytes);
        }
    }

    public void Dispose()
    {
        try { manifest?.Dispose(); }
        finally
        {
            root?.Dispose();
            parent?.Dispose();
            manifest = null;
            root = null;
            parent = null;
            snapshot = null;
        }
    }
}
