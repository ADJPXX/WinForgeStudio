using System.Security.AccessControl;
using System.Security.Principal;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class WorkspaceStorageTests
{
    private const string Reserved = "WinForge-Jobs-0123456789abcdef0123456789abcdef";

    [Fact]
    public void AnyNestedWorkspaceIsReservedIncludingOldRootsAndExtendedPaths()
    {
        string deep = string.Join('\\', Enumerable.Repeat("pasta", 65));
        string mounted = Path.Combine(@"Z:\", deep, Reserved, "build-01234567", "original.wim");
        Assert.True(WorkspaceStorage.ReservedPath(mounted));
        Assert.True(WorkspaceStorage.ReservedPath(@"\\?\" + mounted.ToUpperInvariant()));
        Assert.True(WorkspaceStorage.ReservedPath(mounted.Replace('\\', '/')));
        Assert.True(WorkspaceStorage.ReservedPath(Path.Combine(WorkspaceStorage.DefaultRoot, "jobs", "perfil.json")));
        Assert.False(WorkspaceStorage.ReservedPath(WorkspaceStorage.DefaultRoot + "-copia"));
        Assert.False(WorkspaceStorage.ReservedPath(Path.Combine(@"Z:\", Reserved + "-outra", "entrada.wim")));
    }

    [Fact]
    public void InputAndOutputFoldersMustBeDisjointFromAllWorkspaceTrees()
    {
        string jobs = Path.Combine(@"Z:\imagens", Reserved);
        foreach (string path in new[]
        {
            @"Z:\imagens\entrada.iso", @"Z:\destino.esd", Path.Combine(jobs, "normal", "entrada.wim"),
            Path.Combine(@"Y:\antiga", Reserved, "saida.iso"), Path.Combine(WorkspaceStorage.DefaultRoot, "entrada.iso")
        })
            Assert.Throws<IOException>(() => WorkspaceStorage.CheckSeparation(jobs, path));
        WorkspaceStorage.CheckSeparation(jobs, @"Z:\imagens\outros\entrada.iso");
        WorkspaceStorage.CheckSeparation(jobs, @"Z:\imagens-adicionais\saida.esd");
        WorkspaceStorage.CheckSeparation(jobs, @"Y:\externa\saida.wim");
    }

    [Theory]
    [InlineData(@"C:relativa")]
    [InlineData(@"\\servidor\compartilhamento\local")]
    [InlineData(@"\\?\C:\media")]
    [InlineData(@"\\.\C:\media")]
    [InlineData(@"Z:\work\..\projeto")]
    [InlineData(@"Z:\midia:outra")]
    [InlineData(@"Z:\OneDrive - Empresa\A")]
    [InlineData(@"Z:\Dropbox (Equipe)\isos")]
    [InlineData(@"Z:\MEU DRIVE\isos")]
    [InlineData(@"Z:\google drive\dir")]
    [InlineData(@"Z:\System Volume Information\x")]
    public void RejectsUntrustedParentBeforeReadingOrCreatingAnything(string path) =>
        Assert.Throws<IOException>(() => WorkspaceStorage.CheckLocation(path));

    [Fact]
    public void ParentCannotBeAnotherWorkspaceOrASystemFolder()
    {
        Assert.Throws<IOException>(() => WorkspaceStorage.CheckLocation(Path.Combine(@"Z:\", Reserved, "job")));
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.Throws<IOException>(() => WorkspaceStorage.CheckLocation(Path.Combine(windows, "Temp")));
        WorkspaceStorage.CheckLocation(@"Z:\ISOs\DropboxBackup");
    }

    [Fact]
    public void SyncProviderCannotBeMistakenForAnOrdinaryFolderWhenQueryIsDenied()
    {
        Assert.Throws<IOException>(() => WorkspaceStorage.CheckCloudResult(0));
        var error = Assert.Throws<IOException>(() => WorkspaceStorage.CheckCloudResult(unchecked((int)0x80070005)));
        Assert.Contains("0x80070005", error.Message);
        Assert.Throws<IOException>(() => WorkspaceStorage.CheckCloudResult(unchecked((int)0x80004005)));
        Assert.Throws<IOException>(() => WorkspaceStorage.CheckCloudResult(unchecked((int)0x8007016A)));
        WorkspaceStorage.CheckCloudResult(unchecked((int)0x80070178));
        WorkspaceStorage.CheckCloudResult(unchecked((int)0x80070186));
    }

    [Fact]
    public void RootSecurityRequiresAdministratorsAsOwnerAndOnlyTwoFullControlRules()
    {
        // O descritor é binário e fica em memória. As permissões do disco permanecem intactas.
        var acl = WorkspaceStorage.RootSecurity();
        WorkspaceStorage.RequireRootSecurity(acl);
        acl.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null));
        Assert.Throws<UnauthorizedAccessException>(() => WorkspaceStorage.RequireRootSecurity(acl));

        acl = WorkspaceStorage.RootSecurity();
        acl.SetAccessRuleProtection(false, false);
        Assert.Throws<UnauthorizedAccessException>(() => WorkspaceStorage.RequireRootSecurity(acl));

        acl = WorkspaceStorage.RootSecurity();
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.Write, AccessControlType.Allow));
        Assert.Throws<UnauthorizedAccessException>(() => WorkspaceStorage.RequireRootSecurity(acl));
    }

    [Fact]
    public void ProofIsBoundToTheActualDirectoryVolumeAndBothHalvesOfTheFileId()
    {
        var parent = Directory.CreateTempSubdirectory("WinForge-Raiz-");
        string folder = Path.Combine(parent.FullName, Reserved);
        string moved = folder + "-anterior";
        try
        {
            Directory.CreateDirectory(folder);
            ResidueIdentity id;
            using (var original = new ResidueEntry(folder)) id = original.Identity;
            byte[] proof = WorkspaceStorage.Proof(folder, id);
            Assert.Equal(proof, WorkspaceStorage.Proof(folder.ToUpperInvariant(), id));
            Assert.NotEqual(proof, WorkspaceStorage.Proof(moved, id));
            Assert.NotEqual(proof, WorkspaceStorage.Proof(folder, id with { Volume = id.Volume ^ 1 }));
            Assert.NotEqual(proof, WorkspaceStorage.Proof(folder, id with { High = id.High ^ 1 }));
            Assert.NotEqual(proof, WorkspaceStorage.Proof(folder, id with { Low = id.Low ^ 1 }));

            Directory.Move(folder, moved);
            Directory.CreateDirectory(folder);
            using var replacement = new ResidueEntry(folder);
            Assert.NotEqual(proof, WorkspaceStorage.Proof(folder, replacement.Identity));
        }
        finally { parent.Delete(recursive: true); }
    }

    [Fact]
    public void ForgedPreferenceAndWorkspaceMarkerCannotAuthorizeAnOrdinaryUserDirectory()
    {
        var parent = Directory.CreateTempSubdirectory("WinForge-Raiz-");
        try
        {
            string path = parent.CreateSubdirectory(Reserved).FullName;
            string marker = Path.Combine(path, ".winforge-root");
            using (var actual = new ResidueEntry(path))
                File.WriteAllBytes(marker, WorkspaceStorage.Proof(path, actual.Identity));
            var job = Directory.CreateDirectory(Path.Combine(path, Guid.NewGuid().ToString("N")));
            string tag = Path.Combine(job.FullName, ".winforge");
            File.WriteAllText(tag, job.Name);
            Assert.Throws<IOException>(() => WorkspaceStorage.Open(path, requireSpace: false));
            Assert.Equal(job.Name, File.ReadAllText(tag));
            Assert.False(File.Exists(Path.Combine(path, ".exclusive")));
            Directory.Move(path, path + "-preservada");
        }
        finally { parent.Delete(recursive: true); }
    }
}
