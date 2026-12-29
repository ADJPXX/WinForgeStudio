using System.Text;
using System.Text.Json;

namespace WinForge.Core;

public sealed record DiagnosticMount(int Root, Guid Session, int Index, string ImageType, string MountId);
public sealed record DiagnosticResidue(int Root, Guid Id, bool OriginVerified, DateTimeOffset? IsolatedAtUtc);
public sealed record DiagnosticInventory(DiagnosticMount[] Mounts, DiagnosticResidue[] Residues, string[] Warnings);

public interface IDiagnosticSession
{
    Task<DiagnosticInventory> ReadDiagnosticInventoryAsync(CancellationToken ct);
}

public sealed partial class StudioSession : IDiagnosticSession
{
    // Não consultar o DISM, criar .exclusive, validar uma exclusão ou abrir o conteúdo do resíduo.
    // O diagnóstico relata diários presentes, sem inferir se a imagem continua montada.
    public Task<DiagnosticInventory> ReadDiagnosticInventoryAsync(CancellationToken ct) =>
        gate.RunAsync(() => Task.Run(() => ReadDiagnosticInventory(ct), ct), ct);

    private DiagnosticInventory ReadDiagnosticInventory(CancellationToken ct)
    {
        const int limit = 16384;
        List<DiagnosticMount> mounts = [];
        List<DiagnosticResidue> residues = [];
        List<string> warnings = [];
        int ordinal = 0;
        foreach (string path in previousRoots.Concat(knownRoots).Prepend(Cleanup.Jobs).Distinct(RootNames))
        {
            ct.ThrowIfCancellationRequested();
            ordinal++;
            try
            {
                using var guard = OpenRoot(path);
                int visited = 0;
                foreach (var folder in Directory.EnumerateDirectories(path))
                {
                    ct.ThrowIfCancellationRequested();
                    if (++visited > limit || mounts.Count + residues.Count + warnings.Count >= limit)
                    {
                        warnings.Add($"Raiz {ordinal} • limite de 16.384 entradas atingido. Inventário parcial.");
                        break;
                    }
                    string name = Path.GetFileName(folder);
                    if (name.Length == 32 && Guid.TryParseExact(name, "N", out var sessionId))
                    {
                        try
                        {
                            using var session = MediaPathLease.Folder(folder);
                            if (!Directory.EnumerateFileSystemEntries(folder, WimMountManager.JournalName).Any()) continue;
                            using var owner = new ResidueEntry(Path.Combine(folder, ".winforge"));
                            if (!RootNames.Equals(Encoding.ASCII.GetString(owner.ReadBounded(32)), name))
                                throw new InvalidDataException("A sessão não corresponde ao marcador.");
                            using var journal = new ResidueEntry(Path.Combine(folder, WimMountManager.JournalName));
                            var record = WimMountManager.ReadDiagnosticRecord(folder, journal);
                            mounts.Add(new(ordinal, sessionId, record.Index, Path.GetExtension(record.Image).ToLowerInvariant(),
                                Path.GetFileName(record.Mount)["mount-".Length..]));
                        }
                        catch (Exception error) when (Unavailable(error) || error is OverflowException)
                        {
                            warnings.Add($"Raiz {ordinal} • sessão {sessionId:N} • diário inválido, ocupado ou inacessível.");
                        }
                    }
                    else if (name.Length == 41 && name.StartsWith("residuos-", StringComparison.OrdinalIgnoreCase) &&
                        Guid.TryParseExact(name.AsSpan("residuos-".Length), "N", out var id))
                    {
                        try
                        {
                            using var isolated = new ResidueEntry(folder);
                            using var marker = new ResidueEntry(ResidueOrigin.Marker(folder));
                            var origin = ResidueOrigin.Read(folder, marker);
                            if (!isolated.Directory || isolated.Identity != origin.Identity)
                                throw new InvalidDataException("Identidade física divergente.");
                            residues.Add(new(ordinal, id, true, origin.IsolatedAtUtc));
                        }
                        catch (Exception error) when (Unavailable(error) || error is JsonException or OverflowException)
                        {
                            residues.Add(new(ordinal, id, false, null));
                            warnings.Add($"Raiz {ordinal} • resíduo {id:N} • origem sem confirmação.");
                        }
                    }
                }
            }
            catch (Exception error) when (Unavailable(error))
            {
                warnings.Add($"Raiz {ordinal} • pasta ausente, inacessível ou sem identidade confirmada.");
            }
        }
        return new(mounts.ToArray(), residues.ToArray(), warnings.ToArray());
    }
}
