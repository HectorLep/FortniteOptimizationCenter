using System.Diagnostics;

namespace FOC.Windows.Execution;

public enum CleanTarget { TempUsuario, TempWindows, Prefetch, D3DSCache, RestosWindowsUpdate }

public sealed record CleanResult(CleanTarget Target, long FilesDeleted, long BytesFreed, long FilesSkipped, string? Error)
{
    public string Summary => Error is not null ? $"{QuickCleaner.Label(Target)}: {Error}"
        : $"{QuickCleaner.Label(Target)}: {FilesDeleted:N0} archivos, {BytesFreed / 1048576.0:N0} MB liberados" + (FilesSkipped > 0 ? $" · {FilesSkipped:N0} en uso o recientes se dejaron" : "");
}

/// <summary>
/// Limpieza rápida ("Boost Up"). Las carpetas son fijas (nunca se aceptan rutas de fuera) y la limpieza:
/// no sigue enlaces ni uniones (reparse points), salta archivos en uso, y en las carpetas temporales solo borra lo que
/// no se ha modificado en las últimas 24 h (para no romper instalaciones o programas abiertos). Borrar no es
/// reversible: por eso cada carpeta se elige de forma explícita y se muestra su tamaño antes.
/// </summary>
public static class QuickCleaner
{
    public static readonly TimeSpan TempMinAge = TimeSpan.FromHours(24);

    public static string Label(CleanTarget t) => t switch
    {
        CleanTarget.TempUsuario => "Temporales del usuario (%TEMP%)",
        CleanTarget.TempWindows => @"Temporales de Windows (C:\Windows\Temp)",
        CleanTarget.Prefetch => @"Prefetch (C:\Windows\Prefetch)",
        CleanTarget.RestosWindowsUpdate => @"Restos de Windows Update (SoftwareDistribution\Download, > 10 días)",
        _ => "Caché de sombreadores de DirectX (D3DSCache)",
    };

    public static bool NeedsAdmin(CleanTarget t) => t is CleanTarget.TempWindows or CleanTarget.Prefetch or CleanTarget.RestosWindowsUpdate;

    public static string FolderOf(CleanTarget t)
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return t switch
        {
            CleanTarget.TempUsuario => Path.GetFullPath(Path.GetTempPath()),
            CleanTarget.TempWindows => Path.Combine(win, "Temp"),
            CleanTarget.Prefetch => Path.Combine(win, "Prefetch"),
            CleanTarget.RestosWindowsUpdate => Path.Combine(win, "SoftwareDistribution", "Download"),
            _ => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "D3DSCache"),
        };
    }

    private static string Pattern(CleanTarget t) => t == CleanTarget.Prefetch ? "*.pf" : "*";
    private static bool Recursive(CleanTarget t) => t != CleanTarget.Prefetch;
    public static readonly TimeSpan UpdateMinAge = TimeSpan.FromDays(10);
    private static TimeSpan MinAge(CleanTarget t) => t switch { CleanTarget.TempUsuario or CleanTarget.TempWindows => TempMinAge, CleanTarget.RestosWindowsUpdate => UpdateMinAge, _ => TimeSpan.Zero };

    /// <summary>Tamaño que se liberaría (solo lectura).</summary>
    public static (long Files, long Bytes)? Measure(CleanTarget t)
    {
        try
        {
            long n = 0, b = 0;
            foreach (var f in Enumerate(t)) { n++; b += f.Length; }
            return (n, b);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static CleanResult Clean(CleanTarget t)
    {
        if (t == CleanTarget.D3DSCache && Process.GetProcessesByName("FortniteClient-Win64-Shipping").Length > 0)
            return new CleanResult(t, 0, 0, 0, "Fortnite está abierto: ciérrelo antes de borrar la caché de sombreadores.");
        // Restos de Windows Update: solo descargas antiguas y nunca mientras Windows está instalando una actualización.
        if (t == CleanTarget.RestosWindowsUpdate && (Process.GetProcessesByName("TiWorker").Length > 0 || Process.GetProcessesByName("TrustedInstaller").Length > 0))
            return new CleanResult(t, 0, 0, 0, "Windows está instalando actualizaciones ahora: inténtelo más tarde.");
        var dir = FolderOf(t);
        if (!Directory.Exists(dir)) return new CleanResult(t, 0, 0, 0, null);
        long deleted = 0, bytes = 0, skipped = 0;
        try
        {
            foreach (var f in Enumerate(t).ToList())
            {
                try
                {
                    long len = f.Length;
                    if (f.IsReadOnly) { skipped++; continue; }
                    f.Delete();
                    deleted++; bytes += len;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
            }
            if (Recursive(t)) RemoveEmptyDirs(dir, MinAge(t));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new CleanResult(t, deleted, bytes, skipped, ex.Message); }
        return new CleanResult(t, deleted, bytes, skipped, null);
    }

    private static IEnumerable<FileInfo> Enumerate(CleanTarget t)
    {
        var dir = FolderOf(t);
        if (!Directory.Exists(dir)) yield break;
        var limit = DateTime.UtcNow - MinAge(t);
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = Recursive(t), IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
        };
        foreach (var f in new DirectoryInfo(dir).EnumerateFiles(Pattern(t), opts))
            if (f.LastWriteTimeUtc <= limit) yield return f;
    }

    private static void RemoveEmptyDirs(string root, TimeSpan minAge)
    {
        var limit = DateTime.UtcNow - minAge;
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var d in new DirectoryInfo(root).EnumerateDirectories("*", opts).OrderByDescending(d => d.FullName.Length).ToList())
        {
            try { if (d.LastWriteTimeUtc <= limit && !d.EnumerateFileSystemInfos().Any()) d.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
