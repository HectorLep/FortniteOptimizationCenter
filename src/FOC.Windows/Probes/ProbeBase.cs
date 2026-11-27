using FOC.Core.Facts;
using FOC.Core.Infrastructure;
using FOC.Core.Inventory;

namespace FOC.Windows.Probes;

public sealed class ProbeContext(SystemSnapshot snapshot, AppPaths paths)
{
    public SystemSnapshot Snapshot { get; } = snapshot;
    public AppPaths Paths { get; } = paths;
    public FactStore Facts => Snapshot.Facts;
    public HardwareInventory Inventory => Snapshot.Inventory;

    public void Issue(string probe, string message, bool expected = false)
    {
        lock (Snapshot.Issues) Snapshot.Issues.Add(new ProbeIssue(probe, message, expected));
        if (!expected) FileLog.Warn($"[{probe}] {message}");
    }
}

/// <summary>Una sonda lee una parte del sistema. Nunca escribe y nunca debe lanzar excepciones hacia fuera.</summary>
public interface IProbe
{
    string Name { get; }
    void Collect(ProbeContext ctx);
}

internal static class Fmt
{
    public static readonly System.Globalization.CultureInfo Es = System.Globalization.CultureInfo.GetCultureInfo("es-ES");
    public static string Gb(double bytes) => (bytes / 1024 / 1024 / 1024).ToString("0.0", Es) + " GB";
    public static string N(double v, string f = "0.#") => v.ToString(f, Es);
    public static string YesNo(bool? b) => b switch { true => "Sí", false => "No", null => "Desconocido" };
}
