using FOC.Core.Audit;
using FOC.Core.Catalog;
using FOC.Core.Execution;
using FOC.Windows.Execution;
using Microsoft.Win32;

namespace FOC.Tests;

/// <summary>Sistema simulado en memoria: permite probar el motor sin tocar Windows.</summary>
internal sealed class FakeSystem : ISystemAccess
{
    public readonly Dictionary<string, (string Kind, string Value)> Reg = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, string> Ini = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<string> Run = [];
    public int Hz = 60, MaxHz = 100;
    public bool FortniteRunning;
    public string? FailOnWriteName;
    public bool SilentlyIgnoreWrites;

    private static string K(string h, string k, string n) => $@"{h}\{k}\{n}";
    public ReadValue ReadRegistry(string hive, string key, string name) => Reg.TryGetValue(K(hive, key, name), out var v) ? new(true, v.Kind, v.Value) : new(false, null, null);
    public void WriteRegistry(string hive, string key, string name, string kind, string value)
    {
        if (name == FailOnWriteName) throw new UnauthorizedAccessException("simulado: acceso denegado");
        if (!SilentlyIgnoreWrites) Reg[K(hive, key, name)] = (kind, value);
    }
    public void DeleteRegistryValue(string hive, string key, string name) => Reg.Remove(K(hive, key, name));
    public IReadOnlyList<string> UserRunEntries() => Run;
    public ReadValue ReadIni(string f, string s, string k) => Ini.TryGetValue($"{s}|{k}", out var v) ? new(true, "String", v) : new(false, null, null);
    public void WriteIni(string f, string s, string k, string? v) { if (v is null) Ini.Remove($"{s}|{k}"); else Ini[$"{s}|{k}"] = v; }
    public string? BackupFile(string fileId, string destDir) => null;
    public int? CurrentRefreshHz() => Hz;
    public int? MaxRefreshHz() => MaxHz;
    public void SetRefreshHz(int hz) => Hz = hz;
    public readonly Dictionary<(Guid, Guid), uint> Power = [];
    public uint? ReadPowerAc(Guid a, Guid b) => Power.TryGetValue((a, b), out var v) ? v : 1;
    public void WritePowerAc(Guid a, Guid b, uint v) => Power[(a, b)] = v;
    public readonly HashSet<string> Running = new(StringComparer.OrdinalIgnoreCase);
    public bool IsProcessRunning(string n) => (FortniteRunning && n == ChangeEngine.FortniteProcess) || Running.Contains(n);

    /// <summary>Archivos JSON simulados: fileId → (clave → valor). Ausente = la app no está instalada.</summary>
    public readonly Dictionary<string, Dictionary<string, string>> Json = new(StringComparer.Ordinal);
    public ReadValue ReadJson(string f, string k) => !Json.TryGetValue(f, out var d) ? new(false, ChangeEngine.JsonNoFile, null) : d.TryGetValue(k, out var v) ? new(true, "String", v) : new(false, null, null);
    public void WriteJson(string f, string k, string? v) { var d = Json[f]; if (v is null) d.Remove(k); else d[k] = v; }

    public readonly Dictionary<string, bool> Tasks = new(StringComparer.OrdinalIgnoreCase);
    public bool? ReadTaskEnabled(string p) => Tasks.TryGetValue(p, out var e) ? e : null;
    public void SetTaskEnabled(string p, bool e) { if (!Tasks.ContainsKey(p)) throw new IOException("no existe"); Tasks[p] = e; }
}

[TestClass]
public sealed class EngineTests
{
    private static string TempDir() => Path.Combine(Path.GetTempPath(), "foc-motor", Guid.NewGuid().ToString("N"));

    private static OptimizationManifest M(string id, params ActionSpec[] actions) => new()
    {
        Id = id, Name = id, Description = "d", Section = "s", Category = ModuleKind.Windows, ExpectedImpact = "i", RecommendedTest = "t", ProposedState = "p",
        Recommendation = Recommendation.Recomendado, Evidence = new Evidence { Level = EvidenceLevel.Media, Summary = "e" },
        Application = new ApplicationSpec { Mode = ApplicationMode.Automatizable, Steps = ["a"], Actions = [.. actions] },
        Reversion = new ApplicationSpec { Mode = ApplicationMode.Manual, Steps = ["r"] },
    };

    private static ActionSpec Reg(string name, string value, string kind = "DWord") => new()
    {
        Type = "RegistryValue", Parameters = new() { ["hive"] = "HKCU", ["key"] = @"System\GameConfigStore", ["name"] = name, ["kind"] = kind, ["value"] = value }
    };

    [TestMethod]
    public void Apply_SavesOriginal_Verifies_AndRevertRestoresExactly()
    {
        var sys = new FakeSystem();
        sys.Reg[@"HKCU\System\GameConfigStore\GameDVR_Enabled"] = ("DWord", "1"); // existía
        var dir = TempDir();
        var audit = new AuditLog(Path.Combine(dir, "a.jsonl"));
        var engine = new ChangeEngine(sys, dir, audit);
        var m = M("WIN-T-01", Reg("GameDVR_Enabled", "0"), Reg("NuevoValor", "5"));

        var r = engine.Apply(m, null);
        Assert.AreEqual(ChangeOutcome.Aplicado, r.Outcome, string.Join("; ", r.Details));
        Assert.AreEqual("0", sys.Reg[@"HKCU\System\GameConfigStore\GameDVR_Enabled"].Value);
        Assert.IsTrue(engine.HasActiveRecord("WIN-T-01"));
        var rec = engine.LoadRecord("WIN-T-01")!;
        Assert.IsTrue(rec.Ops.Single(o => o.Name == "GameDVR_Enabled").Existed);
        Assert.IsFalse(rec.Ops.Single(o => o.Name == "NuevoValor").Existed);

        var rv = engine.Revert("WIN-T-01");
        Assert.AreEqual(ChangeOutcome.Revertido, rv.Outcome, string.Join("; ", rv.Details));
        Assert.AreEqual("1", sys.Reg[@"HKCU\System\GameConfigStore\GameDVR_Enabled"].Value);
        Assert.IsFalse(sys.Reg.ContainsKey(@"HKCU\System\GameConfigStore\NuevoValor"), "Lo que no existía se borra al revertir");
        Assert.IsFalse(engine.HasActiveRecord("WIN-T-01"));
        Assert.IsTrue(audit.Verify().Ok);
        Assert.AreEqual(2, audit.ReadAll().Count(e => e.Kind is "cambio" or "reversion"));
    }

    [TestMethod]
    public void FailureMidway_RollsBackPartialChanges()
    {
        var sys = new FakeSystem { FailOnWriteName = "Segundo" };
        sys.Reg[@"HKCU\System\GameConfigStore\Primero"] = ("DWord", "7");
        var dir = TempDir();
        var engine = new ChangeEngine(sys, dir, null);
        var r = engine.Apply(M("WIN-T-02", Reg("Primero", "1"), Reg("Segundo", "1")), null);
        Assert.AreEqual(ChangeOutcome.Fallido, r.Outcome);
        Assert.AreEqual("7", sys.Reg[@"HKCU\System\GameConfigStore\Primero"].Value, "El primer valor vuelve al original");
        Assert.IsFalse(engine.HasActiveRecord("WIN-T-02"));
    }

    [TestMethod]
    public void UnverifiedWrite_IsRolledBack()
    {
        var sys = new FakeSystem { SilentlyIgnoreWrites = true };
        var engine = new ChangeEngine(sys, TempDir(), null);
        var r = engine.Apply(M("WIN-T-03", Reg("X", "1")), null);
        Assert.AreEqual(ChangeOutcome.Fallido, r.Outcome);
        Assert.IsTrue(r.Message.Contains("verificar"));
    }

    [TestMethod]
    public void ExternalChange_IsDetectedAsConflict_AndForceRestores()
    {
        var sys = new FakeSystem();
        var engine = new ChangeEngine(sys, TempDir(), null);
        Assert.IsTrue(engine.Apply(M("WIN-T-04", Reg("X", "1")), null).Ok);
        sys.Reg[@"HKCU\System\GameConfigStore\X"] = ("DWord", "9"); // otro programa lo cambia
        var c = engine.Revert("WIN-T-04");
        Assert.AreEqual(ChangeOutcome.Conflicto, c.Outcome);
        Assert.IsTrue(engine.HasActiveRecord("WIN-T-04"));
        Assert.AreEqual(ChangeOutcome.Revertido, engine.Revert("WIN-T-04", force: true).Outcome);
        Assert.IsFalse(sys.Reg.ContainsKey(@"HKCU\System\GameConfigStore\X"));
    }

    [TestMethod]
    public void Blockers_AlreadyApplied_FortniteOpen_AndDoubleApply()
    {
        var sys = new FakeSystem();
        sys.Reg[@"HKCU\System\GameConfigStore\X"] = ("DWord", "1");
        var engine = new ChangeEngine(sys, TempDir(), null);
        Assert.AreEqual(ChangeOutcome.Bloqueado, engine.Apply(M("WIN-T-05", Reg("X", "1")), null).Outcome, "Ya tiene el valor");

        var ini = M("FN-T-01", new ActionSpec { Type = "IniValue", Parameters = new() { ["file"] = "FortniteGameUserSettings", ["section"] = "S", ["key"] = "LatencyTweak2", ["value"] = "2" } });
        sys.Ini["S|LatencyTweak2"] = "1";
        sys.FortniteRunning = true;
        Assert.AreEqual(ChangeOutcome.Bloqueado, engine.Apply(ini, null).Outcome, "Fortnite abierto");
        sys.FortniteRunning = false;
        Assert.AreEqual(ChangeOutcome.Aplicado, engine.Apply(ini, null).Outcome);
        Assert.AreEqual(ChangeOutcome.Bloqueado, engine.Apply(ini, null).Outcome, "No se aplica dos veces sobre un cambio activo");
        Assert.AreEqual(ChangeOutcome.Revertido, engine.Revert("FN-T-01").Outcome);
        Assert.AreEqual("1", sys.Ini["S|LatencyTweak2"]);
    }

    [TestMethod]
    public void DisplayRefresh_AndStartupToggle_AreReversible()
    {
        var sys = new FakeSystem();
        sys.Run.Add("Roblox"); sys.Run.Add("Discord");
        var engine = new ChangeEngine(sys, TempDir(), null);
        Assert.IsTrue(engine.Apply(M("WIN-T-06", new ActionSpec { Type = "DisplayRefresh", Parameters = new() { ["hz"] = "max" } }), null).Ok);
        Assert.AreEqual(100, sys.Hz);
        Assert.IsTrue(engine.Revert("WIN-T-06").Ok);
        Assert.AreEqual(60, sys.Hz);

        var st = M("WIN-T-07", new ActionSpec { Type = "StartupToggle", Parameters = new() { ["match"] = "Roblox", ["enabled"] = "false" } });
        Assert.IsTrue(engine.Apply(st, null).Ok);
        var key = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run\Roblox";
        Assert.IsTrue(sys.Reg[key].Value.StartsWith("03"), "Deshabilitada");
        Assert.IsFalse(sys.Reg.Keys.Any(k => k.EndsWith("Discord")), "Solo la entrada que coincide");
        Assert.IsTrue(engine.Revert("WIN-T-07").Ok);
        Assert.IsFalse(sys.Reg.ContainsKey(key), "No existía: se elimina");
    }

    [TestMethod]
    public void RealCatalog_AllAutomatableActionsAreExecutable_AndPlanOnFakeSystem()
    {
        var cat = CatalogLoader.LoadFile(Path.Combine(AppContext.BaseDirectory, "catalog", "catalogo.json"));
        var sys = new FakeSystem();
        sys.Run.Add("Roblox");
        foreach (var svc in ManifestValidator.AllowedServices) sys.Reg[$@"HKLM\SYSTEM\CurrentControlSet\Services\{svc}\Start"] = ("DWord", "3");
        foreach (var t in ManifestValidator.AllowedTasks) sys.Tasks[t] = true;
        sys.Json["DiscordSettings"] = new() { ["enableHardwareAcceleration"] = "true" };
        foreach (var m in cat.ValidManifests.Where(m => m.Application.Mode == ApplicationMode.Automatizable && m.Recommendation != Recommendation.NoRecomendado))
        {
            foreach (var a in m.Application.AllActions()) Assert.IsTrue(ManifestValidator.ExecutableActionTypes.Contains(a.Type), $"{m.Id}: {a.Type}");
            Assert.IsTrue(ChangeEngine.Plan(m, sys).Count > 0, m.Id);
        }
    }

    /// <summary>Integración con el registro REAL, pero aislado bajo HKCU\Software\FortniteOptimizationCenter\Pruebas.</summary>
    [TestMethod]
    public void Sandbox_RealRegistry_ApplyAndRevert()
    {
        var sandbox = @"Software\FortniteOptimizationCenter\Pruebas\Motor_" + Guid.NewGuid().ToString("N")[..8];
        var sys = new WindowsSystemAccess(sandboxRoot: sandbox);
        try
        {
            var engine = new ChangeEngine(sys, TempDir(), null);
            var m = M("WIN-T-08",
                new ActionSpec { Type = "RegistryValue", Parameters = new() { ["hive"] = "HKLM", ["key"] = @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", ["name"] = "PowerThrottlingOff", ["kind"] = "DWord", ["value"] = "1" } },
                new ActionSpec { Type = "RegistryValue", Parameters = new() { ["hive"] = "HKLM", ["key"] = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", ["name"] = "Scheduling Category", ["kind"] = "String", ["value"] = "High" } });
            sys.WriteRegistry("HKLM", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Scheduling Category", "String", "Medium");

            Assert.AreEqual(ChangeOutcome.Aplicado, engine.Apply(m, null).Outcome);
            Assert.AreEqual("High", sys.ReadRegistry("HKLM", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Scheduling Category").Value);
            Assert.AreEqual(ChangeOutcome.Revertido, engine.Revert("WIN-T-08").Outcome);
            Assert.AreEqual("Medium", sys.ReadRegistry("HKLM", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Scheduling Category").Value);
            Assert.IsFalse(sys.ReadRegistry("HKLM", @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff").Existed);
            // Defensa en profundidad: un destino fuera de la lista se rechaza aunque llegue al acceso al sistema.
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => sys.WriteRegistry("HKLM", @"SOFTWARE\Microsoft\Windows Defender", "DisableAntiSpyware", "DWord", "1"));
        }
        finally
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            root.DeleteSubKeyTree(sandbox, throwOnMissingSubKey: false);
        }
    }

    [TestMethod]
    public void Sandbox_IniEditing_PreservesOtherLines()
    {
        var dir = TempDir();
        Directory.CreateDirectory(dir);
        var ini = Path.Combine(dir, "GameUserSettings.ini");
        File.WriteAllText(ini, "[/Script/FortniteGame.FortGameUserSettings]\r\nbLatencyTweak1=False\r\nLatencyTweak2=1\r\nFrameRateLimit=200.000000\r\n[ScalabilityGroups]\r\nsg.ShadowQuality=0\r\n");
        var sys = new WindowsSystemAccess(sandboxRoot: @"Software\FortniteOptimizationCenter\Pruebas\Ini", sandboxIni: ini);
        sys.WriteIni("FortniteGameUserSettings", "/Script/FortniteGame.FortGameUserSettings", "LatencyTweak2", "2");
        var text = File.ReadAllText(ini);
        StringAssert.Contains(text, "LatencyTweak2=2");
        StringAssert.Contains(text, "FrameRateLimit=200.000000");
        StringAssert.Contains(text, "sg.ShadowQuality=0");
        Assert.AreEqual("2", sys.ReadIni("FortniteGameUserSettings", "/Script/FortniteGame.FortGameUserSettings", "LatencyTweak2").Value);
    }
}
