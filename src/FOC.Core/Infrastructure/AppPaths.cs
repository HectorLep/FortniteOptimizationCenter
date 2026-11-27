namespace FOC.Core.Infrastructure;

/// <summary>
/// Rutas de datos de la aplicación. Todo se guarda en local, en el perfil del usuario (sin administrador):
/// %LOCALAPPDATA%\FortniteOptimizationCenter\{logs,auditoria,benchmarks,informes}.
/// La variable de entorno FOC_DATA_DIR permite redirigirlo (pruebas).
/// </summary>
public sealed class AppPaths
{
    public string Root { get; }
    public string Logs => Path.Combine(Root, "logs");
    public string Audit => Path.Combine(Root, "auditoria");
    public string AuditFile => Path.Combine(Audit, "auditoria.jsonl");
    public string Benchmarks => Path.Combine(Root, "benchmarks");
    public string Reports => Path.Combine(Root, "informes");
    public string Settings => Path.Combine(Root, "ajustes.json");

    /// <summary>Carpeta de la auditoría (documentos y mediciones), usada como fuente técnica de solo lectura.</summary>
    public string AuditDocs { get; }
    public string AuditMeasurements => Path.Combine(AuditDocs, "mediciones");
    /// <summary>Carpeta de respaldos (idealmente en otro disco físico). Opcional: si no existe, la app funciona igual.</summary>
    public string BackupsRoot { get; }

    public AppPaths(string? root = null, string? auditDocs = null, string? backupsRoot = null)
    {
        Root = root
            ?? Environment.GetEnvironmentVariable("FOC_DATA_DIR")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FortniteOptimizationCenter");
        AuditDocs = auditDocs
            ?? Environment.GetEnvironmentVariable("FOC_AUDIT_DIR")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "PC_OPTIMIZACION_AUDITORIA");
        BackupsRoot = backupsRoot ?? Environment.GetEnvironmentVariable("FOC_BACKUPS_DIR") ?? FindBackupsRoot(Root);
    }

    /// <summary>
    /// Respaldos: la primera unidad fija que no sea la del sistema y tenga \PC_RESPALDOS; si no hay ninguna,
    /// una carpeta dentro de los datos de la app (que puede no existir: los respaldos son opcionales).
    /// </summary>
    public static string FindBackupsRoot(string appRoot)
    {
        try
        {
            var system = Path.GetPathRoot(Environment.SystemDirectory);
            foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                         .OrderBy(d => string.Equals(d.Name, system, StringComparison.OrdinalIgnoreCase)))
            {
                var candidate = Path.Combine(d.RootDirectory.FullName, "PC_RESPALDOS");
                if (Directory.Exists(candidate)) return candidate;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return Path.Combine(appRoot, "respaldos");
    }

    public void EnsureCreated()
    {
        foreach (var d in new[] { Root, Logs, Audit, Benchmarks, Reports }) Directory.CreateDirectory(d);
    }

    /// <summary>¿Está la ruta dentro de alguna de las carpetas que la app puede abrir en el Explorador?</summary>
    public bool IsAllowedToOpen(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); } catch { return false; }
        foreach (var root in new[] { Root, AuditDocs, BackupsRoot })
        {
            var r = Path.GetFullPath(root).TrimEnd('\\') + "\\";
            if (full.Equals(r.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || full.StartsWith(r, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
