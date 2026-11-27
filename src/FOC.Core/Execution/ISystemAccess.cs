namespace FOC.Core.Execution;

/// <summary>Valor leído del sistema. Existed = false significa "el valor no existía".</summary>
public sealed record ReadValue(bool Existed, string? Kind, string? Value);

/// <summary>
/// Acceso al sistema que usa el motor. Hay una implementación real (FOC.Windows: registro, pantalla, energía,
/// ini de Fortnite, tareas programadas y preferencias JSON de apps) y otras aisladas para pruebas. El motor no
/// conoce ninguna otra forma de tocar el sistema: no hay ejecución de comandos ni scripts.
/// Representación de valores de registro como texto: DWord → decimal; String → texto; Binary → hexadecimal.
/// </summary>
public interface ISystemAccess
{
    ReadValue ReadRegistry(string hive, string key, string name);
    void WriteRegistry(string hive, string key, string name, string kind, string value);
    void DeleteRegistryValue(string hive, string key, string name);
    /// <summary>Nombres de las entradas de HKCU\...\CurrentVersion\Run.</summary>
    IReadOnlyList<string> UserRunEntries();

    ReadValue ReadIni(string fileId, string section, string key);
    /// <summary>value = null elimina la clave.</summary>
    void WriteIni(string fileId, string section, string key, string? value);
    /// <summary>Copia el archivo completo (ini o JSON permitido) a destDir y devuelve la ruta de la copia (null si no existe).</summary>
    string? BackupFile(string fileId, string destDir);

    /// <summary>Valor de primer nivel de un archivo JSON de preferencias permitido ("true"/"false"/texto).</summary>
    ReadValue ReadJson(string fileId, string key);
    /// <summary>value = null elimina la clave. Conserva el resto del archivo.</summary>
    void WriteJson(string fileId, string key, string? value);

    /// <summary>Estado de una tarea programada (true habilitada, false deshabilitada, null si no existe).</summary>
    bool? ReadTaskEnabled(string taskPath);
    void SetTaskEnabled(string taskPath, bool enabled);

    int? CurrentRefreshHz();
    int? MaxRefreshHz();
    void SetRefreshHz(int hz);

    uint? ReadPowerAc(Guid subgroup, Guid setting);
    void WritePowerAc(Guid subgroup, Guid setting, uint value);

    bool IsProcessRunning(string processName);
}
