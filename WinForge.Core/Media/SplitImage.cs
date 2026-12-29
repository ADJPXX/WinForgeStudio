using System.Buffers.Binary;

namespace WinForge.Core;

public sealed partial class MediaEngine
{
    internal static void CheckSplitSelection(bool split, bool iso, bool esd)
    {
        if (split && (!iso || esd))
            throw new InvalidDataException("A divisão para FAT32 exige a saída ISO e a compressão ESD desmarcada.");
    }

    // A divisão só recebe a árvore DVD da tentativa privada de construção.
    internal async Task PrepareFat32Async(string attempt, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string media = Path.Combine(attempt, "DVD");
        using var lease = MediaPathLease.Folder(Path.Combine(media, "sources"));
        string wim = ValidateMediaPath(Path.Combine(media, "sources", "install.wim"));
        long bytes = new FileInfo(wim).Length;
        if (bytes > uint.MaxValue)
        {
            CheckOutputSpace(attempt, checked(bytes + GiB), bytes);
            string source = Vacant(Path.Combine(attempt, "split-source.wim"));
            string target = Vacant(Path.ChangeExtension(wim, ".swm"));
            // A origem permanece fora da árvore que entrará na ISO até a limpeza da tentativa.
            File.Move(wim, source);
            await DismAsync("Dividir WIM para FAT32", ct, "/Split-Image", "/ImageFile:" + source,
                "/SWMFile:" + target, "/FileSize:3800", "/CheckIntegrity").ConfigureAwait(false);
            var segments = InstallFiles(media);
            VerifySegments(segments, ct);
            Report("FAT32", $"{segments.Length} segmentos SWM conferidos. A ISO deve ser extraída para o pendrive.");
        }
        else Report("FAT32", "O install.wim já cabe em FAT32. A divisão foi dispensada.");
        // O DISM pode ultrapassar o tamanho solicitado ao armazenar um recurso indivisível.
        foreach (var file in SafeFiles(media, ct))
            if (file.Length > uint.MaxValue)
                throw new InvalidDataException($"O arquivo {file.Name} ainda excede o limite do FAT32. Use mídia sem divisão em outro sistema de arquivos.");
    }

    internal static void VerifySegments(IReadOnlyList<string> files, CancellationToken ct)
    {
        if (files.Count is < 2 or > ushort.MaxValue)
            throw new InvalidDataException("Conjunto de segmentos SWM incompleto.");
        Guid image = Guid.Empty;
        Span<byte> header = stackalloc byte[208];
        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            using var file = File.OpenRead(ValidateMediaPath(files[i]));
            if (file.Length is <= 208 or > uint.MaxValue)
                throw new InvalidDataException($"Tamanho inválido no segmento {i + 1}.");
            file.ReadExactly(header);
            var id = new Guid(header.Slice(24, 16));
            if (i == 0) image = id;
            if (!header[..8].SequenceEqual("MSWIM\0\0\0"u8) ||
                BinaryPrimitives.ReadUInt32LittleEndian(header[8..]) != header.Length ||
                image == Guid.Empty || image != id ||
                BinaryPrimitives.ReadUInt16LittleEndian(header[40..]) != i + 1 ||
                BinaryPrimitives.ReadUInt16LittleEndian(header[42..]) != files.Count)
                throw new InvalidDataException($"O segmento SWM {i + 1} não pertence à sequência da imagem.");
        }
    }
}
