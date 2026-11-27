using FOC.Core.Catalog;
using FOC.Core.Evaluation;
using FOC.Core.Facts;

namespace FOC.Tests;

[TestClass]
public sealed class TaxonomyTests
{
    private static IReadOnlyList<EvaluationResult> EvalAll(FactStore? f = null) =>
        CompatibilityEvaluator.EvaluateAll(CatalogLoader.LoadFile(Path.Combine(AppContext.BaseDirectory, "catalog", "catalogo.json")).ValidManifests, f ?? new FactStore());

    [TestMethod]
    public void EveryManifest_HasAValidPrimaryGroup()
    {
        var keys = Taxonomy.Groups.Select(g => g.Key).ToHashSet();
        Assert.AreEqual(12, keys.Count);
        foreach (var e in EvalAll())
            foreach (var g in Taxonomy.GroupsOf(e.Manifest)) Assert.IsTrue(keys.Contains(g), $"{e.Manifest.Id}: {g}");
    }

    [TestMethod]
    public void HighImpact_RequiresHighEvidence_AndUnmeasuredIsUnknown()
    {
        foreach (var e in EvalAll())
        {
            var (impact, _) = Taxonomy.Impact(e);
            if (impact == ImpactLevel.Alto) Assert.AreEqual(EvidenceLevel.Alta, e.Manifest.Evidence.Level, e.Manifest.Id);
            if (e.Manifest.RequiresAbTest && e.State != OptimizationState.NoCompatible && e.Manifest.Recommendation != Recommendation.NoRecomendado) Assert.AreEqual(ImpactLevel.Desconocido, impact, e.Manifest.Id);
            if (e.Manifest.Recommendation == Recommendation.NoRecomendado) Assert.AreEqual(ImpactLevel.NoAplica, impact, e.Manifest.Id);
        }
    }

    [TestMethod]
    public void Classes_FollowMechanismAndRecommendation()
    {
        foreach (var e in EvalAll())
        {
            var c = Taxonomy.Classify(e);
            var m = e.Manifest;
            if (m.Recommendation == Recommendation.NoRecomendado) Assert.AreEqual(OptimizationClass.F, c, m.Id);
            if (c is OptimizationClass.A or OptimizationClass.B) Assert.AreEqual(ApplicationMode.Automatizable, m.Application.Mode, m.Id);
            if (c == OptimizationClass.A) Assert.IsFalse(m.RequiresAdmin, m.Id);
            // Ninguna desactivación de seguridad puede ser automatizable.
            if (m.Id is "SEC-OFF-01" or "SEC-VMP-01" or "SEC-EXCLFN-01") Assert.AreEqual(OptimizationClass.F, c, m.Id);
        }
    }

    [TestMethod]
    public void NvidiaItems_DependOnTheDetectedGpu()
    {
        var amd = new FactStore();
        amd.Set("gpu.isNvidia", false, "t");
        amd.Set("gpu.hags.supported", false, "t");
        amd.Set("fortnite.installed", true, "t");
        var a = EvalAll(amd).ToDictionary(e => e.Manifest.Id);
        foreach (var id in new[] { "FN-NV-01", "NV-VRR-01", "NV-PROFILE-01", "WIN-GPU-01" })
            Assert.AreEqual(OptimizationClass.E, Taxonomy.Classify(a[id]), id);

        var nv = new FactStore();
        nv.Set("gpu.isNvidia", true, "t");
        nv.Set("gpu.hags.supported", true, "t");
        nv.Set("fortnite.installed", true, "t");
        var n = EvalAll(nv).ToDictionary(e => e.Manifest.Id);
        Assert.AreEqual(OptimizationClass.A, Taxonomy.Classify(n["FN-NV-01"]));
        Assert.AreEqual(OptimizationClass.B, Taxonomy.Classify(n["WIN-GPU-01"]));
        Assert.AreEqual(OptimizationClass.D, Taxonomy.Classify(n["WIN-MMCSS-01"]));
    }
}
