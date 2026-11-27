using FOC.Core.Catalog;
using FOC.Core.Execution;
using FOC.Core.Games;
using FOC.Windows.Execution;

namespace FOC.Tests;

[TestClass]
public sealed class DebloatTests
{
    private static LoadedCatalog Cat() => CatalogLoader.LoadFile(Path.Combine(AppContext.BaseDirectory, "catalog", "catalogo.json"));
    private static string Tmp() => Path.Combine(Path.GetTempPath(), "foc-d-" + Guid.NewGuid().ToString("N"));
    private const string Consolidator = @"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator";

    [TestMethod]
    public void NewManifests_AreValid_AndNoErrors()
    {
        var cat = Cat();
        foreach (var id in new[] { "WIN-BGAPPS-01", "WIN-CONTENT-01", "WIN-TELEM-02", "WIN-ACT-01", "WIN-TASKS-01", "WIN-DO-01", "WIN-SEARCH-01", "WIN-MENU-01",
                                   "APP-EDGE-01", "APP-CHROME-01", "APP-HWACC-01", "APP-DISCORD-01", "FN-COMP-01" })
            Assert.IsNotNull(cat.ValidManifests.SingleOrDefault(m => m.Id == id), id + " debe ser válido");
        Assert.AreEqual(0, cat.Issues.Count(i => i.Severity == IssueSeverity.Error), string.Join("\n", cat.Issues));
    }

    [TestMethod]
    public void Tasks_OnlyAllowlisted_MissingSkipped_AndRevertRestores()
    {
        var sys = new FakeSystem();
        sys.Tasks[Consolidator] = true;
        sys.Tasks[@"\Microsoft\Windows\Autochk\Proxy"] = false;   // ya deshabilitada: no se toca
        var m = Cat().ValidManifests.Single(x => x.Id == "WIN-TASKS-01");
        var ops = ChangeEngine.Plan(m, sys);
        Assert.AreEqual(2, ops.Count, "solo las tareas que existen");
        var dir = Tmp();
        try
        {
            var engine = new ChangeEngine(sys, dir, null);
            Assert.AreEqual(ChangeOutcome.Aplicado, engine.Apply(m, null, elevated: true).Outcome);
            Assert.IsFalse(sys.Tasks[Consolidator]);
            Assert.AreEqual(1, engine.LoadRecord("WIN-TASKS-01")!.Ops.Count, "la que ya estaba deshabilitada no se registra");
            Assert.AreEqual(ChangeOutcome.Revertido, engine.Revert("WIN-TASKS-01").Outcome);
            Assert.IsTrue(sys.Tasks[Consolidator]);
            Assert.IsFalse(sys.Tasks[@"\Microsoft\Windows\Autochk\Proxy"]);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void Tasks_UpdateAndSecurityTasks_AreNeverAllowed()
    {
        foreach (var t in ManifestValidator.AllowedTasks)
        {
            StringAssert.DoesNotMatch(t, new System.Text.RegularExpressions.Regex("UpdateOrchestrator|WindowsUpdate|WaaSMedic|Defender|InstallService|Backup\\\\|SystemRestore", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        }
        var sandbox = new WindowsSystemAccess(@"Software\FortniteOptimizationCenter\Pruebas\Tareas");
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => sandbox.SetTaskEnabled(@"\Microsoft\Windows\WindowsUpdate\Scheduled Start", false));
    }

    [TestMethod]
    public void Discord_BlockedWhileOpen_AppliesAndReverts_MissingAppPlansNothing()
    {
        var m = Cat().ValidManifests.Single(x => x.Id == "APP-DISCORD-01");
        var none = new FakeSystem();
        Assert.AreEqual(0, ChangeEngine.Plan(m, none).Count, "Discord no instalado: nada que cambiar");

        var sys = new FakeSystem();
        sys.Json["DiscordSettings"] = new() { ["enableHardwareAcceleration"] = "true", ["IS_MAXIMIZED"] = "true" };
        var dir = Tmp();
        try
        {
            var engine = new ChangeEngine(sys, dir, null);
            sys.Running.Add("Discord");
            Assert.AreEqual(ChangeOutcome.Bloqueado, engine.Apply(m, null).Outcome, "con Discord abierto no se toca");
            sys.Running.Clear();
            Assert.AreEqual(ChangeOutcome.Aplicado, engine.Apply(m, null).Outcome);
            Assert.AreEqual("false", sys.Json["DiscordSettings"]["enableHardwareAcceleration"]);
            Assert.AreEqual("true", sys.Json["DiscordSettings"]["IS_MAXIMIZED"], "el resto no cambia");
            Assert.AreEqual(ChangeOutcome.Revertido, engine.Revert("APP-DISCORD-01").Outcome);
            Assert.AreEqual("true", sys.Json["DiscordSettings"]["enableHardwareAcceleration"]);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void Json_RealFileInSandbox_PreservesOtherKeys()
    {
        var file = Path.Combine(Path.GetTempPath(), "foc-discord-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(file, "{\n  \"BACKGROUND_COLOR\": \"#f3f3f4\",\n  \"enableHardwareAcceleration\": true,\n  \"WINDOW_BOUNDS\": { \"x\": 1, \"y\": 2 }\n}");
        try
        {
            var sys = new WindowsSystemAccess(@"Software\FortniteOptimizationCenter\Pruebas\Json");
            sys.SetSandboxJson("DiscordSettings", file);
            Assert.AreEqual("true", sys.ReadJson("DiscordSettings", "enableHardwareAcceleration").Value);
            sys.WriteJson("DiscordSettings", "enableHardwareAcceleration", "false");
            Assert.AreEqual("false", sys.ReadJson("DiscordSettings", "enableHardwareAcceleration").Value);
            var text = File.ReadAllText(file);
            StringAssert.Contains(text, "#f3f3f4");
            StringAssert.Contains(text, "WINDOW_BOUNDS");
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => sys.WriteJson("DiscordSettings", "token", "x"));
        }
        finally { File.Delete(file); }
    }

    [TestMethod]
    public void BrowserAndDesktopPrefixes_OnlyListedNames()
    {
        Assert.IsTrue(ManifestValidator.IsRegistryTargetAllowed("HKCU", @"Software\Policies\Microsoft\Edge", "StartupBoostEnabled", out var adm) && adm);
        Assert.IsFalse(ManifestValidator.IsRegistryTargetAllowed("HKCU", @"Software\Policies\Microsoft\Edge", "SmartScreenEnabled", out _));
        Assert.IsFalse(ManifestValidator.IsRegistryTargetAllowed("HKCU", @"Software\Policies\Microsoft\Edge\Recommended", "StartupBoostEnabled", out _));
        Assert.IsFalse(ManifestValidator.IsRegistryTargetAllowed("HKCU", @"Software\Policies\Google\Chrome", "SafeBrowsingProtectionLevel", out _));
        Assert.IsTrue(ManifestValidator.IsRegistryTargetAllowed("HKCU", @"Control Panel\Desktop", "MenuShowDelay", out adm) && !adm);
        Assert.IsFalse(ManifestValidator.IsRegistryTargetAllowed("HKCU", @"Control Panel\Desktop", "ScreenSaveActive", out _));
        Assert.IsFalse(ManifestValidator.IsRegistryTargetAllowed("HKCU", @"Control Panel\Desktop\Colors", "Window", out _));
        Assert.IsTrue(ManifestValidator.IsRegistryTargetAllowed("HKCU", @"Control Panel\Desktop\WindowMetrics", "MinAnimate", out _));
    }

    [TestMethod]
    public void FortniteCompetitive_TenIniKeys_BlockedWhileFortniteRuns()
    {
        var m = Cat().ValidManifests.Single(x => x.Id == "FN-COMP-01");
        var sys = new FakeSystem();
        var ops = ChangeEngine.Plan(m, sys);
        Assert.AreEqual(10, ops.Count);
        Assert.IsTrue(ops.All(o => o.Kind == OpKind.Ini));
        sys.FortniteRunning = true;
        var dir = Tmp();
        try { Assert.AreEqual(ChangeOutcome.Bloqueado, new ChangeEngine(sys, dir, null).Apply(m, null).Outcome); }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void AppPaths_WorkWithoutAuditOrBackupFolders()
    {
        var root = Path.Combine(Path.GetTempPath(), "foc-p-" + Guid.NewGuid().ToString("N"));
        try
        {
            var p = new FOC.Core.Infrastructure.AppPaths(root, Path.Combine(root, "no-existe-auditoria"), null);
            p.EnsureCreated();
            Assert.IsTrue(Path.IsPathRooted(p.BackupsRoot));
            Assert.IsFalse(p.BackupsRoot.StartsWith(@"D:\", StringComparison.OrdinalIgnoreCase) && !Directory.Exists(p.BackupsRoot), "nunca una letra fija inexistente");
            Assert.IsFalse(Directory.Exists(p.AuditDocs));
            Assert.IsTrue(p.IsAllowedToOpen(p.Logs));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    public void GameLibrary_AndAppxCatalog()
    {
        foreach (var exe in new[] { "FortniteClient-Win64-Shipping", "tlou-i.exe", "GhostOfTsushima", "b1-Win64-Shipping", "GoWR" })
            Assert.IsTrue(GameLibrary.IsGame(exe), exe);
        Assert.IsFalse(GameLibrary.IsGame("chrome"));
        foreach (var keep in new[] { "Microsoft.WindowsStore", "Microsoft.GamingApp", "Microsoft.XboxGamingOverlay", "Microsoft.WindowsCalculator", "Microsoft.WindowsTerminal", "Microsoft.DesktopAppInstaller" })
            Assert.IsFalse(AppxCatalog.IsAllowed(keep), keep);
        var cat = Cat();
        foreach (var (_, info) in GameLibrary.Apps)
            foreach (var id in info.ManifestIds) Assert.IsNotNull(cat.ValidManifests.SingleOrDefault(m => m.Id == id), id);
    }
}
