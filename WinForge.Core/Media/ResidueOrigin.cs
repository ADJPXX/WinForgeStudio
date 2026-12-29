using System.Text.Json;

namespace WinForge.Core;

internal sealed record ResidueOrigin(string Folder, string Session, string Mount,
    DateTimeOffset IsolatedAtUtc, ResidueIdentity Identity)
{
    internal static string Marker(string isolated) => isolated + ".json";

    internal static void RequireIdentitySupport(string jobs)
    {
        var drive = new DriveInfo(Path.GetPathRoot(jobs)!);
        if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) ||
            drive.DriveFormat.ToUpperInvariant() is not ("NTFS" or "REFS"))
            throw new IOException("A identidade do resíduo exige um volume local NTFS ou ReFS.");
    }

    internal void Save(string isolated)
    {
        using var stream = new FileStream(Marker(isolated), FileMode.CreateNew, FileAccess.Write, FileShare.None,
            4096, FileOptions.WriteThrough);
        JsonSerializer.Serialize(stream, this);
        stream.Flush(flushToDisk: true);
    }

    internal static ResidueOrigin Read(string isolated, ResidueEntry marker)
    {
        byte[] bytes = marker.ReadMarker();
        var value = JsonSerializer.Deserialize<ResidueOrigin>(bytes);
        // Só o formato exato gravado pelo isolador. Rejeitar campos duplicados,
        // ausentes ou desconhecidos, sem aceitar caminhos vindos do documento.
        if (value == null || value.Folder != Path.GetFileName(isolated) ||
            value.Session is not { Length: 32 } || !Guid.TryParseExact(value.Session, "N", out _) ||
            value.Mount == null || !WimMountManager.IsMountName(value.Mount) ||
            (value.Identity.Low | value.Identity.High) == 0 || value.IsolatedAtUtc == default || value.IsolatedAtUtc.Offset != TimeSpan.Zero ||
            !bytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(value)))
            throw new InvalidDataException("Registro de isolamento inconsistente.");
        return value;
    }
}
