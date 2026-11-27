using FOC.Core.Catalog;
using FOC.Core.Execution;

namespace FOC.Tests;

[TestClass]
public sealed class ExtremeCpuTests
{
    private static LoadedCatalog Cat() => CatalogLoader.LoadFile(Path.Combine(AppContext.BaseDirectory, "catalog", "catalogo.json"));
    private static string Tmp() => Path.Combine(Path.GetTempPath(), "foc-x-" + Guid.NewGuid().ToString("N"));

    [TestMethod]
    public void NewManifests_AreValid()
    {
        var cat = Cat();
        foreach (var id in new[] { "WIN-PARK-01", "WIN-PCIE-01", "WIN-SVC-02", "WIN-SVC-03", "WIN-SVC-04", "WIN-NETTHR-01", "SEC-VBS-01" })
            Assert.IsNotNull(cat.ValidManifests.SingleOrDefault(m => m.Id == id), id + " debe ser válido");
        Assert.AreEqual(0, cat.Issues.Count(i => i.Severity == IssueSeverity.Error), string.Join("\n", cat.Issues));
    }

    [TestMethod]
    public void SecurityTradeoff_OnlyExactPairs_OtherDeviceGuardStillForbidden()
    {
        Assert.IsTrue(ManifestValidator.IsRegistryTargetAllowed("HKLM", @"SYSTEM\CurrentControlSet\Control\DeviceGuard", "EnableVirtualizationBasedSecurity", out _));
        Assert.IsFalse(ManifestValidator.IsRegistryTargetAllowed("HKLM", @"SYSTEM\CurrentControlSet\Control\DeviceGuard", "RequirePlatformSecurityFeatures", out _));
        Assert.IsFalse(ManifestValidator.IsRegistryTargetAllowed("HKLM", @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\CredentialGuard", "Enabled", out _));
        Assert.IsFalse(ManifestValidator.IsRegistryTargetAllowed("HKCU", @"SYSTEM\CurrentControlSet\Control\DeviceGuard", "EnableVirtualizationBasedSecurity", out _));
        Assert.IsFalse(ManifestValidator.IsRegistryTargetAllowed("HKLM", @"SOFTWARE\Policies\Microsoft\Windows Defender", "DisableAntiSpyware", out _));
    }

    [TestMethod]
    public void SecurityTradeoff_IsExperimentalWithWarning_AndNeverInProfiles()
    {
        var cat = Cat();
        var m = cat.ValidManifests.Single(x => x.Id == "SEC-VBS-01");
        Assert.IsTrue(m.RequiresAbTest && m.RequiresAdmin && m.RequiresReboot && m.Risk >= RiskLevel.Medio);
        Assert.IsFalse(string.IsNullOrWhiteSpace(m.RiskNotes));
        Assert.IsFalse(cat.Document.Profiles.Any(p => p.Items.Contains("SEC-VBS-01")));
    }

    [TestMethod]
    public void Services_OnlyAllowlisted_AndMissingServicesAreSkipped()
    {
        var sys = new FakeSystem();
        sys.Reg[@"HKLM\SYSTEM\CurrentControlSet\Services\DiagTrack\Start"] = ("DWord", "2");
        sys.Reg[@"HKLM\SYSTEM\CurrentControlSet\Services\MapsBroker\Start"] = ("DWord", "2");
        sys.Reg[@"HKLM\SYSTEM\CurrentControlSet\Services\dmwappushservice\Start"] = ("DWord", "3");
        var before = sys.Reg.ToDictionary(k => k.Key, k => k.Value);
        var m = Cat().ValidManifests.Single(x => x.Id == "WIN-SVC-02");
        var ops = ChangeEngine.Plan(m, sys);
        Assert.AreEqual(3, ops.Count, "RetailDemo y Fax no existen: no se planifican");
        var dir = Tmp();
        try
        {
            var engine = new ChangeEngine(sys, dir, null);
            Assert.AreEqual(ChangeOutcome.Aplicado, engine.Apply(m, null, elevated: true).Outcome);
            Assert.AreEqual("4", sys.Reg[@"HKLM\SYSTEM\CurrentControlSet\Services\DiagTrack\Start"].Value);
            Assert.IsFalse(sys.Reg.ContainsKey(@"HKLM\SYSTEM\CurrentControlSet\Services\Fax\Start"), "nunca se crea un servicio");
            Assert.AreEqual(ChangeOutcome.Revertido, engine.Revert("WIN-SVC-02").Outcome);
            CollectionAssert.AreEquivalent(before.ToArray(), sys.Reg.ToArray());
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void UnknownService_IsRejectedByValidator()
    {
        Assert.IsFalse(ManifestValidator.AllowedServices.Contains("WinDefend"));
        Assert.IsFalse(ManifestValidator.AllowedServices.Contains("wuauserv"));
        Assert.IsFalse(ManifestValidator.AllowedServices.Contains("EasyAntiCheat_EOS"));
        Assert.IsFalse(ManifestValidator.IsRegistryTargetAllowed("HKLM", @"SYSTEM\CurrentControlSet\Services\WinDefend", "Start", out _));
    }

    [TestMethod]
    public void CoreParking_AppliesAndRestores()
    {
        var sys = new FakeSystem();
        var m = Cat().ValidManifests.Single(x => x.Id == "WIN-PARK-01");
        var dir = Tmp();
        try
        {
            var engine = new ChangeEngine(sys, dir, null);
            var pv = engine.Preview(m, null);
            Assert.AreEqual("100", pv.Ops.Single().Target);
            Assert.AreEqual(ChangeOutcome.Aplicado, engine.Apply(m, null).Outcome);
            Assert.AreEqual(ChangeOutcome.Revertido, engine.Revert("WIN-PARK-01").Outcome);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
