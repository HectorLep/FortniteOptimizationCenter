using FOC.Core.Catalog;
using FOC.Core.Evaluation;
using FOC.Core.Facts;

namespace FOC.Tests;

[TestClass]
public sealed class CatalogTests
{
    private static LoadedCatalog Real() => CatalogLoader.LoadFile(Path.Combine(AppContext.BaseDirectory, "catalog", "catalogo.json"));

    [TestMethod]
    public void RealCatalog_LoadsWithoutErrors()
    {
        var c = Real();
        var errors = c.Issues.Where(i => i.Severity == IssueSeverity.Error).ToList();
        Assert.AreEqual(0, errors.Count, string.Join(Environment.NewLine, errors));
        Assert.AreEqual(c.Document.Manifests.Count, c.ValidManifests.Count);
        Assert.IsTrue(c.ValidManifests.Count >= 50, "El catálogo debe cubrir los puntos de la auditoría");
    }

    [TestMethod]
    public void RealCatalog_HasEightProfilesIncludingRestore()
    {
        var c = Real();
        Assert.AreEqual(9, c.Document.Profiles.Count);
        Assert.AreEqual(1, c.Document.Profiles.Count(p => p.IsRestore));
    }

    /// <summary>Requisito: la aplicación nunca debe mostrar como compatible un ajuste que no haya verificado.</summary>
    [TestMethod]
    public void WithoutFacts_NothingIsCompatibleAppliedOrAvailable()
    {
        var empty = new FactStore();
        foreach (var e in CompatibilityEvaluator.EvaluateAll(Real().ValidManifests, empty))
        {
            Assert.AreNotEqual(CompatibilityStatus.Compatible, e.Compatibility, e.Manifest.Id);
            Assert.AreNotEqual(OptimizationState.Aplicado, e.State, e.Manifest.Id);
            Assert.AreNotEqual(OptimizationState.Disponible, e.State, e.Manifest.Id);
        }
    }

    [TestMethod]
    public void RealCatalog_AutomatableItemsHaveActionsAndManualFallback()
    {
        foreach (var m in Real().ValidManifests.Where(m => m.Application.Mode == ApplicationMode.Automatizable))
        {
            Assert.IsTrue(m.Application.AllActions().Count > 0, m.Id);
            Assert.IsTrue(m.Reversion.Steps.Count > 0, m.Id);
        }
    }

    [TestMethod]
    public void RealCatalog_NoAmdOnlyEntriesRemain_AndSecurityIsNeverAutomated()
    {
        var c = Real();
        Assert.IsFalse(c.ValidManifests.Any(m => m.Id.StartsWith("AMD-")));
        // Única excepción permitida: SEC-VBS-01, experimental, con advertencia, administrador y reinicio.
        foreach (var m in c.ValidManifests.Where(m => m.Category == ModuleKind.Seguridad && m.Id != "SEC-VBS-01"))
            Assert.AreNotEqual(ApplicationMode.Automatizable, m.Application.Mode, m.Id);
        var vbs = c.ValidManifests.Single(m => m.Id == "SEC-VBS-01");
        Assert.IsTrue(vbs.RequiresAbTest && vbs.Risk >= RiskLevel.Medio && vbs.RequiresReboot);
    }

    [TestMethod]
    public void RealCatalog_NoActionTouchesSecurityOrGameFiles()
    {
        foreach (var m in Real().ValidManifests)
            foreach (var a in new[] { m.Application.Action, m.Reversion.Action }.Where(a => a is not null))
            {
                Assert.IsTrue(ManifestValidator.AllowedActionTypes.Contains(a!.Type), m.Id);
                if (a.Type == "IniValue") { Assert.AreEqual("FortniteGameUserSettings", a.Parameters["file"], m.Id); continue; }
                foreach (var v in a.Parameters.Values)
                {
                    Assert.IsFalse(v.Contains("Defender", StringComparison.OrdinalIgnoreCase), m.Id);
                    Assert.IsFalse(v.Contains("EasyAntiCheat", StringComparison.OrdinalIgnoreCase), m.Id);
                    // Solo el ini de configuración del usuario; nunca archivos del juego.
                    Assert.IsTrue(v == "FortniteGameUserSettings" || !v.Contains("Fortnite", StringComparison.OrdinalIgnoreCase), m.Id);
                }
            }
    }
}

[TestClass]
public sealed class ValidatorTests
{
    private static OptimizationManifest Valid(string id = "WIN-TEST-01", ActionSpec? act = null, ActionSpec? rev = null,
        ApplicationMode mode = ApplicationMode.Manual, string? uri = null, Recommendation rec = Recommendation.Opcional,
        string? reason = null, bool admin = false, bool reboot = false) => new()
    {
        Id = id, Name = "Prueba", Description = "d", Section = "s", ExpectedImpact = "i", RecommendedTest = "t", ProposedState = "p",
        Recommendation = rec, RecommendationReason = reason, RequiresAdmin = admin, RequiresReboot = reboot,
        Evidence = new Evidence { Level = EvidenceLevel.Media, Summary = "e" },
        Compatibility = [new Condition { Fact = "os.build", Op = "gte", Value = "22000" }],
        Detection = new Detection { Method = "m", AppliedWhen = [new Condition { Fact = "win.gameMode", Op = "isTrue" }] },
        Application = new ApplicationSpec { Mode = mode, Steps = ["a"], Action = act, SettingsUri = uri },
        Reversion = new ApplicationSpec { Mode = mode, Steps = ["r"], Action = rev },
    };

    private static bool HasError(OptimizationManifest m) => ManifestValidator.ValidateManifest(m).Any(i => i.Severity == IssueSeverity.Error);

    [TestMethod] public void ValidManifest_HasNoErrors() => Assert.IsFalse(HasError(Valid()));

    [TestMethod]
    public void RejectsUnknownActionType_SuchAsCommands()
    {
        var cmd = new ActionSpec { Type = "Command", Parameters = new() { ["cmd"] = "powershell -c whoami" } };
        Assert.IsTrue(HasError(Valid(act: cmd, rev: cmd, mode: ApplicationMode.Automatizable)));
    }

    [TestMethod]
    public void RejectsRegistryOutsideAllowlistOrInHklm()
    {
        ActionSpec Reg(string hive, string key) => new() { Type = "RegistryValue", Parameters = new() { ["hive"] = hive, ["key"] = key, ["name"] = "X", ["kind"] = "DWord", ["value"] = "0" } };
        var ok = Reg("HKCU", @"System\GameConfigStore");
        Assert.IsFalse(HasError(Valid(act: ok, rev: ok, mode: ApplicationMode.Automatizable)));
        Assert.IsTrue(HasError(Valid(act: Reg("HKLM", @"System\GameConfigStore"), rev: ok, mode: ApplicationMode.Automatizable)));
        Assert.IsTrue(HasError(Valid(act: Reg("HKCU", @"Software\Microsoft\Windows Defender"), rev: ok, mode: ApplicationMode.Automatizable)));
        Assert.IsTrue(HasError(Valid(act: Reg("HKCU", @"System\GameConfigStore\..\..\Run"), rev: ok, mode: ApplicationMode.Automatizable)));
    }

    [TestMethod]
    public void RejectsShellMetacharactersInParameters()
    {
        var bad = new ActionSpec { Type = "PowerSetting", Parameters = new() { ["subgroup"] = "2a737441-1930-4402-8d77-b2bebba308a3", ["setting"] = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226", ["acValue"] = "0 & calc" } };
        Assert.IsTrue(HasError(Valid(act: bad, rev: bad, mode: ApplicationMode.Automatizable)));
    }

    [TestMethod]
    public void RejectsNonSettingsUris()
    {
        Assert.IsFalse(HasError(Valid(uri: "ms-settings:startupapps")));
        Assert.IsFalse(HasError(Valid(uri: "windowsdefender://threatsettings")));
        Assert.IsTrue(HasError(Valid(uri: "https://example.com")));
        Assert.IsTrue(HasError(Valid(uri: "file:///C:/Windows/System32/cmd.exe")));
        Assert.IsTrue(HasError(Valid(uri: "ms-settings:startupapps&calc")));
    }

    [TestMethod]
    public void AutomatableWithoutActions_IsRejected()
    {
        Assert.IsTrue(HasError(Valid(act: null, rev: null, mode: ApplicationMode.Automatizable)));
    }

    [TestMethod]
    public void HklmOnlyExactAllowlistedValues_AndRequiresAdmin()
    {
        ActionSpec H(string key, string name) => new() { Type = "RegistryValue", Parameters = new() { ["hive"] = "HKLM", ["key"] = key, ["name"] = name, ["kind"] = "DWord", ["value"] = "1" } };
        var ok = H(@"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff");
        Assert.IsTrue(HasError(Valid(act: ok, mode: ApplicationMode.Automatizable)), "Sin declarar administrador");
        Assert.IsFalse(HasError(Valid(act: ok, mode: ApplicationMode.Automatizable, admin: true)));
        Assert.IsTrue(HasError(Valid(act: H(@"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "OtroValor"), mode: ApplicationMode.Automatizable, admin: true)));
        Assert.IsTrue(HasError(Valid(act: H(@"SOFTWARE\Policies\Microsoft\Windows Defender", "DisableAntiSpyware"), mode: ApplicationMode.Automatizable, admin: true)));
        Assert.IsTrue(HasError(Valid(act: H(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management", "PagingFiles"), mode: ApplicationMode.Automatizable, admin: true)));
    }

    [TestMethod]
    public void PageFileAction_MustDeclareAdminAndReboot_AndNeverTouchC()
    {
        var pf = new ActionSpec { Type = "PageFile", Parameters = new() { ["drive"] = "E", ["mode"] = "SystemManaged" } };
        Assert.IsTrue(HasError(Valid(act: pf, rev: pf, mode: ApplicationMode.Automatizable)));
        Assert.IsFalse(HasError(Valid(act: pf, rev: pf, mode: ApplicationMode.Automatizable, admin: true, reboot: true)));
        var c = new ActionSpec { Type = "PageFile", Parameters = new() { ["drive"] = "C", ["mode"] = "None" } };
        Assert.IsTrue(HasError(Valid(act: c, rev: pf, mode: ApplicationMode.Automatizable, admin: true, reboot: true)));
    }

    [TestMethod]
    public void RejectsBadIdsUnknownOperatorsAndDiscardedWithoutReason()
    {
        Assert.IsTrue(HasError(Valid(id: "rm -rf")));
        var m = Valid();
        m.Compatibility.Add(new Condition { Fact = "os.build", Op = "exec", Value = "x" });
        Assert.IsTrue(HasError(m));
        Assert.IsTrue(HasError(Valid(rec: Recommendation.NoRecomendado, reason: null)));
    }

    [TestMethod]
    public void Loader_RejectsUnknownJsonProperties()
    {
        const string json = """{ "schemaVersion": 1, "manifests": [], "command": "calc.exe" }""";
        Assert.ThrowsExactly<InvalidDataException>(() => CatalogLoader.LoadJson(json));
    }

    [TestMethod]
    public void Loader_ExcludesInvalidManifestsButKeepsTheRest()
    {
        const string json = """
        { "schemaVersion": 1, "manifests": [
          { "id": "WIN-OK-01", "name": "ok", "description": "d", "category": "Windows", "section": "s", "expectedImpact": "i", "recommendedTest": "t", "proposedState": "p",
            "recommendation": "Opcional", "evidence": { "level": "Media", "summary": "e" },
            "compatibility": [ { "fact": "os.build", "op": "gte", "value": "1" } ],
            "detection": { "method": "m", "appliedWhen": [ { "fact": "win.gameMode", "op": "isTrue" } ] },
            "application": { "mode": "Manual", "steps": ["a"] }, "reversion": { "mode": "Manual", "steps": ["r"] } },
          { "id": "WIN-BAD-01", "name": "", "description": "d", "category": "Windows", "section": "s", "expectedImpact": "i", "recommendation": "Opcional",
            "evidence": { "level": "Media", "summary": "e" }, "application": { "mode": "Manual", "steps": [] }, "reversion": { "mode": "Manual", "steps": [] } }
        ] }
        """;
        var c = CatalogLoader.LoadJson(json);
        Assert.AreEqual(1, c.ValidManifests.Count);
        Assert.AreEqual("WIN-OK-01", c.ValidManifests[0].Id);
        Assert.IsTrue(c.HasErrors);
    }

    [TestMethod]
    public void Profiles_CannotIncludeDiscardedItems()
    {
        var doc = new CatalogDocument
        {
            SchemaVersion = 1,
            Manifests = [Valid("WIN-DISC-01", rec: Recommendation.NoRecomendado, reason: "no")],
            Profiles = [new ProfileDefinition { Id = "p", Name = "P", Metric = "m", Items = ["WIN-DISC-01"] }]
        };
        Assert.IsTrue(ManifestValidator.Validate(doc).Any(i => i.Severity == IssueSeverity.Error && i.ManifestId.StartsWith("perfil")));
    }
}
