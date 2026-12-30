using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace WinForge.Core;

/// <summary>Confere os caminhos críticos na UDF 1.02 gravada, sem montar nem extrair a ISO.</summary>
internal static class UdfVerifier
{
    private const int Block = 2048;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal static void Verify(Stream image, string media, Action<string> report, CancellationToken ct,
        IReadOnlyDictionary<string, string>? prepared = null)
    {
        ct.ThrowIfCancellationRequested();
        if (!image.CanRead || !image.CanSeek || image.Length < 258L * Block || image.Length % Block != 0)
            throw new InvalidDataException("ISO UDF truncada ou sem acesso aleatório.");
        var udf = new Reader(image, ct);
        var root = udf.ReadDirectory(udf.ReadRoot());
        var sources = udf.ReadDirectory(Require(root, "sources", directory: true));
        var install = MediaEngine.InstallFiles(media);
        var expected = install.Select(path => Path.GetFileName(path)).ToHashSet(Names);
        foreach (string name in sources.Keys)
            if ((Names.Equals(name, "install.wim") || Names.Equals(name, "install.esd") ||
                 name.StartsWith("install", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".swm", StringComparison.OrdinalIgnoreCase)) &&
                !expected.Contains(name))
                throw new InvalidDataException($"Arquivo de instalação inesperado na UDF. {name}");

        // Detectar também arquivos que desapareceram da pasta antes do início da gravação.
        var pending = prepared == null ? null : new Dictionary<string, string>(prepared, Names);
        byte[] buffer = new byte[1024 * 1024];
        Check(sources, "sources", "boot.wim");
        foreach (var file in install) Check(sources, "sources", Path.GetFileName(file));
        CheckFiles("", root, name => Names.Equals(name, "bootmgr") || Names.Equals(name, "bootmgr.efi") ||
            Names.Equals(name, "setup.exe") || Names.Equals(name, "autounattend.xml") || IsAnswer(name));
        CheckFiles("sources", sources, name => Names.Equals(name, "setup.exe") || IsAnswer(name));
        CheckFiles("boot", Child(root, "boot"), name => Names.Equals(name, "bcd") || Names.Equals(name, "etfsboot.com") ||
            Names.Equals(name, "boot.sdi") || Names.Equals(name, "bootfix.bin"));
        var efi = Child(root, "efi");
        CheckFiles(@"efi\boot", Child(efi, "boot"), IsEfi);
        CheckFiles(@"efi\microsoft\boot", Child(Child(efi, "microsoft"), "boot"),
            name => IsEfi(name) || Names.Equals(name, "bcd") ||
                    Names.Equals(name, "efisys.bin") || Names.Equals(name, "efisys_noprompt.bin"));

        var oem = Child(sources, "$OEM$");
        var windows = Child(oem, "$$");
        var panther = Child(windows, "Panther");
        CheckFiles(@"sources\$OEM$\$$\Panther", panther, IsAnswer);
        CheckFiles(@"sources\$OEM$\$$\Panther\Unattend", Child(panther, "Unattend"), IsAnswer);
        CheckFiles(@"sources\$OEM$\$$\Setup\Scripts", Child(Child(windows, "Setup"), "Scripts"),
            name => Names.Equals(name, "SetupComplete.cmd") || Names.Equals(name, "WinForge.json") || Names.Equals(name, "WinForge.ps1"));
        CheckFiles(@"sources\$OEM$\$1\Setup\Apps", Child(Child(Child(oem, "$1"), "Setup"), "Apps"), Provision.IsQueueFile);
        ct.ThrowIfCancellationRequested();
        if (pending is { Count: > 0 })
            throw new InvalidDataException($"Arquivo preparado ausente na UDF. {pending.Keys.First()}");

        static bool IsAnswer(string name) => Names.Equals(name, "unattend.xml");
        static bool IsEfi(string name) => name.EndsWith(".efi", StringComparison.OrdinalIgnoreCase);

        Dictionary<string, Entry> Child(Dictionary<string, Entry> parent, string name) =>
            parent.ContainsKey(name) ? udf.ReadDirectory(Require(parent, name, directory: true)) : new(Names);

        // Só nomes da origem local ou constantes podem formar caminhos no computador.
        void CheckFiles(string folder, Dictionary<string, Entry> items, Func<string, bool> matches)
        {
            ct.ThrowIfCancellationRequested();
            var path = MediaEngine.ValidateMediaPath(Path.Combine(media, folder));
            var files = new HashSet<string>(Names);
            if (Directory.Exists(path))
            {
                using var lease = MediaPathLease.Folder(path);
                foreach (var file in Directory.EnumerateFiles(path))
                {
                    ct.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(file);
                    if (matches(name)) files.Add(name);
                }
            }
            foreach (string name in items.Keys)
                if (matches(name) && !files.Contains(name))
                    throw new InvalidDataException($"Arquivo inesperado na UDF. {folder} • {name}");
            foreach (string name in files) Check(items, folder, name);
        }

        void Check(Dictionary<string, Entry> items, string folder, string name)
        {
            ct.ThrowIfCancellationRequested();
            var relative = Path.Combine(folder, name);
            var entry = udf.ReadFile(Require(items, name, directory: false), directory: false);
            var path = MediaEngine.ValidateMediaPath(Path.Combine(media, relative));
            using var lease = MediaPathLease.Parent(path);
            using var original = File.OpenRead(path);
            MediaPathLease.VerifyHandle(original.SafeFileHandle, path);
            if (original.Length == 0 || original.Length != entry.Length)
                throw new InvalidDataException($"Tamanho divergente ou vazio na UDF. {relative}");
            report($"Conferindo SHA-256 na UDF • {relative}");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            void Append(Stream input, long count)
            {
                while (count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    int size = (int)Math.Min(count, buffer.Length);
                    input.ReadExactly(buffer, 0, size);
                    hash.AppendData(buffer, 0, size);
                    count -= size;
                }
            }
            // Para a fila, comparar com os bytes preparados, mesmo que o diretório
            // tenha mudado antes do IMAPI2 ou Oscdimg. Evita reler instaladores grandes.
            byte[] digest;
            if (pending != null && pending.Remove(relative, out var saved))
                digest = Convert.FromHexString(saved);
            else
            {
                if (pending != null && (IsAnswer(name) || Names.Equals(name, "autounattend.xml") || Names.Equals(name, "SetupComplete.cmd")))
                    throw new InvalidDataException($"Automação de instalação não prevista na UDF. {relative}");
                Append(original, entry.Length);
                digest = hash.GetHashAndReset();
            }
            foreach (var extent in entry.Extents)
            {
                image.Position = extent.Offset;
                Append(image, extent.Size);
            }
            if (!digest.AsSpan().SequenceEqual(hash.GetHashAndReset()))
                throw new InvalidDataException($"SHA-256 divergente na UDF. {relative}");
            // O XML pode conter senha. O manifesto inclui argumentos e o script inclui o hash do manifesto.
            bool sensitive = name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
                Names.Equals(name, "WinForge.json") || Names.Equals(name, "WinForge.ps1");
            report(sensitive ? $"UDF • {relative} • integridade confirmada" :
                $"UDF • {relative} • SHA-256 {Convert.ToHexString(digest)}");
        }
    }

    private readonly record struct Entry(uint Location, bool Directory);
    private readonly record struct Extent(long Offset, int Size);
    private sealed record FileData(long Length, List<Extent> Extents);

    private static uint Require(Dictionary<string, Entry> items, string name, bool directory) =>
        items.TryGetValue(name, out var entry) && entry.Directory == directory ? entry.Location :
            throw new InvalidDataException($"Entrada ausente ou de tipo incorreto na UDF. {name}");

    // ECMA-167 partes 3 e 4. Os setores de volume são absolutos. A partir do
    // descritor do conjunto de arquivos, todos os blocos são relativos à partição.
    private sealed class Reader(Stream image, CancellationToken ct)
    {
        private long partition, partitionSize;
        private static ushort U16(ReadOnlySpan<byte> data, int offset) =>
            BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
        private static uint U32(ReadOnlySpan<byte> data, int offset) =>
            BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

        private static InvalidDataException Unsupported(string detail) =>
            new($"Formato UDF não suportado para conferência. {detail}");

        private byte[] Sector(long number)
        {
            ct.ThrowIfCancellationRequested();
            if (number < 0 || number >= image.Length / Block)
                throw new InvalidDataException($"Setor UDF fora da imagem. {number}");
            var data = new byte[Block];
            image.Position = number * Block;
            image.ReadExactly(data);
            return data;
        }

        private static void Tag(ReadOnlySpan<byte> data, int id, long? location = null)
        {
            int sum = 0;
            for (int i = 0; i < 16; i++)
                if (i != 4) sum += data[i];
            int count = U16(data, 10);
            if (U16(data, 0) != id || (sum & 255) != data[4] || count > data.Length - 16 ||
                (location.HasValue && U32(data, 12) != location.Value))
                throw new InvalidDataException($"Descritor UDF inválido. Tipo esperado {id}, bloco {location ?? U32(data, 12)}.");
            ushort crc = 0;
            foreach (byte value in data.Slice(16, count))
            {
                crc ^= (ushort)(value << 8);
                for (int i = 0; i < 8; i++)
                    crc = (ushort)((crc << 1) ^ ((crc & 0x8000) == 0 ? 0 : 0x1021));
            }
            if (crc != U16(data, 8))
                throw new InvalidDataException($"CRC inválido no descritor UDF {id}, bloco {U32(data, 12)}.");
        }

        internal uint ReadRoot()
        {
            if (!Enumerable.Range(16, 16).Any(i => Sector(i).AsSpan(1, 5).SequenceEqual("NSR02"u8)))
                throw Unsupported("Assinatura NSR02 da UDF 1.02 ausente.");
            var anchor = Sector(256);
            Tag(anchor, 2, 256);
            long last = image.Length / Block - 1;
            var backup = Sector(last);
            if (U16(backup, 0) != 2 && last - 256 > 256)
            {
                last -= 256;
                backup = Sector(last);
            }
            Tag(backup, 2, last);
            if (!anchor.AsSpan(16, 16).SequenceEqual(backup.AsSpan(16, 16)))
                throw new InvalidDataException("As âncoras UDF divergem.");

            long reserveLength = U32(anchor, 24), reserveStart = U32(anchor, 28);
            if (reserveLength % Block != 0 || reserveLength > 0 && reserveStart + reserveLength / Block > image.Length / Block)
                throw new InvalidDataException("Sequência de reserva UDF truncada.");
            long length = U32(anchor, 16), start = U32(anchor, 20);
            if (length is 0 or > 256 * Block || length % Block != 0 || start + length / Block > image.Length / Block)
                throw new InvalidDataException("Sequência de descritores UDF inválida.");
            byte[]? physical = null, logical = null;
            bool terminated = false;
            for (long i = start; i < start + length / Block; i++)
            {
                var descriptor = Sector(i);
                int id = U16(descriptor, 0);
                Tag(descriptor, id, i);
                if (id == 8) { terminated = true; break; }
                switch (id)
                {
                    case 1 or 4 or 7: break;
                    case 5 when physical is null: physical = descriptor; break;
                    case 6 when logical is null: logical = descriptor; break;
                    default: throw Unsupported($"Descritor de volume {id} desconhecido ou repetido.");
                }
            }
            if (!terminated || physical is null || logical is null)
                throw new InvalidDataException("Descritores de volume UDF incompletos.");
            if (U32(logical, 212) != Block || U16(logical, 240) != 0x102 ||
                U32(logical, 268) != 1 || U32(logical, 264) != 6 || logical[440] != 1 || logical[441] != 6)
                throw Unsupported("Esperada UDF 1.02 com uma partição física e blocos de 2048 bytes.");
            partition = U32(physical, 188);
            partitionSize = U32(physical, 192);
            if (U16(logical, 444) != U16(physical, 22) || partition + partitionSize > image.Length / Block)
                throw new InvalidDataException("Mapa ou tamanho da partição UDF inválido.");
            uint fileSet = Reference(logical, 248);
            var descriptorSet = Sector(partition + fileSet);
            Tag(descriptorSet, 256, fileSet);
            return Reference(descriptorSet, 400);
        }

        private long Position(uint location, long length)
        {
            if (length <= 0 || length > (partitionSize - location) * Block)
                throw new InvalidDataException($"Extensão fora da partição UDF. Bloco {location}.");
            return (partition + location) * Block;
        }

        private uint Reference(ReadOnlySpan<byte> data, int offset)
        {
            uint length = U32(data, offset), location = U32(data, offset + 4);
            if (length < Block || length >> 30 != 0 || U16(data, offset + 8) != 0)
                throw new InvalidDataException("Referência de bloco UDF inválida.");
            Position(location, length);
            return location;
        }

        internal FileData ReadFile(uint location, bool directory)
        {
            var data = Sector(partition + location);
            Tag(data, 261, location);
            if (data[27] != (directory ? 4 : 5))
                throw new InvalidDataException($"Tipo de entrada UDF incoerente. Bloco {location}.");
            long length = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(56));
            long offset = 176L + U32(data, 168), size = U32(data, 172);
            if (length <= 0 || length > partitionSize * Block || offset + size > Block)
                throw new InvalidDataException($"Tamanho de entrada UDF inválido. Bloco {location}.");

            // Dados embutidos (arquivos pequenos) ou descritores curtos/longos.
            int format = U16(data, 34) & 7;
            if (format == 3 && size == length)
                return new(length, [new(Position(location, Block) + offset, (int)size)]);
            if (format is not (0 or 1)) throw Unsupported($"Tipo de alocação {format}.");
            int step = format == 0 ? 8 : 16;
            if (size % step != 0)
                throw new InvalidDataException("Lista de extensões UDF incompleta.");
            var extents = new List<Extent>();
            long remaining = length;
            for (int i = (int)offset; i < offset + size; i += step)
            {
                uint count = U32(data, i);
                if (count >> 30 != 0 || format == 1 && U16(data, i + 8) != 0)
                    throw Unsupported("Extensão esparsa, encadeada ou em outra partição.");
                if (count == 0 || count > remaining || count < remaining && count % Block != 0)
                    throw new InvalidDataException($"Extensão UDF inconsistente. Bloco {location}.");
                extents.Add(new(Position(U32(data, i + 4), count), (int)count));
                remaining -= count;
            }
            if (remaining != 0) throw new InvalidDataException($"Arquivo UDF incompleto. Bloco {location}.");
            return new(length, extents);
        }

        internal Dictionary<string, Entry> ReadDirectory(uint location)
        {
            var directory = ReadFile(location, directory: true);
            if (directory.Length > 4 * 1024 * 1024) throw Unsupported("Diretório acima de 4 MiB.");
            // Um identificador pode atravessar uma fronteira de setor.
            byte[] data = new byte[(int)directory.Length];
            int position = 0;
            foreach (var extent in directory.Extents)
            {
                ct.ThrowIfCancellationRequested();
                image.Position = extent.Offset;
                image.ReadExactly(data, position, extent.Size);
                position += extent.Size;
            }
            var result = new Dictionary<string, Entry>(Names);
            for (int i = 0; i < data.Length;)
            {
                ct.ThrowIfCancellationRequested();
                var fid = data.AsSpan(i);
                if (fid.Length < 38) throw new InvalidDataException("Identificador UDF truncado.");
                int start = 38 + U16(fid, 36), count = fid[19], size = (start + count + 3) & ~3;
                if (size > fid.Length) throw new InvalidDataException("Nome de arquivo UDF truncado.");
                Tag(fid[..size], 257);
                i += size;
                if ((fid[18] & 12) != 0) continue; // Apagado ou referência ao pai.
                if (count < 2) throw new InvalidDataException("Nome de arquivo UDF vazio.");
                var encoded = fid.Slice(start + 1, count - 1);
                var name = fid[start] switch
                {
                    8 => Encoding.Latin1.GetString(encoded),
                    16 when encoded.Length % 2 == 0 => Encoding.BigEndianUnicode.GetString(encoded),
                    _ => throw Unsupported("Nome fora do formato OSTA Compressed Unicode.")
                };
                if (!result.TryAdd(name, new(Reference(fid, 20), (fid[18] & 2) != 0)))
                    throw new InvalidDataException($"Entrada UDF ambígua. {name}");
            }
            return result;
        }
    }
}
