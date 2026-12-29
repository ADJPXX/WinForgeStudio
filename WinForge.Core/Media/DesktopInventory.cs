using System.Buffers.Binary;
using System.Text;
using WinForge.KnowledgeBase;

namespace WinForge.Core;

/// <summary>Registro de software tradicional da imagem. A presença da chave não prova que o binário funciona.</summary>
public sealed record DesktopApp(string Name, string Publisher, string Version, string Key);

internal static partial class DesktopInventory
{
    private const string Uninstall = @"Microsoft\Windows\CurrentVersion\Uninstall";

    internal static IReadOnlyList<DesktopApp> Read(string mount, List<string> warnings, CancellationToken ct)
    {
        List<DesktopApp> apps = [];
        ReadHive(Hive.Software, "SOFTWARE", "");
        ReadHive(Hive.User, @"Users\Default\NTUSER.DAT", @"Software\");
        ct.ThrowIfCancellationRequested();
        return apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

        void ReadHive(Hive hive, string origin, string prefix)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var path = OfflineRegistry.VerifiedPath(mount, OfflineRegistry.HiveFile(hive));
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.RandomAccess);
                var reader = new HiveReader(file, ct);
                var root = reader.Root();
                foreach (var branch in new[] { prefix + Uninstall, prefix + @"WOW6432Node\" + Uninstall })
                {
                    try
                    {
                        int damaged = reader.Scan(root, origin, branch, apps);
                        if (damaged > 0)
                            warnings.Add($@"Leitura parcial de {origin}\{branch}. Dados inválidos em {damaged} entrada(s).");
                    }
                    catch (InvalidDataException ex)
                    {
                        warnings.Add($@"Leitura parcial de {origin}\{branch}. {ex.Message}");
                    }
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                System.Diagnostics.Trace.TraceInformation("Hive opcional ausente ao consultar programas. {0}", ex.Message);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                warnings.Add($"Falha ao consultar os programas de desktop na hive {origin} da imagem. {ex.Message}");
            }
        }
    }

    // RegLoadAppKey exige permissões uniformes na hive, o que não é garantido em SOFTWARE.
    // Acesso direto e limitado às células REGF de interesse. Nenhuma montagem ou escrita,
    // recuperação de logs, resolução de links ou expansão de variáveis da máquina atual.
    // Formato: https://github.com/libyal/libregf/tree/main/documentation (REGF, capítulos 2 a 4).
    private sealed partial class HiveReader(FileStream file, CancellationToken ct)
    {
        private const int Base = 4096;
        private int size;
        private int remainingBytes = 32 * 1024 * 1024;
        private int remainingCells = 150_000;

        private static void Require(bool condition)
        {
            if (!condition) throw new InvalidDataException("Estrutura da hive inválida ou fora dos limites de leitura.");
        }

        private static int Int(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);
        private static int Short(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);

        internal byte[] Root()
        {
            Span<byte> header = stackalloc byte[512];
            file.ReadExactly(header);
            size = Int(header, 40);
            Require(header.StartsWith("regf"u8) && Int(header, 20) == 1 && Int(header, 24) >= 2 &&
                Int(header, 28) == 0 && size >= Base && size <= file.Length - Base);
            if (Int(header, 4) != Int(header, 8))
                throw new InvalidDataException("A hive tem transações pendentes. Os arquivos de recuperação foram preservados.");
            Span<byte> signature = stackalloc byte[4];
            file.Position = Base;
            file.ReadExactly(signature);
            Require(signature.SequenceEqual("hbin"u8));
            return Node(Int(header, 36));
        }

        // Offsets relativos à primeira página hbin. Tamanho negativo indica uma célula alocada.
        private byte[] Cell(int offset, int min)
        {
            ct.ThrowIfCancellationRequested();
            Require(--remainingCells >= 0 && offset >= 32 && offset <= size - 8 && offset % 8 == 0);
            file.Position = Base + (long)offset;
            Span<byte> length = stackalloc byte[4];
            file.ReadExactly(length);
            long span = -(long)Int(length, 0);
            Require(span >= 4 + min && span <= size - offset && span % 8 == 0 && span <= 524_288);
            remainingBytes -= (int)span;
            Require(remainingBytes >= 0);
            var bytes = new byte[(int)span - 4];
            file.ReadExactly(bytes);
            return bytes;
        }

        private byte[] Node(int offset)
        {
            var node = Cell(offset, 76);
            Require(node.AsSpan().StartsWith("nk"u8));
            return node;
        }

        private static string Name(byte[] cell, int start, int length, bool compact)
        {
            Require(length <= cell.Length - start && (compact || length % 2 == 0));
            return (compact ? Encoding.Latin1 : Encoding.Unicode).GetString(cell, start, length);
        }

        // Um índice ri aponta apenas para folhas lf, lh ou li. A profundidade é limitada a dois níveis.
        private void Children(int index, List<int> children, int count, bool allowRoot)
        {
            var list = Cell(index, 4);
            int length = Short(list, 2);
            bool root = list.AsSpan().StartsWith("ri"u8);
            bool hashed = list.AsSpan().StartsWith("lh"u8) || list.AsSpan().StartsWith("lf"u8);
            int stride = hashed ? 8 : 4;
            Require((hashed || list.AsSpan().StartsWith("li"u8) || (root && allowRoot)) &&
                length > 0 && length <= (list.Length - 4) / stride && length <= count - children.Count);
            for (int i = 0; i < length; i++)
            {
                int child = Int(list, 4 + stride * i);
                if (root) Children(child, children, count, false);
                else children.Add(child);
            }
        }

        private IEnumerable<(string Name, byte[] Node)> Subkeys(byte[] node)
        {
            int count = Int(node, 20);
            if (count == 0) yield break;
            Require(count > 0 && count <= 32_768);
            var offsets = new List<int>(count);
            Children(Int(node, 28), offsets, count, true);
            Require(offsets.Count == count);
            foreach (int offset in offsets)
            {
                var child = Node(offset);
                if ((Short(child, 2) & 0x12) != 0) continue; // Link simbólico ou ponto de montagem.
                var name = Name(child, 76, Short(child, 72), (Short(child, 2) & 32) != 0);
                Require(name.Length is > 0 and <= 255 && !name.Contains('\\') && !name.Any(char.IsControl));
                yield return (name, child);
            }
        }

        internal int Scan(byte[] root, string origin, string branch, List<DesktopApp> apps)
        {
            var key = root;
            foreach (string part in branch.Split('\\'))
            {
                key = Subkeys(key).FirstOrDefault(k => part.Equals(k.Name, StringComparison.OrdinalIgnoreCase)).Node;
                if (key is null) return 0;
            }
            int damaged = 0;
            foreach (var (subkey, product) in Subkeys(key))
            {
                try
                {
                    var (app, incomplete) = ReadProduct(product, $@"{origin}\{branch}\{subkey}");
                    if (app != null) apps.Add(app);
                    if (incomplete) damaged++;
                }
                catch (InvalidDataException) when (remainingCells >= 0 && remainingBytes >= 0)
                {
                    // Uma lista de valores corrompida não invalida os demais produtos.
                    damaged++;
                }
            }
            return damaged;
        }

        private (DesktopApp? App, bool Incomplete) ReadProduct(byte[] product, string path)
        {
            int count = Int(product, 36);
            if (count == 0) return (null, false);
            Require(count > 0 && count <= 4096);
            var offsets = Cell(Int(product, 40), count * 4);
            string name = "", publisher = "", version = "";
            bool incomplete = false;
            for (int i = 0; i < count; i++)
            {
                try
                {
                    var value = Cell(Int(offsets, i * 4), 20);
                    Require(value.AsSpan().StartsWith("vk"u8));
                    if (Int(value, 12) is not (1 or 2)) continue; // REG_SZ ou REG_EXPAND_SZ.
                    switch (Name(value, 20, Short(value, 2), (Short(value, 16) & 1) != 0).ToUpperInvariant())
                    {
                        case "DISPLAYNAME": name = Text(value); break;
                        case "PUBLISHER": publisher = Text(value); break;
                        case "DISPLAYVERSION": version = Text(value); break;
                    }
                }
                catch (InvalidDataException) when (remainingCells >= 0 && remainingBytes >= 0)
                {
                    // Preserve um DisplayName válido mesmo se a versão ou o fornecedor falhar.
                    incomplete = true;
                }
            }
            return (name.Length > 0 ? new DesktopApp(name, publisher, version, path) : null, incomplete);
        }

        private string Text(byte[] value)
        {
            int sizeField = Int(value, 4);
            int length = sizeField & int.MaxValue;
            if (length == 0) return "";
            Require(length % 2 == 0 && length <= (sizeField < 0 ? 4 : 16_344));
            // O bit mais alto indica que os próprios quatro bytes do ponteiro contêm o valor.
            var data = sizeField < 0 ? value.AsSpan(8, length) : Cell(Int(value, 8), length).AsSpan(0, length);
            string text = Encoding.Unicode.GetString(data).TrimEnd('\0').Trim();
            return text.Any(char.IsControl) ? "" : text;
        }
    }
}
