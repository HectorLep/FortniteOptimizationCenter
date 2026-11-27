using FOC.Core.Catalog;
using FOC.Core.Evaluation;
using FOC.Core.Facts;
using FOC.Core.Hardware;
using FOC.Core.Simulation;

namespace FOC.Tests;

[TestClass]
public sealed class EvaluationTests
{
    private static OptimizationManifest M(string id, Recommendation rec = Recommendation.Recomendado, ApplicationMode mode = ApplicationMode.Manual,
        bool ab = false, string[]? conflicts = null, ModuleKind cat = ModuleKind.Windows, bool admin = false, string compatFact = "gpu.isAmd") => new()
    {
        Id = id, Name = id, Description = "d", Section = "s", Category = cat, Recommendation = rec, RecommendationReason = "motivo", RequiresAbTest = ab,
        RequiresAdmin = admin, ExpectedImpact = "i", RecommendedTest = "t", ProposedState = "p", ConflictsWith = [.. conflicts ?? []],
        Evidence = new Evidence { Level = EvidenceLevel.Media, Summary = "e" },
        Compatibility = [new Condition { Fact = compatFact, Op = "isTrue" }],
        Detection = new Detection { Method = "m", AppliedWhen = [new Condition { Fact = "x.applied", Op = "isTrue" }] },
        Application = new ApplicationSpec { Mode = mode, Steps = ["a"] },
        Reversion = new ApplicationSpec { Mode = mode, Steps = ["r"] },
    };

    private static FactStore Facts(bool? amd = true, bool? applied = false)
    {
        var f = new FactStore();
        if (amd is { } a) f.Set("gpu.isAmd", a, "prueba");
        if (applied is { } p) f.Set("x.applied", p, "prueba");
        return f;
    }

    [TestMethod]
    public void MissingFact_IsNeverCompatible()
    {
        var r = CompatibilityEvaluator.Evaluate(M("A-B-01", mode: ApplicationMode.Automatizable), Facts(amd: null));
        Assert.AreEqual(CompatibilityStatus.SinVerificar, r.Compatibility);
        Assert.AreNotEqual(OptimizationState.Disponible, r.State);
    }

    [TestMethod]
    public void FalseCondition_IsNotCompatible()
    {
        var r = CompatibilityEvaluator.Evaluate(M("A-B-01"), Facts(amd: false));
        Assert.AreEqual(CompatibilityStatus.NoCompatible, r.Compatibility);
        Assert.AreEqual(OptimizationState.NoCompatible, r.State);
    }

    [TestMethod]
    public void DiscardedTakesPrecedence_AndWarnsIfApplied()
    {
        var r = CompatibilityEvaluator.Evaluate(M("A-B-01", rec: Recommendation.NoRecomendado), Facts(applied: true));
        Assert.AreEqual(OptimizationState.NoRecomendado, r.State);
        Assert.IsTrue(r.StateReason.Contains("revertirlo"));
    }

    [TestMethod]
    public void StateOrder_AppliedPendingManualAvailable()
    {
        Assert.AreEqual(OptimizationState.Aplicado, CompatibilityEvaluator.Evaluate(M("A-B-01", ab: true), Facts(applied: true)).State);
        Assert.AreEqual(OptimizationState.PendienteDePrueba, CompatibilityEvaluator.Evaluate(M("A-B-01", ab: true), Facts()).State);
        Assert.AreEqual(OptimizationState.RequiereIntervencionManual, CompatibilityEvaluator.Evaluate(M("A-B-01"), Facts()).State);
        Assert.AreEqual(OptimizationState.Disponible, CompatibilityEvaluator.Evaluate(M("A-B-01", mode: ApplicationMode.Automatizable), Facts()).State);
        // Estado actual ilegible → nunca "Disponible".
        Assert.AreEqual(OptimizationState.RequiereIntervencionManual, CompatibilityEvaluator.Evaluate(M("A-B-01", mode: ApplicationMode.Automatizable), Facts(applied: null)).State);
    }

    [TestMethod]
    public void Operators_NumbersVersionsAndLists()
    {
        var f = new FactStore();
        f.Set("n", 100.0, "t"); f.Set("v", "31.0.21925.1001", "t"); f.Set("s", "CodeSet_Enabled", "t"); f.Set("lvl", 4, "t");
        Tri E(string fact, string op, string? value = null, List<string>? values = null) =>
            ConditionEvaluator.Evaluate(new Condition { Fact = fact, Op = op, Value = value, Values = values }, f).Result;

        Assert.AreEqual(Tri.True, E("n", "eq", "100"));
        Assert.AreEqual(Tri.True, E("n", "gte", "99.5"));
        Assert.AreEqual(Tri.False, E("n", "lt", "100"));
        Assert.AreEqual(Tri.True, E("v", "versionGte", "31.0.21925.1001"));
        Assert.AreEqual(Tri.False, E("v", "versionGte", "31.0.21925.1002"));
        Assert.AreEqual(Tri.True, E("v", "versionLt", "31.1"));
        Assert.AreEqual(Tri.False, E("s", "notContains", "_Enabled"));
        Assert.AreEqual(Tri.True, E("lvl", "in", values: ["4", "5"]));
        Assert.AreEqual(Tri.Unknown, E("s", "gt", "3"));
        Assert.AreEqual(Tri.Unknown, E("nada", "eq", "1"));
        Assert.AreEqual(Tri.True, E("nada", "missing"));
    }

    [TestMethod]
    public void DerivedFacts_ComputeFortniteAndOsState()
    {
        var f = new FactStore();
        f.Set("fortnite.log.rhi", "D3D12", "t"); f.Set("fortnite.log.featureLevel", "ES3_1", "t");
        f.Set("fortnite.frameRateLimit", 200.0, "t"); f.Set("display.refreshHz", 100, "t"); f.Set("display.freesync.min", 48, "t");
        f.Set("fortnite.resX", 1920.0, "t"); f.Set("fortnite.resY", 1080.0, "t"); f.Set("display.width", 1920, "t"); f.Set("display.height", 1080, "t");
        f.Set("os.displayVersion", "24H2", "t");
        DerivedFacts.Apply(f, new DateOnly(2026, 11, 9));
        Assert.AreEqual(true, f.GetBool("fortnite.perfMode"));
        Assert.AreEqual("PorEncimaDelRefresco", f.Get("fortnite.capMode"));
        Assert.AreEqual(false, f.GetBool("fortnite.capInFreeSyncRange"));
        Assert.AreEqual(true, f.GetBool("fortnite.nativeRes"));
        Assert.AreEqual(false, f.GetBool("os.supported"));

        f.Set("os.displayVersion", "25H2", "t"); f.Set("fortnite.frameRateLimit", 97.0, "t");
        DerivedFacts.Apply(f, new DateOnly(2026, 11, 9));
        Assert.AreEqual(true, f.GetBool("os.supported"));
        Assert.AreEqual(true, f.GetBool("fortnite.capInFreeSyncRange"));
    }

    [TestMethod]
    public void GpuDatabase_IdentifiesPolarisAndRefusesUnknown()
    {
        var a = GpuDatabase.Classify(0x1002, 0x6FDF);
        Assert.IsNotNull(a);
        Assert.AreEqual(4, a.Level);
        Assert.AreEqual("Radeon RX 580 2048SP (Polaris 20 XL)", GpuDatabase.KnownName(0x1002, 0x6FDF));
        Assert.AreEqual(10, GpuDatabase.Classify(0x1002, 0x731F)!.Level);
        Assert.AreEqual(20, GpuDatabase.Classify(0x1002, 0x73BF)!.Level);
        Assert.IsNull(GpuDatabase.Classify(0x1002, 0x1234));
        Assert.IsNull(GpuDatabase.Classify(0x10DE, 0x2504));
    }
}

[TestClass]
public sealed class SimulationTests
{
    private static EvaluationResult Eval(OptimizationManifest m, FactStore f) => CompatibilityEvaluator.Evaluate(m, f);

    private static OptimizationManifest M(string id, ModuleKind cat = ModuleKind.Windows, Recommendation rec = Recommendation.Recomendado, string[]? conflicts = null, bool admin = false) => new()
    {
        Id = id, Name = id, Description = "d", Section = "s", Category = cat, Recommendation = rec, RecommendationReason = "r", RequiresAdmin = admin,
        ExpectedImpact = "i", RecommendedTest = "medir", ProposedState = "p", ConflictsWith = [.. conflicts ?? []],
        Evidence = new Evidence { Level = EvidenceLevel.Media, Summary = "e" },
        Compatibility = [new Condition { Fact = "ok", Op = "isTrue" }],
        Detection = new Detection { Method = "m", AppliedWhen = [new Condition { Fact = id.ToLowerInvariant() + ".on", Op = "isTrue" }] },
        Application = new ApplicationSpec { Mode = ApplicationMode.Manual, Steps = ["a"] }, Reversion = new ApplicationSpec { Mode = ApplicationMode.Manual, Steps = ["r"] },
    };

    [TestMethod]
    public void Simulation_SkipsAppliedDiscardedAndIncompatible_AndNeverChangesTheSystem()
    {
        var f = new FactStore();
        f.Set("ok", true, "t");
        f.Set("win-a-01.on", false, "t"); f.Set("win-b-01.on", true, "t"); f.Set("win-c-01.on", false, "t");
        var items = new[]
        {
            Eval(M("WIN-A-01"), f), Eval(M("WIN-B-01"), f), Eval(M("WIN-C-01", rec: Recommendation.NoRecomendado), f),
        };
        var plan = SimulationEngine.Simulate("prueba", items);
        Assert.IsFalse(plan.ChangesSystem);
        Assert.AreEqual(1, plan.Steps.Count);
        Assert.AreEqual("WIN-A-01", plan.Steps[0].Item.Manifest.Id);
        Assert.AreEqual(2, plan.Skipped.Count);
        Assert.IsTrue(SimulationEngine.ToMarkdown(plan).Contains("Sin cambios en el sistema"));
    }

    [TestMethod]
    public void Simulation_ResolvesConflicts_AndOrdersSecurityFirst()
    {
        var f = new FactStore();
        f.Set("ok", true, "t");
        foreach (var id in new[] { "fn-a-01", "fn-b-01", "sec-a-01" }) f.Set(id + ".on", false, "t");
        var plan = SimulationEngine.Simulate("p", [
            Eval(M("FN-A-01", ModuleKind.Fortnite, conflicts: ["FN-B-01"]), f),
            Eval(M("FN-B-01", ModuleKind.Fortnite, Recommendation.Opcional), f),
            Eval(M("SEC-A-01", ModuleKind.Seguridad, admin: true), f)]);
        Assert.AreEqual("SEC-A-01", plan.Steps[0].Item.Manifest.Id);
        Assert.AreEqual(1, plan.AdminAuthorizations);
        Assert.AreEqual(2, plan.Steps.Count);
        Assert.IsTrue(plan.Skipped.Single().Reason.Contains("conflicto"));
    }

    [TestMethod]
    public void Simulation_IsDeterministic()
    {
        var f = new FactStore(); f.Set("ok", true, "t"); f.Set("win-a-01.on", false, "t");
        var a = SimulationEngine.Simulate("x", [Eval(M("WIN-A-01"), f)]);
        var b = SimulationEngine.Simulate("x", [Eval(M("WIN-A-01"), f)]);
        Assert.AreEqual(a.Fingerprint, b.Fingerprint);
    }
}
