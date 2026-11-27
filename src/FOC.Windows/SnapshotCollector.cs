using System.Diagnostics;
using FOC.Core.Facts;
using FOC.Core.Infrastructure;
using FOC.Core.Inventory;
using FOC.Windows.Probes;

namespace FOC.Windows;

/// <summary>
/// Ejecuta todas las sondas de solo lectura y devuelve una instantánea del sistema. Cada sonda está aislada:
/// si falla, se registra el problema y las demás continúan (los datos que falten quedan "Sin verificar").
/// </summary>
public static class SnapshotCollector
{
    /// <summary>Orden importante: el almacenamiento antes que Fortnite (tipo de disco de la instalación), etc.</summary>
    public static IReadOnlyList<IProbe> DefaultProbes() =>
    [
        new OsProbe(), new FirmwareProbe(), new CpuProbe(), new MemoryProbe(), new GpuProbe(), new DisplayProbe(),
        new StorageProbe(), new WindowsSettingsProbe(), new StartupProbe(), new SecurityProbe(), new ProcessProbe(),
        new NetworkProbe(), new FortniteProbe(), new EventProbe(), new BackupProbe(),
    ];

    public static SystemSnapshot Collect(AppPaths paths, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var snap = new SystemSnapshot();
        var ctx = new ProbeContext(snap, paths);
        var total = Stopwatch.StartNew();
        foreach (var probe in DefaultProbes())
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(probe.Name);
            var sw = Stopwatch.StartNew();
            try { probe.Collect(ctx); }
            catch (Exception ex)
            {
                ctx.Issue(probe.Name, $"La sonda falló: {ex.GetType().Name}: {ex.Message}");
                FileLog.Error($"Sonda {probe.Name}", ex);
            }
            snap.ProbeTimes[probe.Name] = sw.Elapsed;
        }
        DerivedFacts.Apply(snap.Facts, DateOnly.FromDateTime(DateTime.Now));
        snap.Elapsed = total.Elapsed;
        FileLog.Info($"Instantánea del sistema: {snap.Facts.Count} hechos, {snap.Issues.Count} avisos, {snap.Elapsed.TotalMilliseconds:0} ms");
        return snap;
    }
}
