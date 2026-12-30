using System.Text.Json;
using WinForge.Core;

namespace WinForge.Tests;

/// <summary>Raízes, bloqueios, diários, identidades e arquivos reais no diretório
/// temporário de teste. A consulta ao DISM recebe um inventário controlado.</summary>
public sealed class WorkspaceRecoveryTests : IDisposable, IProgress<MediaProgress>
{
    private readonly DirectoryInfo lab = Directory.CreateTempSubdirectory("WinForge-Jobs-");
    private readonly List<string> messages = [], recovered = [], inspected = [];
    private string Current => Path.Combine(lab.FullName, "SSD atual");
    private string Previous => Path.Combine(lab.FullName, "SSD anterior");
    private string Other => Path.Combine(lab.FullName, "Outra área");
    private int queries;

    void IProgress<MediaProgress>.Report(MediaProgress value) => messages.Add(value.Message);

    private Task<string> Inventory(string stage, CancellationToken ct, params string[] args)
    {
        ct.ThrowIfCancellationRequested();
        Assert.Equal("/Get-MountedImageInfo", Assert.Single(args));
        queries++;
        return Task.FromResult("Mounted images:\r\nNo mounted images found.\r\nThe operation completed successfully.");
    }

    private StudioSession Open(params string[] previousRoots) => Open(false, previousRoots);

    private StudioSession Open(bool fallback, params string[] previousRoots)
    {
        var cleanup = new OrphanCleanupService(Inventory, messages.Add);
        var manager = new WimMountManager(Inventory, messages.Add);
        var services = new StudioSession.RecoveryServices(Current, () => Assert.True(Directory.Exists(lab.FullName)),
            workspace =>
            {
                WimMountManager.EnsureUnloaded(workspace);
                recovered.Add(workspace);
                return Task.CompletedTask;
            }, manager.RecoverAsync,
            (jobs, ct) =>
            {
                inspected.Add(jobs);
                return cleanup.RequireWorkspaceIdleAsync(jobs, ct);
            });
        return new StudioSession(this, services, previousRoots, fallback);
    }

    private static string Interrupted(string root)
    {
        string id = Guid.NewGuid().ToString("N");
        string job = Directory.CreateDirectory(Path.Combine(root, id)).FullName;
        File.WriteAllText(Path.Combine(job, ".winforge"), id);
        string mount = Directory.CreateDirectory(Path.Combine(job, "mount-" + Guid.NewGuid().ToString("N"))).FullName;
        string image = Path.Combine(job, "edit.wim");
        File.WriteAllBytes(image, [31, 32]);
        File.WriteAllText(Path.Combine(job, WimMountManager.JournalName),
            JsonSerializer.Serialize(new MountRecord(image, 1, mount)));
        return job;
    }

    private static string Isolate(string root, string name)
    {
        string path = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        File.WriteAllText(Path.Combine(path, "arquivo"), "conteúdo");
        using var entry = new ResidueEntry(path);
        new ResidueOrigin(name, Guid.NewGuid().ToString("N"), "mount-" + Guid.NewGuid().ToString("N"),
            DateTimeOffset.UtcNow, entry.Identity).Save(path);
        return path;
    }

    [Fact]
    public async Task OnlyManualRecoveryCleansPreviousConfirmedWorkspacesAndLeavesUnownedFolders()
    {
        string abandoned = Interrupted(Previous);
        string second = Interrupted(Other);
        string unrelated = Directory.CreateDirectory(Path.Combine(Previous, Guid.NewGuid().ToString("N"))).FullName;
        string keep = Path.Combine(unrelated, "manter");
        File.WriteAllText(keep, "sem marcador");
        await using var session = Open(Previous, Other);
        session.Recovery.Enabled = true;
        await session.InitializeAsync(default);
        Assert.Empty(recovered);
        Assert.True(File.Exists(Path.Combine(abandoned, WimMountManager.JournalName)));
        Assert.True(File.Exists(Path.Combine(second, "edit.wim")));
        Assert.Contains(messages, message => message.Contains(Previous, StringComparison.OrdinalIgnoreCase));

        await session.RecoverOrphansAsync(default);
        Assert.Equal(2, recovered.Count);
        Assert.Contains(abandoned, recovered);
        Assert.Contains(second, recovered);
        Assert.False(Directory.Exists(abandoned));
        Assert.False(Directory.Exists(second));
        Assert.Equal("sem marcador", File.ReadAllText(keep));
        Assert.True(queries >= 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FallbackPreservesOldJobsUntilManualRecoveryAndStillRecoversNewCandidates(bool automatic)
    {
        string old = Interrupted(Current);
        string journal = Path.Combine(old, WimMountManager.JournalName);
        string before = File.ReadAllText(journal);
        string missing = Path.Combine(lab.FullName, "ausente.iso");
        await using var session = Open(fallback: true);
        session.Recovery.Enabled = automatic;
        await session.InitializeAsync(default);
        Assert.Equal(MountCheck.Pending, session.Recovery.LastCheck);
        Assert.Contains(messages, text => text.Contains("Limpar agora", StringComparison.Ordinal));
        await Assert.ThrowsAsync<IOException>(() => session.OpenAsync(missing, default));
        Assert.Empty(recovered);
        Assert.Equal(0, queries);
        Assert.Equal(before, File.ReadAllText(journal));

        // Uma candidata interrompida depois da reserva da raiz deve ser recuperável.
        string fresh = Interrupted(Current);
        session.Recovery.Enabled = true;
        var failure = await Assert.ThrowsAsync<AggregateException>(() => session.OpenAsync(missing, default));
        Assert.IsType<IOException>(Assert.Single(failure.InnerExceptions));
        Assert.Equal(fresh, Assert.Single(recovered));
        Assert.False(Directory.Exists(fresh));
        Assert.Equal(before, File.ReadAllText(journal));
        Assert.Equal(MountCheck.Pending, session.Recovery.LastCheck);

        // A ação manual continua validando a origem. Uma falha não autoriza outra
        // tentativa de descarte automático quando a sessão voltar a ficar acessível.
        string marker = Path.Combine(old, ".winforge");
        File.WriteAllText(marker, Guid.NewGuid().ToString("N"));
        await Assert.ThrowsAsync<AggregateException>(() => session.RecoverOrphansAsync(default));
        File.WriteAllText(marker, Path.GetFileName(old));
        await session.InitializeAsync(default);
        Assert.Equal(before, File.ReadAllText(journal));
        Assert.Equal(fresh, Assert.Single(recovered));
        await session.RecoverOrphansAsync(default);
        Assert.Equal(new[] { fresh, old }, recovered);
        Assert.False(Directory.Exists(old));
        Assert.Equal(MountCheck.Recovered, session.Recovery.LastCheck);
    }

    [Fact]
    public async Task IdenticallyNamedResiduesStayBoundToTheirOwnRootDuringBothChecks()
    {
        string name = "residuos-" + Guid.NewGuid().ToString("N");
        string active = Isolate(Current, name);
        string old = Isolate(Previous, name);
        string third = Isolate(Other, name);
        await using var session = Open(Previous, Other);
        await session.InitializeAsync(default);
        var rows = await session.ListResiduesAsync(default);
        Assert.Equal(3, rows.Count);
        var target = Assert.Single(rows, r => r.Path == old);
        Assert.True(target.CanDelete, target.BlockReason);
        Assert.StartsWith(Previous + Path.DirectorySeparatorChar, target.Origin);
        Assert.All(rows, row => Assert.True(row.CanDelete, row.BlockReason));
        inspected.Clear();
        queries = 0;
        await session.DeleteResidueAsync(target, default);

        Assert.Equal(new[] { Previous, Previous }, inspected);
        Assert.Equal(2, queries);
        Assert.False(Directory.Exists(old));
        Assert.False(File.Exists(ResidueOrigin.Marker(old)));
        foreach (string path in new[] { active, third })
        {
            Assert.Equal("conteúdo", File.ReadAllText(Path.Combine(path, "arquivo")));
            Assert.True(File.Exists(ResidueOrigin.Marker(path)));
        }
        Assert.Equal(MountCheck.Isolated, session.Recovery.LastCheck);
        Assert.Equal(2, (await session.ListResiduesAsync(default)).Count);
    }

    [Fact]
    public async Task MissingPreviousDriveIsReportedWithoutRecreatingTheFolder()
    {
        string visible = Isolate(Current, "residuos-" + Guid.NewGuid().ToString("N"));
        await using var session = Open(Previous);
        await session.InitializeAsync(default);
        Assert.Contains(messages, message => message.Contains(Previous, StringComparison.OrdinalIgnoreCase));
        var rows = await session.ListResiduesAsync(default);
        Assert.True(Assert.Single(rows, r => r.Path == visible).CanDelete);
        var blocked = Assert.Single(rows, r => r.Path == Previous);
        Assert.False(blocked.CanDelete);
        Assert.False(string.IsNullOrWhiteSpace(blocked.BlockReason));
        Assert.False(Directory.Exists(Previous));
        Assert.DoesNotContain(Previous, inspected);
    }

    [Fact]
    public async Task BusyPreviousRootIsReportedAndManualCleanupCanResumeAfterTheLockIsReleased()
    {
        string job = Interrupted(Previous);
        string journal = Path.Combine(job, WimMountManager.JournalName);
        string original = File.ReadAllText(journal);
        await using var session = Open(Previous);
        using (File.Open(Path.Combine(Previous, ".exclusive"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            await session.InitializeAsync(default);
            Assert.Contains(messages, message => message.Contains(Previous, StringComparison.OrdinalIgnoreCase));
            var blocked = Assert.Single(await session.ListResiduesAsync(default), r => r.Path == Previous);
            Assert.False(blocked.CanDelete);
            Assert.False(string.IsNullOrWhiteSpace(blocked.BlockReason));
            await Assert.ThrowsAsync<AggregateException>(() => session.RecoverOrphansAsync(default));
            Assert.Empty(recovered);
            Assert.Equal(original, File.ReadAllText(journal));
            Assert.True(File.Exists(Path.Combine(job, "edit.wim")));
        }

        await session.RecoverOrphansAsync(default);
        Assert.Equal(job, Assert.Single(recovered));
        Assert.False(Directory.Exists(job));
    }

    [Fact]
    public async Task ASecondInstanceOpeningTheOldRootInvalidatesDeletionBeforeTheFirstQuery()
    {
        string path = Isolate(Previous, "residuos-" + Guid.NewGuid().ToString("N"));
        await using var session = Open(Previous);
        await session.InitializeAsync(default);
        var selected = Assert.Single(await session.ListResiduesAsync(default));
        Assert.True(selected.CanDelete, selected.BlockReason);
        int previousQueries = queries;
        using var lease = File.Open(Path.Combine(Previous, ".exclusive"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        await Assert.ThrowsAnyAsync<IOException>(() => session.DeleteResidueAsync(selected, default));
        Assert.Equal(previousQueries, queries);
        Assert.True(File.Exists(ResidueOrigin.Marker(path)));
        Assert.Equal("conteúdo", File.ReadAllText(Path.Combine(path, "arquivo")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CorruptOwnerOrForeignImageInJournalPreservesAllFiles(bool wrongOwner)
    {
        string job = Interrupted(Previous);
        string external = Path.Combine(lab.FullName, "preservar.wim");
        File.WriteAllText(external, "fora da sessão");
        string journal = Path.Combine(job, WimMountManager.JournalName);
        string marker = Path.Combine(job, ".winforge");
        if (wrongOwner) File.WriteAllText(marker, Guid.NewGuid().ToString("N"));
        else
        {
            var entry = JsonSerializer.Deserialize<MountRecord>(File.ReadAllText(journal))!;
            File.WriteAllText(journal, JsonSerializer.Serialize(entry with { Image = external }));
        }
        string initialJournal = File.ReadAllText(journal);
        string initialOwner = File.ReadAllText(marker);
        await using var session = Open(Previous);
        await session.InitializeAsync(default);
        await Assert.ThrowsAsync<AggregateException>(() => session.RecoverOrphansAsync(default));
        Assert.Equal(initialOwner, File.ReadAllText(marker));
        Assert.Equal(initialJournal, File.ReadAllText(journal));
        Assert.Equal("fora da sessão", File.ReadAllText(external));
        Assert.Equal(new byte[] { 31, 32 }, File.ReadAllBytes(Path.Combine(job, "edit.wim")));
        if (wrongOwner) Assert.Empty(recovered);
    }

    [Fact]
    public async Task DiagnosticsReadEveryRootWithoutRecoveryOrPersonalPaths()
    {
        string current = Interrupted(Current);
        string previous = Interrupted(Previous);
        string first = Path.Combine(current, WimMountManager.JournalName);
        string second = Path.Combine(previous, WimMountManager.JournalName);
        var original = JsonSerializer.Deserialize<MountRecord>(File.ReadAllText(second))!;
        var before = File.ReadAllText(first);
        string sensitive = JsonSerializer.Serialize(original with { Image = Path.Combine(previous, "privado.wim"), Index = 4 });
        File.WriteAllText(second, sensitive);
        var id = Guid.NewGuid();
        var isolated = Isolate(Previous, $"residuos-{id:N}");
        var marker = File.ReadAllBytes(ResidueOrigin.Marker(isolated));
        await using var session = Open(Previous, Other);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            session.ReadDiagnosticInventoryAsync(new CancellationToken(true)));
        var data = await session.ReadDiagnosticInventoryAsync(default);
        Assert.Equal(2, data.Mounts.Length);
        Assert.Equal(Guid.Parse(Path.GetFileName(current)), Assert.Single(data.Mounts, m => m.Root == 1).Session);
        var old = Assert.Single(data.Mounts, m => m.Root == 2);
        Assert.Equal(4, old.Index);
        Assert.Equal(".wim", old.ImageType);
        Assert.Equal(Path.GetFileName(original.Mount)["mount-".Length..], old.MountId);
        var row = Assert.Single(data.Residues);
        Assert.Equal(id, row.Id);
        Assert.True(row.OriginVerified);
        Assert.NotNull(row.IsolatedAtUtc);
        Assert.Contains("Raiz 3", Assert.Single(data.Warnings));
        var serialized = JsonSerializer.Serialize(data);
        Assert.DoesNotContain("privado", serialized);
        Assert.DoesNotContain(lab.Name, serialized);
        Assert.DoesNotContain("SSD", serialized);
        Assert.Equal(before, File.ReadAllText(first));
        Assert.Equal(sensitive, File.ReadAllText(second));
        Assert.Equal(marker, File.ReadAllBytes(ResidueOrigin.Marker(isolated)));
        Assert.False(Directory.Exists(Other));
        Assert.Empty(lab.EnumerateFiles(".exclusive", SearchOption.AllDirectories));
        Assert.Empty(inspected);
        Assert.Empty(recovered);
        Assert.Equal(0, queries);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateHardLinkW(string link, string existing, nint security);

    [Fact]
    public void ReadOnlyCleanupDoesNotChangeAnExternalHardLink()
    {
        var copy = lab.CreateSubdirectory("temporaria");
        string outside = Path.Combine(lab.FullName, "original");
        string inside = Path.Combine(copy.FullName, "copia");
        File.WriteAllText(outside, "intacto");
        Assert.True(CreateHardLinkW(inside, outside, 0));
        File.SetAttributes(outside, FileAttributes.ReadOnly);
        try
        {
            Assert.Throws<IOException>(() => TemporaryTree.Delete(lab.FullName, copy.FullName));
            Assert.True(File.GetAttributes(outside).HasFlag(FileAttributes.ReadOnly));
            Assert.True(File.Exists(inside));
            Assert.Equal("intacto", File.ReadAllText(outside));
        }
        finally { File.SetAttributes(outside, FileAttributes.Normal); }
        File.Delete(inside);
        File.WriteAllText(inside, "cópia independente");
        File.SetAttributes(inside, FileAttributes.ReadOnly);
        TemporaryTree.Delete(lab.FullName, copy.FullName);
        Assert.False(Directory.Exists(copy.FullName));
    }

    [Fact]
    public async Task DiagnosticsRejectUntrustedAndBusyFilesWithoutPreventingOtherReads()
    {
        var hardlinked = Path.Combine(Interrupted(Current), WimMountManager.JournalName);
        var external = Path.Combine(lab.FullName, "privado.json");
        Assert.True(CreateHardLinkW(external, hardlinked, 0));
        var original = File.ReadAllBytes(external);
        var wrong = Interrupted(Current);
        File.WriteAllText(Path.Combine(wrong, ".winforge"), Guid.NewGuid().ToString("N"));
        var duplicate = Path.Combine(Interrupted(Current), WimMountManager.JournalName);
        File.WriteAllText(duplicate, """{"Index":2,"Index":1,"segredo":"privado"}""");
        var busy = Path.Combine(Interrupted(Current), WimMountManager.JournalName);
        var good = Interrupted(Current);
        var path = Isolate(Current, $"residuos-{Guid.NewGuid():N}");
        Directory.Move(path, Path.Combine(Current, "preservado"));
        Directory.CreateDirectory(path);
        await using var session = Open();
        using (File.Open(busy, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var data = await session.ReadDiagnosticInventoryAsync(default);
            Assert.Equal(Guid.Parse(Path.GetFileName(good)), Assert.Single(data.Mounts).Session);
            Assert.False(Assert.Single(data.Residues).OriginVerified);
            Assert.Equal(5, data.Warnings.Length);
            Assert.DoesNotContain("privado", JsonSerializer.Serialize(data));
        }
        Assert.Equal(2, (await session.ReadDiagnosticInventoryAsync(default)).Mounts.Length);
        Assert.Equal(original, File.ReadAllBytes(external));
        Assert.True(Directory.Exists(path));
        Assert.Empty(recovered);
        Assert.Equal(0, queries);
    }

    public void Dispose() => lab.Delete(recursive: true);
}
