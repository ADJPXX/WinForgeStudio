using System.Buffers.Binary;
using System.Text;
using WinForge.KnowledgeBase;

namespace WinForge.Core;

// A prévia reutiliza o leitor limitado de hives. Nunca faz reg load e não expande
// variáveis usando o ambiente do computador onde o WinForge está aberto.
internal static partial class DesktopInventory
{
    internal static IEnumerable<string> Compare(string mount, IEnumerable<Edit> changes, CancellationToken ct)
    {
        foreach (var group in changes.GroupBy(e => e.Hive))
        {
            ct.ThrowIfCancellationRequested();
            string path = OfflineRegistry.VerifiedPath(mount, OfflineRegistry.HiveFile(group.Key));
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.RandomAccess);
            var reader = new HiveReader(stream, ct);
            var root = reader.Root();
            int set = group.Key == Hive.System ? WindowsHiveAccess.SelectControlSet(
                reader.Value(root, "Select", "Default"), reader.Value(root, "Select", "Current")) : 0;
            foreach (var change in group)
            {
                ct.ThrowIfCancellationRequested();
                string key = OfflineRegistry.ResolveKey(change, set);
                var old = reader.Value(root, key, change.Name);
                string before = old switch
                {
                    null => "ausente",
                    int d => $"REG_DWORD {d} (0x{d:X8})",
                    long q => $"REG_QWORD {q}",
                    _ => old.ToString()!
                };
                yield return (change with { Key = key }).Describe() + "\n   Antes • " + before;
            }
        }
    }

    private sealed partial class HiveReader
    {
        private readonly Dictionary<byte[], Dictionary<string, byte[]>> branches = [];

        internal object? Value(byte[] root, string key, string name)
        {
            var node = root;
            foreach (var part in key.Split('\\'))
            {
                if (!branches.TryGetValue(node, out var children))
                {
                    children = new(StringComparer.OrdinalIgnoreCase);
                    foreach (var child in Subkeys(node)) Require(children.TryAdd(child.Name, child.Node));
                    branches.Add(node, children);
                }
                if (!children.TryGetValue(part, out node)) return null;
            }
            int count = Int(node, 36);
            if (count == 0) return null;
            Require(count is > 0 and <= 4096);
            var offsets = Cell(Int(node, 40), count * 4);
            for (int i = 0; i < count; i++)
            {
                var cell = Cell(Int(offsets, i * 4), 20);
                Require(cell.AsSpan().StartsWith("vk"u8));
                string current = Name(cell, 20, Short(cell, 2), (Short(cell, 16) & 1) != 0);
                if (!current.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                int field = Int(cell, 4), length = field & int.MaxValue;
                if (length > 16_344) return $"valor de {length} bytes, não exibido";
                Require(field >= 0 || length <= 4);
                ReadOnlySpan<byte> raw = length == 0 ? [] : field < 0 ? cell.AsSpan(8, length)
                    : Cell(Int(cell, 8), length).AsSpan(0, length);
                return Int(cell, 12) switch
                {
                    4 when length == 4 => BinaryPrimitives.ReadInt32LittleEndian(raw),
                    11 when length == 8 => BinaryPrimitives.ReadInt64LittleEndian(raw),
                    3 => "REG_BINARY " + Convert.ToHexString(raw),
                    1 or 2 when length % 2 == 0 => (Int(cell, 12) == 1 ? "REG_SZ " : "REG_EXPAND_SZ ") +
                        System.Text.Json.JsonSerializer.Serialize(Encoding.Unicode.GetString(raw).TrimEnd('\0')),
                    int type => $"tipo {type}, {length} bytes"
                };
            }
            return null;
        }
    }
}
