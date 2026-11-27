using System.Runtime.InteropServices;
using System.Text.Json;
using FOC.Core.Games;
using Microsoft.Win32;

namespace FOC.Windows.Execution;

public sealed record InstalledAppx(string Name, string FullName, string FamilyName, string Display, bool DefaultChecked, string Note);
public sealed record AppxRemoval(string Name, string Display, string FamilyName, DateTimeOffset RemovedAt);
public sealed record AppxOutcome(string Name, string Display, bool Removed, string Message);

/// <summary>
/// Quita paquetes AppX de la lista cerrada <see cref="AppxCatalog"/> solo para el usuario actual (sin administrador),
/// con la API nativa de Windows PackageManager.RemovePackageAsync activada directamente (WinRT), sin PowerShell
/// ni paquetes NuGet. No es reversible restaurando un valor: cada paquete quitado se anota en
/// appx_eliminadas.json con su nombre de familia para reinstalarlo desde Microsoft Store.
/// </summary>
public static class AppxRemover
{
    private const string RepoKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
    private static readonly Guid IID_IPackageManager = new("9A7D4B65-5E8F-4FC7-A2E5-7F6925CB8B53");
    private static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-C000-000000000046");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Paquetes permitidos instalados para este usuario (solo lectura del registro de paquetes).</summary>
    public static IReadOnlyList<InstalledAppx> ListInstalled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RepoKey);
        if (k is null) return [];
        var result = new List<InstalledAppx>();
        foreach (var full in k.GetSubKeyNames())
        {
            // Formato: Nombre_Versión_Arquitectura_IdRecurso_IdEditor. Solo el paquete principal (IdRecurso vacío).
            var parts = full.Split('_');
            if (parts.Length != 5 || parts[3].Length != 0) continue;
            var entry = AppxCatalog.Entries.FirstOrDefault(e => e.Name == parts[0]);
            if (entry is null || result.Any(r => r.Name == entry.Name)) continue;
            result.Add(new InstalledAppx(entry.Name, full, $"{parts[0]}_{parts[4]}", entry.Display, entry.DefaultChecked, entry.Note));
        }
        return result.OrderBy(r => AppxCatalog.Entries.ToList().FindIndex(e => e.Name == r.Name)).ToList();
    }

    public static string RecordPath(string appRoot) => Path.Combine(appRoot, "Revert", "appx_eliminadas.json");

    public static List<AppxRemoval> LoadRemoved(string appRoot)
    {
        try { return File.Exists(RecordPath(appRoot)) ? JsonSerializer.Deserialize<List<AppxRemoval>>(File.ReadAllText(RecordPath(appRoot))) ?? [] : []; }
        catch (JsonException) { return []; }
    }

    /// <summary>Quita los paquetes indicados (revalidados contra la lista permitida y el estado actual).</summary>
    public static IReadOnlyList<AppxOutcome> Remove(IEnumerable<string> names, string appRoot)
    {
        var installed = ListInstalled();
        var removed = LoadRemoved(appRoot);
        var outcomes = new List<AppxOutcome>();
        foreach (var name in names.Distinct())
        {
            var pkg = installed.FirstOrDefault(i => i.Name == name);
            if (!AppxCatalog.IsAllowed(name)) { outcomes.Add(new(name, name, false, "No está en la lista permitida.")); continue; }
            if (pkg is null) { outcomes.Add(new(name, name, false, "No está instalado para este usuario.")); continue; }
            // El registro se guarda ANTES de quitarlo: si algo falla a medias, la página de la Tienda sigue anotada.
            if (!removed.Any(r => r.Name == name)) removed.Add(new AppxRemoval(name, pkg.Display, pkg.FamilyName, DateTimeOffset.Now));
            Save(appRoot, removed);
            var err = RemovePackage(pkg.FullName);
            bool gone = !ListInstalled().Any(i => i.Name == name);
            if (!gone) removed.RemoveAll(r => r.Name == name);
            outcomes.Add(new(name, pkg.Display, gone, gone ? "Quitado (reinstalable desde Microsoft Store)." : $"No se pudo quitar: {err ?? "sigue instalado"}"));
        }
        Save(appRoot, removed);
        return outcomes;
    }

    /// <summary>Se llama al reinstalarlo desde la Tienda: deja de figurar como quitado si ya vuelve a estar instalado.</summary>
    public static void Reconcile(string appRoot)
    {
        var removed = LoadRemoved(appRoot);
        var installed = ListInstalled();
        if (removed.RemoveAll(r => installed.Any(i => i.Name == r.Name)) > 0) Save(appRoot, removed);
    }

    private static void Save(string appRoot, List<AppxRemoval> list)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(RecordPath(appRoot))!);
        var tmp = RecordPath(appRoot) + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(list, Json));
        File.Move(tmp, RecordPath(appRoot), overwrite: true);
    }

    /// <summary>Comprueba que la API se puede activar (no quita nada). Para diagnóstico.</summary>
    public static string? ProbeApi() => RunMta(() =>
    {
        var pm = Activate(out var err);
        if (pm == IntPtr.Zero) return err;
        Marshal.Release(pm);
        return null;
    });

    // ---------- WinRT nativo ----------

    [DllImport("combase.dll")] private static extern int RoInitialize(int type);
    [DllImport("combase.dll")] private static extern int RoActivateInstance(IntPtr classId, out IntPtr instance);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string s, int length, out IntPtr hstring);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr hstring);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int RemovePackageFn(IntPtr self, IntPtr fullName, out IntPtr operation);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetIntFn(IntPtr self, out int value);

    private static T Slot<T>(IntPtr obj, int index) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), index * IntPtr.Size));

    private static string? RunMta(Func<string?> f)
    {
        string? r = null;
        var t = new Thread(() => { _ = RoInitialize(1); r = f(); }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
        t.Join();
        return r;
    }

    private static IntPtr Activate(out string? error)
    {
        error = null;
        const string className = "Windows.Management.Deployment.PackageManager";
        WindowsCreateString(className, className.Length, out var cls);
        try
        {
            int hr = RoActivateInstance(cls, out var insp);
            if (hr < 0) { error = $"No se pudo activar PackageManager (0x{hr:X8})"; return IntPtr.Zero; }
            hr = Marshal.QueryInterface(insp, in IID_IPackageManager, out var pm);
            Marshal.Release(insp);
            if (hr < 0) { error = $"IPackageManager no disponible (0x{hr:X8})"; return IntPtr.Zero; }
            return pm;
        }
        finally { WindowsDeleteString(cls); }
    }

    private static string? RemovePackage(string fullName) => RunMta(() =>
    {
        var pm = Activate(out var err);
        if (pm == IntPtr.Zero) return err;
        IntPtr op = IntPtr.Zero, info = IntPtr.Zero;
        WindowsCreateString(fullName, fullName.Length, out var hName);
        try
        {
            // IPackageManager: 6 métodos de IInspectable + AddPackageAsync(6), UpdatePackageAsync(7), RemovePackageAsync(8)
            // (orden comprobado en C:\Windows\System32\WinMetadata\Windows.Management.winmd).
            int hr = Slot<RemovePackageFn>(pm, 8)(pm, hName, out op);
            if (hr < 0) return $"RemovePackageAsync devolvió 0x{hr:X8}";
            hr = Marshal.QueryInterface(op, in IID_IAsyncInfo, out info);
            if (hr < 0) return $"IAsyncInfo no disponible (0x{hr:X8})";
            // IAsyncInfo: get_Id(6), get_Status(7), get_ErrorCode(8). Estado: 0 en curso, 1 completado, 2 cancelado, 3 error.
            var deadline = DateTime.UtcNow.AddMinutes(3);
            int status = 0;
            while (DateTime.UtcNow < deadline)
            {
                Slot<GetIntFn>(info, 7)(info, out status);
                if (status != 0) break;
                Thread.Sleep(250);
            }
            if (status == 1) return null;
            if (status == 0) return "tiempo de espera agotado";
            Slot<GetIntFn>(info, 8)(info, out var code);
            return $"Windows devolvió 0x{code:X8}";
        }
        finally
        {
            WindowsDeleteString(hName);
            if (info != IntPtr.Zero) Marshal.Release(info);
            if (op != IntPtr.Zero) Marshal.Release(op);
            Marshal.Release(pm);
        }
    });
}
