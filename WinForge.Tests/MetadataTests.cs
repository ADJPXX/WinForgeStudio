using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using WinForge.Core;
using WinForge.KnowledgeBase;
using WinForge.UI;

namespace WinForge.Tests;

public sealed class MetadataTests
{
    public static IEnumerable<object[]> Ids() =>
        Catalog.Entries.Select(x => new object[] { x.Id });

    private static string Normalize(string value) =>
        Regex.Replace(value.Trim().ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();

    private static void CheckText(string text, int minLength)
    {
        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.True(text.Trim().Length >= minLength, text);
        Assert.True(Normalize(text).Split(' ').Distinct().Count() >= 6, text);
        Assert.DoesNotContain("...", text);
        Assert.DoesNotContain("…", text);
        Assert.DoesNotMatch(@"(?i)^(sem (descrição|riscos?|benefícios?)|não se aplica|a definir|ajuste genérico|melhora o desempenho do sistema|pode causar problemas|nenhum risco|em construção)\b", text);
        Assert.DoesNotMatch(@"\b(TODO|FIXME|TBD)\b", text);
    }

    [Fact]
    public void DistributionAndUniqueTechnicalTargets()
    {
        var all = Catalog.Entries.ToArray();
        Assert.True(all.Length >= 100);
        Assert.True(Catalog.Packages.Count(p => p.Kind == "Appx") >= 25);
        Assert.True(Catalog.Packages.Count(p => p.Kind is "Capability" or "Feature") >= 15);
        Assert.True(Catalog.Tweaks.Count(t => t.Category == "Privacidade e telemetria") >= 20);
        Assert.True(Catalog.Tweaks.Count(t => t.Category == "Interface e Explorador") >= 15);
        Assert.True(Catalog.Tweaks.Count(t => t.Category == "Desempenho e jogos") >= 15);
        Assert.True(Catalog.Tweaks.Count(t => t.Service != null) >= 15);
        Assert.Contains(Catalog.Tweaks, t => t.Category == "Windows Update");

        static void Unique(IEnumerable<string> values)
        {
            var duplicates = values.GroupBy(v => v, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1).Select(g => g.Key);
            Assert.Empty(duplicates);
        }
        Unique(all.Select(x => x.Id));
        Unique(all.Select(x => Normalize(x.Title)));
        Unique(all.SelectMany(x => new[] { x.WhatItDoes, x.Benefits, x.RisksAndDependencies }).Select(Normalize));
        Unique(Catalog.Packages.Select(p => p.Kind + ":" + p.TechnicalImplementation.DismIdentity));
        Unique(Catalog.Tweaks.Where(t => t.Command != null).Select(t => t.Command!));
        Unique(Catalog.Tweaks.Where(t => t.Service != null).Select(t => t.Service!));
        Unique(Catalog.Tweaks.SelectMany(t => t.Edits).Select(e => $"{e.Hive}|{e.Key}|{e.Name}"));
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void EveryEntryHasAnInspectableCompleteContract(string id)
    {
        var item = Catalog.Entries.Single(x => x.Id == id);
        Assert.Matches("^[a-z][a-z0-9]*(-[a-z0-9]+)*$", item.Id);
        Assert.False(string.IsNullOrWhiteSpace(item.Title));
        Assert.False(string.IsNullOrWhiteSpace(item.Category));
        Assert.False(string.IsNullOrWhiteSpace(item.Subcategory));
        CheckText(item.WhatItDoes, 65);
        CheckText(item.Benefits, 50);
        CheckText(item.RisksAndDependencies, 60);
        Assert.True(Enum.IsDefined(item.RiskLevel));
        Assert.NotEmpty(item.SupportedOS);
        Assert.All(item.SupportedOS, platform => Assert.True(Enum.IsDefined(platform)));
        Assert.Equal(item.SupportedOS.Length, item.SupportedOS.Distinct().Count());
        Assert.True(item.SearchKeywords.Length >= 4);
        Assert.Equal(item.SearchKeywords.Length, item.SearchKeywords.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(item.SearchKeywords, k => Assert.True(k.Trim().Length >= 2));
        var help = item is TweakDefinition t ? t.Help : ((PackageDefinition)item).ReferenceHelp;
        Assert.Equal(item.Id, help.Id);
        Assert.Equal(item.Title, help.Title);
        Assert.Equal(item.Category, help.Category);
        Assert.Equal(item.Subcategory, help.Subcategory);
        Assert.Equal(item.WhatItDoes, help.Description);
        Assert.Equal(item.Benefits, help.Benefits);
        Assert.Equal(item.RisksAndDependencies, help.Risks);
        Assert.All(item.SearchKeywords, k => Assert.Contains(k, help.SearchText));
        Assert.NotEmpty(help.Platforms);
        Assert.NotEmpty(help.Technical);

        var plan = item.TechnicalImplementation;
        if (item is PackageDefinition package)
        {
            Assert.Equal(package.Kind, plan.Kind);
            var name = Assert.IsType<string>(plan.DismIdentity);
            Assert.StartsWith(package.Name, name);
            Assert.Contains(name, help.Technical);
            switch (package.Kind)
            {
                case "Feature": Assert.Equal(package.Name, plan.FeatureName); break;
                case "Appx": Assert.Equal(package.Name + "_*", plan.AppxProvisionedPackage); break;
                case "Package": Assert.Equal(package.Name + "~*", plan.PackageName); break;
                case "Capability": Assert.Matches(@"^[-A-Za-z0-9.]+~~~(\{idioma\})?~(\d+(\.\d+){3})?$", plan.CapabilityName!); break;
                default: Assert.Fail(package.Kind); break;
            }
            return;
        }
        var tweak = Assert.IsType<TweakDefinition>(item);
        if (tweak.Command != null)
        {
            Assert.Equal("PowerCfg", plan.Kind);
            Assert.Equal(tweak.Command, plan.Command);
            return;
        }
        var targets = Assert.IsType<RegistrySetting[]>(plan.Registry);
        Assert.Equal(tweak.Edits.Length, targets.Length);
        foreach (var (target, edit) in targets.Zip(tweak.Edits))
        {
            Assert.Equal(edit.Key, target.Subkey);
            Assert.Equal(edit.Name, target.ValueName);
            Assert.Equal(edit.Hive == Hive.User ? "NTUSER" : edit.Hive.ToString().ToUpperInvariant(), target.Hive.ToString());
            Assert.Equal(edit.DataType, target.Type);
            Assert.Equal("SetValue", target.WhenEnabled.Operation);
            object expected = edit.Value is int n && n < 0 ? unchecked((uint)n) : edit.Value;
            Assert.Equal(expected, target.WhenEnabled.Data);
            Assert.Contains(target.WhenDisabled.Operation, new[] { "DeleteValue", "RestoreOriginal", "SetValue", "DeleteOverride" });
            if (target.WhenDisabled.Operation == "SetValue")
            {
                Assert.NotNull(target.WhenDisabled.Data);
                Assert.NotEqual(target.WhenEnabled.Data, target.WhenDisabled.Data);
                Assert.True((edit with { Value = target.WhenDisabled.Data! }).ValidData);
            }
        }
        if (tweak.Service == null)
        {
            Assert.True(help.HasReference);
            Assert.Equal("Registry", plan.Kind);
            return;
        }
        Assert.Equal("Service", plan.Kind);
        Assert.Equal(tweak.Service, plan.ServiceName);
        Assert.Equal(new[] { 2, 3, 4 }, plan.StartupModes!.Values.Order());
        foreach (int mode in new[] { 2, 3, 4 })
            Assert.Equal(mode, Catalog.SetServiceMode(tweak, mode).TechnicalImplementation.Start);
    }

    [Fact]
    public void RequestedIdentitiesArePresentAndProtectedFamiliesStayLocked()
    {
        void Required(string kind, params string[] names)
        {
            foreach (var name in names)
                Assert.Single(Catalog.Packages, p => p.Kind == kind && p.Name == name);
        }

        Required("Appx", "Microsoft.Copilot", "MicrosoftWindows.Client.AIX", "Microsoft.OneDriveSync",
            "Clipchamp.Clipchamp", "MSTeams", "Microsoft.BingNews", "Microsoft.BingWeather", "Microsoft.BingFinance",
            "Microsoft.BingSports", "Microsoft.MicrosoftSolitaireCollection", "Microsoft.GamingApp",
            "Microsoft.XboxGamingOverlay", "Microsoft.XboxIdentityProvider", "Microsoft.XboxSpeechToTextOverlay",
            "Microsoft.YourPhone", "Microsoft.Windows.DevHome", "MicrosoftCorporationII.QuickAssist",
            "Microsoft.OutlookForWindows", "microsoft.windowscommunicationsapps", "Microsoft.WindowsFeedbackHub",
            "Microsoft.GetHelp", "Microsoft.WindowsMaps", "Microsoft.WindowsSoundRecorder", "Microsoft.Paint",
            "Microsoft.ScreenSketch", "Microsoft.WindowsCamera", "Microsoft.WindowsTerminal", "Microsoft.WindowsStore");
        Required("Feature", "Recall", "Printing-PrintToPDFServices-Features", "Printing-XPSServices-Features",
            "Microsoft-Hyper-V-All", "Containers-DisposableClientVM", "Microsoft-Windows-Subsystem-Linux", "NetFx3");
        Required("Capability", "Edge.Webview2.Platform", "Browser.InternetExplorer", "Media.WindowsMediaPlayer",
            "App.StepsRecorder", "Microsoft.Windows.WordPad", "MathRecognizer", "Hello.Face.20134",
            "OpenSSH.Client", "OpenSSH.Server");
        foreach (string name in new[] { "Spooler", "DiagTrack", "SysMain", "WSearch", "BITS", "DoSvc", "MapsBroker", "WerSvc",
            "Fax", "RemoteRegistry", "TermService", "bthserv", "WbioSrvc", "wisvc", "PcaSvc" })
            Assert.Single(Catalog.Tweaks, t => t.Service == name);

        var store = Catalog.Packages.Single(p => p.Name == "Microsoft.WindowsStore");
        Assert.Equal(RiskLevel.AvancadoAgressivo, store.RiskLevel);
        Assert.Contains("CRÍTICO", store.Risks);
        Assert.Contains("Game Pass", Catalog.Packages.Single(p => p.Name == "Microsoft.XboxIdentityProvider").Risks);
        foreach (string id in new[] { "Microsoft.WindowsStore", "MicrosoftWindows.Client.AIX" })
            Assert.True(DismCommands.Protected(new("Appx", id + "_1.0.0.0_x64__8wekyb3d8bbwe", "Provisioned", false, "")));
        Assert.True(DismCommands.Protected(new("Capability", "Edge.Webview2.Platform~~~~", "Installed", false, "")));
        Assert.DoesNotContain(Catalog.Packages, p => p.Kind == "Feature" && p.Name == "MicrosoftEdge");
    }

    [Fact]
    public void NumericServicingStackRevisionMapsToTheProtectedFamily()
    {
        const string identity = "Package_for_ServicingStack_10248~31bf3856ad364e35~amd64~~26100.10248.1.15";
        var help = Catalog.Package("Package", identity, identity);
        Assert.Equal("cbs-servicing-stack", help.Id);
        Assert.Equal(identity, help.Technical);
        var item = Catalog.Packages.Single(p => p.Id == help.Id);
        Assert.Equal("Package_for_ServicingStack_{revisao}~*", item.TechnicalImplementation.VersionedPackageName);
        Assert.Contains(item.TechnicalImplementation.VersionedPackageName!, item.ReferenceHelp.Technical);
        Assert.True(DismCommands.Protected(new("Package", identity, "Installed", false, "")));
        Assert.False(Catalog.Package("Package", "Package_for_ServicingStack_other~abc", "").HasMetadata);
        Assert.False(Catalog.Package("Package", "Package_for_ServicingStack_~abc", "").HasMetadata);
    }

    [Fact]
    public void RegistryTargetsIncludePrivacyUiAndMultimediaControls()
    {
        var edits = Catalog.Tweaks.SelectMany(x => x.Edits).ToList();
        foreach (string name in new[] { "AllowTelemetry", "DisabledByGroupPolicy", "PublishUserActivities",
            "DisableTailoredExperiencesWithDiagnosticData", "DisableAIDataAnalysis", "ShowCopilotButton",
            "TurnOffWindowsCopilot", "SystemPaneSuggestionsEnabled", "DisableWindowsSpotlightOnSettings",
            "ShowSyncProviderNotifications", "ConnectedSearchUseWeb", "AutoConnectAllowedOEM", "DisableLocation",
            "RestrictImplicitInkCollection", "RestrictImplicitTextCollection", "AITEnable", "HideFileExt", "Hidden",
            "LaunchTo", "TaskbarAl", "AllowNewsAndInterests", "ChatIcon", "ShowTaskViewButton", "SystemUsesLightTheme",
            "AppsUseLightTheme", "NoWindowMinimizingShortcuts", "HideUnsupportedHardwareNotifications", "MouseSpeed",
            "SystemResponsiveness", "NetworkThrottlingIndex", "GPU Priority", "Priority", "AllowGameDVR",
            "HistoricalCaptureEnabled", "HiberbootEnabled", "DODownloadMode", "EnableVirtualizationBasedSecurity",
            "ExcludeWUDriversInQualityUpdate", "Uninstall{56eb18f8-b008-4cbd-b6d2-8c97fe7e9062}" })
            Assert.Contains(edits, e => e.Name == name);
        Assert.Contains(edits, e => e.Name == "Disabled" && e.Key.EndsWith("Windows Error Reporting") && e.Value is 1);
        Assert.Contains(edits, e => e.Name == "AllowTelemetry" && e.Value is 0);
        Assert.Contains(edits, e => e.Name == "NetworkThrottlingIndex" && e.Value is -1);
        Assert.Contains(edits, e => e.Name == ".jpg" && e.Value is "PhotoViewer.FileAssoc.Tiff");
        Assert.Contains(edits, e => e.Key.EndsWith(@"{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32") && e.Value is "");
        var paths = Catalog.Tweaks.Single(t => t.Id == "priv-remove-onedrive").TechnicalImplementation.RemoveFiles;
        Assert.Equal(new[] { @"Windows\System32\OneDriveSetup.exe", @"Windows\SysWOW64\OneDriveSetup.exe" }, paths);
    }

    [Fact]
    public void PresetReferencesResolveExactlyOnceAcrossAllCategories()
    {
        var index = Catalog.Entries.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(new[] { "Recomendado / Limpo", "Gamer / Baixa Latência", "Workstation / Dev", "Ultra-Lite" },
            Catalog.Presets.Select(p => p.Name));
        foreach (var preset in Catalog.Presets)
        {
            Assert.NotEmpty(preset.Ids);
            Assert.Equal(preset.Ids.Length, preset.Ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            foreach (var id in preset.Ids)
            {
                Assert.True(index.TryGetValue(id, out var entry), id);
                Assert.Equal(id, Assert.IsType<TweakDefinition>(entry).Id);
            }
        }
    }

    [Fact]
    public void OldProfileIdsMigrateWithoutDuplicatingChanges()
    {
        var profile = StudioProfile.Load("""{"Tweaks":{"diagnostics":0,"extensions":0,"onedrive":0,"service-spooler":3}}""");
        Assert.True(profile.MigratedDiagnostics);
        Assert.Equal(0, profile.Tweaks["ui-show-file-extensions"]);
        Assert.Equal(0, profile.Tweaks["priv-remove-onedrive"]);
        Assert.Equal(3, profile.Tweaks["service-spooler"]);
        Assert.False(StudioProfile.Load(profile.Save()).MigratedDiagnostics);
        Assert.Throws<InvalidDataException>(() => StudioProfile.Load("""{"Tweaks":{"extensions":0,"ui-show-file-extensions":0}}"""));
    }

    [Theory]
    [InlineData("Windows 10 Pro", "10.0.19045.1", false, true)]
    [InlineData("Windows 11 Pro", "10.0.22631.1", false, true)]
    [InlineData("Windows 11 Pro", "10.0.26100.3914", false, false)]
    [InlineData("Windows 11 Pro", "10.0.26100.3915", true, false)]
    [InlineData("Windows 11 Home", "10.0.26100.3915", false, false)]
    [InlineData("Windows 11 Pro", "10.0.26200.1", true, false)]
    public void VersionCompatibilityIsReflectedInTheInspector(string edition, string version, bool recall, bool wordPad)
    {
        var console = new ConsoleModel();
        var vm = new StudioViewModel(new StudioSession(console), new Dialogs(), console)
        {
            Primary = new EditionRow(new(1, edition, version, "x64", 100))
        };
        vm.Inspector = Catalog.Tweaks.Single(x => x.Id == "priv-disable-recall-snapshots").Help;
        Assert.Equal(recall, !vm.OutsideSupport);
        vm.Inspector = Catalog.Packages.Single(x => x.Id == "capability-wordpad").ReferenceHelp;
        Assert.Equal(wordPad, !vm.OutsideSupport);
    }

    [Fact]
    public void SearchUsesBilingualAndShortKeywords()
    {
        var console = new ConsoleModel();
        var vm = new StudioViewModel(new StudioSession(console), new Dialogs(), console) { Query = "ia" };
        Assert.Contains(vm.Results, r => r.Help.Id == "priv-disable-recall-snapshots");
        Assert.DoesNotContain(vm.Results, r => r.Help.Id == "service-spooler");
        vm.Query = "print spooler";
        Assert.Contains(vm.Results, r => r.Help.Id == "service-spooler");
        vm.Query = "impressora";
        Assert.Contains(vm.Results, r => r.Help.Id == "feature-print-to-pdf");
    }

    [Fact]
    public void ExportMatchesAllCompiledMetadata()
    {
        using var json = JsonDocument.Parse(Catalog.ExportJson());
        var items = json.RootElement.EnumerateArray().ToArray();
        Assert.Equal(Catalog.Entries.Count(), items.Length);
        foreach (var item in items)
        {
            foreach (string name in new[] { "Id", "Title", "Category", "Subcategory", "WhatItDoes", "Benefits",
                "RisksAndDependencies", "RiskLevel", "SupportedOS", "TechnicalImplementation", "SearchKeywords" })
                Assert.True(item.TryGetProperty(name, out _), name);
            Assert.Contains(item.GetProperty("RiskLevel").GetString(), new[] { "Seguro", "Moderado", "AvancadoAgressivo" });
        }
        var snapshot = Path.Combine(AppContext.BaseDirectory, "Catalogo.json");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllText(snapshot)), JsonNode.Parse(Catalog.ExportJson())),
            "Atualize o arquivo Catalogo.json com export-catalog.ps1 após alterar fichas.");
    }
}
