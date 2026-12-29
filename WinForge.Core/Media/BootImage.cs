using System.Buffers.Binary;

namespace WinForge.Core;

// "WIM Bootable" em /Get-ImageInfo pode ser No inclusive no Windows Setup.
// O campo BootIndex do contêiner MSWIM identifica a imagem usada pelo carregador.
internal static class BootImage
{
    internal static IReadOnlyList<Edition> Identify(string file, IReadOnlyList<Edition> inventory)
    {
        int index = ReadIndex(file, inventory.Count);
        if (!inventory.Select(e => e.Index).Order().SequenceEqual(Enumerable.Range(1, inventory.Count)))
            throw new InvalidDataException("Os índices informados pelo DISM não correspondem ao cabeçalho de boot.wim.");
        return inventory.Select(e => e with { WimBootable = e.Index == index }).ToArray();
    }

    internal static void RequireIndex(string file, int count, int expected)
    {
        if (expected <= 0 || ReadIndex(file, count) != expected)
            throw new InvalidDataException("O índice de inicialização de boot.wim mudou. Confira a mídia e a seleção do Windows Setup.");
    }

    private static int ReadIndex(string file, int count)
    {
        using var input = File.OpenRead(MediaEngine.ValidateMediaPath(file));
        Span<byte> header = stackalloc byte[208];
        if (input.Length < header.Length) throw new InvalidDataException("Cabeçalho de boot.wim incompleto.");
        input.ReadExactly(header);
        return Parse(header, input.Length, count);
    }

    internal static int Parse(ReadOnlySpan<byte> header, long length, int count)
    {
        if (header.Length < 208 || length < 208 || count <= 0 ||
            !header[..8].SequenceEqual("MSWIM\0\0\0"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(header[8..]) != 208 ||
            BinaryPrimitives.ReadUInt16LittleEndian(header[40..]) != 1 ||
            BinaryPrimitives.ReadUInt16LittleEndian(header[42..]) != 1 ||
            BinaryPrimitives.ReadUInt32LittleEndian(header[44..]) != count)
            throw new InvalidDataException("Cabeçalho de boot.wim inválido ou incompatível com a lista do DISM.");
        uint index = BinaryPrimitives.ReadUInt32LittleEndian(header[120..]);
        // O último byte do tamanho contém flags do recurso de metadados.
        ulong size = BinaryPrimitives.ReadUInt64LittleEndian(header[96..]) & 0x00ff_ffff_ffff_ffffUL;
        ulong offset = BinaryPrimitives.ReadUInt64LittleEndian(header[104..]);
        if (index == 0 || index > count || size == 0 || offset < 208 ||
            offset >= (ulong)length || size > (ulong)length - offset)
            throw new InvalidDataException("boot.wim não contém um índice de inicialização válido com metadados acessíveis.");
        return (int)index;
    }
}
