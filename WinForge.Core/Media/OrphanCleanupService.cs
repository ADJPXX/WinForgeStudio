namespace WinForge.Core;

/// <summary>
/// Nunca emite um comando de recuperação com base apenas em um arquivo JSON.
/// A identidade completa deve coincidir com o inventário atual da máquina.
/// </summary>
internal sealed class OrphanCleanupService(MountCommand run, Action<string> log)
{
    private static bool Is(MountedWim mount, string status) =>
        mount.Status.Equals(status, StringComparison.OrdinalIgnoreCase);

    private async Task<MountedWim[]> InventoryAsync(CancellationToken ct) =>
        DismFormat.Mounts(await run("Verificar montagens", ct, "/Get-MountedImageInfo").ConfigureAwait(false));

    private static MountedWim? Owned(MountedWim[] inventory, MountRecord record)
    {
        var owned = MediaEngine.FindOwned(inventory, record.Mount, record.Image, record.Index);
        // Antes de editar, remontar ou descartar, verificar também se uma montagem
        // alheia passou a conter ou usar arquivos da árvore que seria desmontada.
        if (inventory.Any(row => row != owned &&
            (MediaEngine.IsInside(record.Mount, row.Mount) || MediaEngine.IsInside(row.Mount, record.Mount) ||
             MediaEngine.IsInside(record.Mount, row.Image) || MediaEngine.IsInside(row.Mount, record.Image))))
            throw new IOException("Há uma montagem sobreposta à área de trabalho. Operação bloqueada e diário preservado.");
        return owned;
    }

    // Uma saída bem-sucedida de /Mount-Image ou /Remount-Image pode preceder
    // a atualização do inventário. Só aguardar o estado transitório do próprio alvo.
    private async Task<MountedWim[]> InventoryAfterMountAsync(string workspace, MountRecord record, CancellationToken ct)
    {
        var inventory = await InventoryAsync(ct).ConfigureAwait(false);
        for (int retry = 0; retry < 3; retry++)
        {
            var owned = Owned(inventory, record);
            if (owned == null || !Is(owned, "Needs Remount")) break;
            int delay = 250 << retry;
            log($"O DISM ainda informa Needs Remount. Nova consulta em {delay} ms ({retry + 1}/3).");
            await Task.Delay(delay, ct).ConfigureAwait(false);
            WimMountManager.Validate(workspace, record);
            WimMountManager.EnsureUnloaded(workspace);
            inventory = await InventoryAsync(ct).ConfigureAwait(false);
        }
        return inventory;
    }

    internal async Task RequireReadyAsync(string workspace, MountRecord record, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        WimMountManager.EnsureUnloaded(workspace);
        var owned = Owned(await InventoryAfterMountAsync(workspace, record, ct).ConfigureAwait(false), record);
        if (owned != null && Is(owned, "Needs Remount"))
            throw new PendingRemountException($"A montagem ainda requer remontagem. Estado no DISM • {owned.Status}. {record.Mount}");
        if (owned == null || !Is(owned, "OK") || !Directory.Exists(record.Mount))
            throw new IOException($"A montagem não está disponível para edição. Estado no DISM • {owned?.Status ?? "ausente"}. {record.Mount}");
        WimMountManager.Validate(workspace, record);
        WimMountManager.EnsureUnloaded(workspace);
        ct.ThrowIfCancellationRequested();
    }

    internal async Task ConfirmAbsentAsync(MountRecord record)
    {
        var inventory = await InventoryAsync(CancellationToken.None).ConfigureAwait(false);
        if (Owned(inventory, record) != null)
            throw new IOException($"O DISM ainda registra a montagem {record.Mount}.");
        RequireImageReleased(inventory, record);
    }

    private static void RequireImageReleased(MountedWim[] inventory, MountRecord record)
    {
        if (inventory.Any(row => MediaEngine.IsInside(record.Mount, row.Mount) ||
                                 MediaEngine.IsInside(record.Mount, row.Image) ||
                                 MediaEngine.SamePath(row.Image, record.Image)))
            throw new IOException("Há outra montagem usando arquivos da sessão. A pasta foi preservada.");
    }

    internal async Task RequireWorkspaceIdleAsync(string workspace, CancellationToken ct)
    {
        var inventory = await InventoryAsync(ct).ConfigureAwait(false);
        if (inventory.Any(row => MediaEngine.IsInside(workspace, row.Mount) ||
                                 MediaEngine.IsInside(row.Mount, workspace) ||
                                 MediaEngine.IsInside(workspace, row.Image)))
            throw new IOException("Há uma montagem sem identificação segura nesta sessão. A pasta foi preservada.");
    }

    internal async Task RecoverOneAsync(string workspace, MountRecord record, CancellationToken ct,
        bool allowGlobalCleanup = false, string? journal = null)
    {
        ct.ThrowIfCancellationRequested();
        journal ??= Path.Combine(workspace, WimMountManager.JournalName);
        WimMountManager.RequireCurrent(workspace, journal, record);
        var inventory = await InventoryAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        // Após iniciar a liberação local, concluí-la para este alvo. Uma ação
        // global é uma decisão independente, exclusiva da recuperação manual.
        // Cada tentativa é seguida de um novo inventário, inclusive se o DISM devolver erro.
        var failures = new List<Exception>();
        int discards = 0, globalAttempts = 0;
        bool remounted = false, started = false;
        while (Owned(inventory, record) is { } owned)
        {
            log($"Recuperação de {record.Mount} • {owned.Status}");
            string[] args;
            bool global = false;
            if (Is(owned, "Needs Remount") && !remounted)
            {
                remounted = true;
                args = ["/Remount-Image", "/MountDir:" + record.Mount];
            }
            else if (((Is(owned, "OK") || Is(owned, "Needs Remount")) && discards < 3) ||
                     (Is(owned, "Invalid") && discards == 0))
            {
                discards++;
                if (Is(owned, "Needs Remount"))
                    log($"A remontagem não normalizou o estado. Tentando descartar apenas a cópia temporária desta sessão ({discards}/3).");
                args = ["/Unmount-Image", "/MountDir:" + record.Mount, "/Discard"];
            }
            else if (Is(owned, "Invalid") && allowGlobalCleanup && globalAttempts < 2)
            {
                // São comandos globais. Não repeti-los após o desaparecimento do alvo
                // nem se outra montagem tiver surgido. /Cleanup-Wim é a alternativa legada.
                ct.ThrowIfCancellationRequested();
                if (inventory.Length != 1)
                    throw new IOException("O DISM registra outras montagens. Limpeza global bloqueada por segurança.",
                        failures.LastOrDefault());
                inventory = await InventoryAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var current = Owned(inventory, record);
                if (current == null) break;
                if (inventory.Length != 1 || !Is(current, "Invalid"))
                    throw new IOException("O inventário de montagens mudou. Limpeza global bloqueada por segurança.",
                        failures.LastOrDefault());
                global = true;
                args = [globalAttempts++ == 0 ? "/Cleanup-Mountpoints" : "/Cleanup-Wim"];
            }
            else
            {
                var message = $"O DISM não liberou {record.Mount}. Estado atual • {owned.Status}. Diário preservado.";
                if (Is(owned, "Needs Remount"))
                    message += " Feche janelas e programas que acessam a pasta e use Limpar agora. Não apague a pasta manualmente.";
                if (failures.Count == 0) throw new IOException(message);
                throw new AggregateException(message, failures);
            }

            WimMountManager.RequireCurrent(workspace, journal, record);
            if (!started || global) ct.ThrowIfCancellationRequested();
            started = true;
            try
            {
                await run("Recuperar montagem", CancellationToken.None, args).ConfigureAwait(false);
            }
            catch (Exception e) when (!Failure.HasUnconfirmedProcess(e))
            {
                failures.Add(e);
                log($"Falha em {args[0]} • {e.Message}");
            }

            // Esperar a liberação de bloqueios transitórios antes de consultar novamente.
            if (args[0] == "/Unmount-Image" && (Is(owned, "OK") || Is(owned, "Needs Remount")) && discards < 3)
                await Task.Delay(250 << (discards - 1)).ConfigureAwait(false);
            inventory = args[0] == "/Remount-Image"
                ? await InventoryAfterMountAsync(workspace, record, CancellationToken.None).ConfigureAwait(false)
                : await InventoryAsync(CancellationToken.None).ConfigureAwait(false);
        }
        RequireImageReleased(inventory, record);
    }
}
