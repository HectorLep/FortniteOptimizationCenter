using FOC.Core.Catalog;
using FOC.Core.Competition;
using FOC.Core.Execution;

namespace FOC.Tests;

[TestClass]
public sealed class CompetitionTests
{
    private static LoadedCatalog Cat() => CatalogLoader.LoadFile(Path.Combine(AppContext.BaseDirectory, "catalog", "catalogo.json"));

    [TestMethod]
    [DataRow("svchost", null)]
    [DataRow("dwm", null)]
    [DataRow("explorer", null)]
    [DataRow("MsMpEng", null)]
    [DataRow("NVDisplay.Container", null)]
    [DataRow("nvcontainer", null)]
    [DataRow("EpicGamesLauncher", null)]
    [DataRow("EasyAntiCheat_EOS", null)]
    [DataRow("FortniteClient-Win64-Shipping", null)]
    [DataRow("claude", null)]
    [DataRow("WindowsTerminal", null)]
    [DataRow("cualquiera", @"C:\Windows\System32\cualquiera.exe")]
    [DataRow("helper", @"F:\Epic Games\Fortnite\FortniteGame\Binaries\Win64\helper.exe")]
    public void ProtectedProcesses_AreNeverClosable(string name, string? path)
    {
        Assert.IsTrue(CompetitionPolicy.IsProtected(name, path));
        Assert.AreEqual(ProcessClass.Protegido, CompetitionPolicy.Classify(name, path, otherSession: false, memMB: 5000, hasWindow: true));
    }

    [TestMethod]
    public void KnownHeavyApps_AreCheckedAndForceable()
    {
        foreach (var n in new[] { "chrome", "msedge", "brave", "Docker Desktop", "com.docker.backend", "RobloxPlayerBeta", "ChatGPT", "Code", "Spotify", "lghub", "LogiOptionsPlus", "Discord" })
        {
            var c = CompetitionPolicy.Classify(n, $@"C:\Program Files\X\{n}.exe", false, 10, false);
            Assert.AreEqual(ProcessClass.Conocido, c, n);
            Assert.IsTrue(CompetitionPolicy.MayForceKill(c), n);
        }
    }

    [TestMethod]
    public void OtherSession_IsProtected_EvenIfKnown() =>
        Assert.AreEqual(ProcessClass.Protegido, CompetitionPolicy.Classify("chrome", @"C:\Program Files\Google\Chrome\chrome.exe", otherSession: true, memMB: 900, hasWindow: true));

    [TestMethod]
    public void UnknownApps_OnlyBigWithWindow_AndNeverForced()
    {
        Assert.AreEqual(ProcessClass.Protegido, CompetitionPolicy.Classify("tool", @"D:\apps\tool.exe", false, 80, true));
        Assert.AreEqual(ProcessClass.Protegido, CompetitionPolicy.Classify("tool", @"D:\apps\tool.exe", false, 400, false));
        Assert.AreEqual(ProcessClass.Otro, CompetitionPolicy.Classify("WINWORD", @"C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE", false, 400, true));
        Assert.IsFalse(CompetitionPolicy.MayForceKill(ProcessClass.Otro));
    }

    [TestMethod]
    public void UnknownApps_OverRealUsageThreshold_ArePreChecked()
    {
        // El caso real: longshot.exe al 34,1 % de CPU y 3.342 MB de RAM, no reconocido.
        Assert.AreEqual(ProcessClass.Pesado, CompetitionPolicy.Classify("longshot", @"D:\Juegos\longshot\longshot.exe", false, 3342, true, 34.1));
        Assert.AreEqual(ProcessClass.Pesado, CompetitionPolicy.Classify("tool", @"D:\apps\tool.exe", false, 120, false, 10.5), "solo CPU");
        Assert.AreEqual(ProcessClass.Pesado, CompetitionPolicy.Classify("tool", @"D:\apps\tool.exe", false, 501, false, 0), "solo RAM, sin ventana");
        Assert.AreEqual(ProcessClass.Protegido, CompetitionPolicy.Classify("tool", @"D:\apps\tool.exe", false, 500, false, 10), "en el umbral exacto no cuenta");
        Assert.IsTrue(new FOC.Windows.Execution.RunningApp("longshot", "x", ProcessClass.Pesado, 1, 3342, true, null, null, 34.1).DefaultChecked);
        Assert.IsFalse(new FOC.Windows.Execution.RunningApp("WINWORD", "x", ProcessClass.Otro, 1, 400, true, null, null, 1).DefaultChecked);

        // Pesadas con ventana: no se fuerzan (podrían pedir guardar); sin ventana, sí.
        Assert.IsFalse(CompetitionPolicy.MayForceKill(ProcessClass.Pesado, hasWindow: true));
        Assert.IsTrue(CompetitionPolicy.MayForceKill(ProcessClass.Pesado, hasWindow: false));
        var why = CompetitionPolicy.HeavyReason(34.1, 3342);
        StringAssert.Contains(why, "% de CPU");
        StringAssert.Contains(why, "MB de RAM");
        Assert.AreEqual("", CompetitionPolicy.HeavyReason(2, 100));
    }

    [TestMethod]
    [DataRow("devenv")]
    [DataRow("rider64")]
    [DataRow("Cursor")]
    [DataRow("idea64")]
    [DataRow("dotnet")]
    [DataRow("python")]
    public void DevTools_AreNeverPreCheckedByUsage(string name)
    {
        var c = CompetitionPolicy.Classify(name, $@"C:\Program Files\X\{name}.exe", false, 4000, true, 60);
        Assert.AreEqual(ProcessClass.Otro, c);
        Assert.IsFalse(new FOC.Windows.Execution.RunningApp(name, name, c, 1, 4000, true, null, null, 60).DefaultChecked);
    }

    [TestMethod]
    [DataRow("svchost", null)]
    [DataRow("MsMpEng", null)]
    [DataRow("EasyAntiCheat_EOS", null)]
    [DataRow("FortniteClient-Win64-Shipping", null)]
    [DataRow("EpicGamesLauncher", null)]
    [DataRow("NVDisplay.Container", null)]
    [DataRow("WindowsTerminal", null)]
    [DataRow("claude", null)]
    [DataRow("algo", @"C:\Windows\System32\algo.exe")]
    public void ProtectedProcesses_NeverHeavy_NeverForceKillable(string name, string? path)
    {
        Assert.AreEqual(ProcessClass.Protegido, CompetitionPolicy.Classify(name, path, false, 9000, false, 99));
        Assert.IsFalse(CompetitionPolicy.MayForceKillManually(name, path, otherSession: false));
    }

    [TestMethod]
    public void ManualForceKill_AnyUserApp_ButNotOtherSessionOrInfoOnly()
    {
        Assert.IsTrue(CompetitionPolicy.MayForceKillManually("longshot", @"D:\Juegos\longshot.exe", false));
        Assert.IsTrue(CompetitionPolicy.MayForceKillManually("chrome", @"C:\Program Files\Google\Chrome\Application\chrome.exe", false));
        Assert.IsFalse(CompetitionPolicy.MayForceKillManually("longshot", @"D:\Juegos\longshot.exe", otherSession: true));
        Assert.IsFalse(CompetitionPolicy.MayForceKillManually("vmmemWSL", null, false));
    }

    [TestMethod]
    public void VirtualMachineMemory_IsInformativeOnly() =>
        Assert.AreEqual(ProcessClass.SoloInformativo, CompetitionPolicy.Classify("vmmemWSL", null, true, 1100, false));

    [TestMethod]
    public void Reopen_OnlyValidatedExecutables()
    {
        Assert.IsTrue(CompetitionPolicy.IsReopenable(@"C:\Program Files\Google\Chrome\Application\chrome.exe"));
        Assert.IsFalse(CompetitionPolicy.IsReopenable(@"C:\Windows\System32\cmd.exe"));
        Assert.IsFalse(CompetitionPolicy.IsReopenable(@"relative\chrome.exe"));
        Assert.IsFalse(CompetitionPolicy.IsReopenable(@"C:\x\script.bat"));
        Assert.IsFalse(CompetitionPolicy.IsReopenable(null));
        Assert.IsFalse(CompetitionPolicy.ShouldOfferReopen("com.docker.backend", true));
        Assert.IsTrue(CompetitionPolicy.ShouldOfferReopen("Discord", false));
        Assert.IsFalse(CompetitionPolicy.ShouldOfferReopen("desconocida", false));
    }

    [TestMethod]
    public void Store_RoundTrip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "foc-comp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var st = new CompetitionStore(dir);
            st.SaveState(new CompetitionState { Active = true, ActivatedAt = DateTimeOffset.Now, AppliedIds = ["WIN-FX-01"] });
            st.SaveClosedApps([new ClosedApp { Name = "chrome", Display = "Google Chrome", Path = @"C:\c\chrome.exe" }]);
            Assert.IsTrue(st.LoadState().Active);
            CollectionAssert.AreEqual(new[] { "WIN-FX-01" }, st.LoadState().AppliedIds);
            Assert.AreEqual("chrome", st.LoadClosedApps().Single().Name);
            Assert.IsTrue(File.Exists(Path.Combine(dir, "session_closed_apps.json")));
            st.ClearClosedApps();
            Assert.AreEqual(0, st.LoadClosedApps().Count);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void CompetitionProfile_IsSafeAndAutomatable()
    {
        var cat = Cat();
        var p = cat.Document.Profiles.Single(x => x.Id == CompetitionPolicy.ProfileId);
        string[] expected = ["WIN-DISP-01", "WIN-CAP-01", "WIN-AI-01", "WIN-WIDGETS-01", "WIN-FX-01", "WIN-START-01", "WIN-GAME-01", "FN-RENDER-01", "FN-NV-01"];
        CollectionAssert.AreEquivalent(expected, p.Items.ToArray());
        foreach (var id in p.Items)
        {
            var m = cat.ValidManifests.Single(x => x.Id == id);
            Assert.AreEqual(ApplicationMode.Automatizable, m.Application.Mode, id);
            Assert.IsFalse(m.RequiresAbTest, id + " no puede ser experimental");
            Assert.IsTrue(m.Risk <= RiskLevel.Bajo, id);
            Assert.IsFalse(m.RequiresReboot, id);
        }
    }

    [TestMethod]
    public void CompetitionProfile_ApplyAndExitOnFakeSystem_RestoresExactly()
    {
        var cat = Cat();
        var sys = new FakeSystem();
        sys.Run.Add("Roblox");
        sys.Ini["D3DRHIPreference|PreferredFeatureLevel"] = "sm6";
        sys.Ini["/Script/FortniteGame.FortGameUserSettings|LatencyTweak2"] = "1";
        sys.Reg[@"HKCU\Control Panel\Desktop\WindowMetrics\MinAnimate"] = ("String", "1");
        var before = sys.Reg.ToDictionary(k => k.Key, k => k.Value);
        var beforeIni = sys.Ini.ToDictionary(k => k.Key, k => k.Value);
        var dir = Path.Combine(Path.GetTempPath(), "foc-comp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var engine = new ChangeEngine(sys, dir, null);
            var ids = cat.Document.Profiles.Single(x => x.Id == CompetitionPolicy.ProfileId).Items;
            foreach (var id in ids)
            {
                var r = engine.Apply(cat.ValidManifests.Single(m => m.Id == id), null);
                Assert.AreEqual(ChangeOutcome.Aplicado, r.Outcome, $"{id}: {r.Message}");
            }
            Assert.AreEqual(100, sys.Hz);
            Assert.AreEqual("es31", sys.Ini["D3DRHIPreference|PreferredFeatureLevel"]);
            Assert.AreEqual("2", sys.Ini["/Script/FortniteGame.FortGameUserSettings|LatencyTweak2"]);
            Assert.AreEqual("0", sys.Reg[@"HKCU\Control Panel\Desktop\WindowMetrics\MinAnimate"].Value);

            // Salir conservando los permanentes (100 Hz y capturas).
            foreach (var id in ids.Where(i => !CompetitionPolicy.PermanentByDefault.Contains(i)))
                Assert.AreEqual(ChangeOutcome.Revertido, engine.Revert(id, force: false).Outcome, id);
            Assert.AreEqual(100, sys.Hz);
            Assert.AreEqual("1", sys.Ini["/Script/FortniteGame.FortGameUserSettings|LatencyTweak2"]);
            Assert.AreEqual("sm6", sys.Ini["D3DRHIPreference|PreferredFeatureLevel"]);
            Assert.AreEqual("1", sys.Reg[@"HKCU\Control Panel\Desktop\WindowMetrics\MinAnimate"].Value);
            Assert.IsTrue(engine.HasActiveRecord("WIN-DISP-01"));

            foreach (var id in CompetitionPolicy.PermanentByDefault) engine.Revert(id, false);
            Assert.AreEqual(60, sys.Hz);
            // Todo vuelve exactamente al estado inicial (las entradas creadas se eliminan).
            CollectionAssert.AreEquivalent(before.Keys.ToArray(), sys.Reg.Keys.Where(k => !k.Contains("StartupApproved")).ToArray());
            CollectionAssert.AreEquivalent(beforeIni.ToArray(), sys.Ini.ToArray());
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void IniOps_BlockedWhileFortniteRuns()
    {
        var sys = new FakeSystem { FortniteRunning = true };
        sys.Ini["/Script/FortniteGame.FortGameUserSettings|LatencyTweak2"] = "1";
        var r = new ChangeEngine(sys, Path.Combine(Path.GetTempPath(), "foc-x-" + Guid.NewGuid().ToString("N")), null).Apply(Cat().ValidManifests.Single(m => m.Id == "FN-NV-01"), null);
        Assert.AreEqual(ChangeOutcome.Bloqueado, r.Outcome);
    }
}
