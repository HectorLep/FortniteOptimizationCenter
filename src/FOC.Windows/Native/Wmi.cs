using System.Runtime.InteropServices;

namespace FOC.Windows.Native;

/// <summary>
/// Consultas WMI de solo lectura a través del componente COM de Windows "WbemScripting.SWbemLocator"
/// (incluido en Windows; no se usa ningún paquete NuGet). Solo admite SELECT sobre espacios de nombres de
/// una lista cerrada. Debe llamarse desde un hilo MTA (las sondas se ejecutan en el grupo de subprocesos).
/// </summary>
public static class Wmi
{
    private static readonly HashSet<string> AllowedNamespaces = new(StringComparer.OrdinalIgnoreCase)
    {
        @"root\cimv2", @"root\Microsoft\Windows\Storage", @"root\Microsoft\Windows\Defender",
        @"root\Microsoft\Windows\DeviceGuard", @"root\StandardCimv2", @"root\default"
    };

    public static List<Dictionary<string, object?>> Query(string ns, string wql, params string[] properties)
    {
        if (!AllowedNamespaces.Contains(ns)) throw new ArgumentException($"Espacio de nombres WMI no permitido: {ns}");
        if (!wql.TrimStart().StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Solo se permiten consultas SELECT");

        var result = new List<Dictionary<string, object?>>();
        var type = Type.GetTypeFromProgID("WbemScripting.SWbemLocator") ?? throw new COMException("WMI no disponible");
        object? locator = null, service = null, set = null;
        try
        {
            locator = Activator.CreateInstance(type);
            dynamic loc = locator!;
            service = loc.ConnectServer(".", ns);
            dynamic svc = service!;
            set = svc.ExecQuery(wql, "WQL", 0); // 0 = semisíncrono: permite Count e ItemIndex
            dynamic s = set!;
            int count = s.Count;
            for (int i = 0; i < count; i++)
            {
                object? obj = null;
                try
                {
                    obj = s.ItemIndex(i);
                    dynamic o = obj!;
                    var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in properties)
                    {
                        try { row[p] = (object?)o.Properties_.Item(p).Value; }
                        catch (COMException) { row[p] = null; }
                    }
                    result.Add(row);
                }
                finally { Release(obj); }
            }
        }
        finally
        {
            Release(set); Release(service); Release(locator);
        }
        return result;
    }

    private static void Release(object? o)
    {
        if (o is not null && Marshal.IsComObject(o)) Marshal.FinalReleaseComObject(o);
    }

    public static string? AsString(object? v) => v switch { null => null, string s => s, _ => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) };
    public static long? AsLong(object? v) { try { return v is null ? null : Convert.ToInt64(v, System.Globalization.CultureInfo.InvariantCulture); } catch { return null; } }
    public static bool? AsBool(object? v) { try { return v is null ? null : Convert.ToBoolean(v, System.Globalization.CultureInfo.InvariantCulture); } catch { return null; } }
}
