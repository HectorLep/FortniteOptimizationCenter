using Microsoft.Win32;

namespace FOC.Windows.Native;

/// <summary>Lectura de registro. Abre siempre las claves en modo solo lectura (OpenSubKey sin escritura).</summary>
public static class Reg
{
    public static object? Get(RegistryHive hive, string key, string name)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var k = root.OpenSubKey(key, writable: false);
            return k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    public static string? GetString(RegistryHive hive, string key, string name) => Get(hive, key, name) switch
    {
        string s => s,
        string[] a => string.Join(";", a),
        null => null,
        var o => Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture)
    };

    public static long? GetNumber(RegistryHive hive, string key, string name) => Get(hive, key, name) switch
    {
        int i => i,
        long l => l,
        string s when long.TryParse(s, out var v) => v,
        _ => null
    };

    public static bool KeyExists(RegistryHive hive, string key)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var k = root.OpenSubKey(key, writable: false);
            return k is not null;
        }
        catch { return false; }
    }

    public static string[] SubKeys(RegistryHive hive, string key)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var k = root.OpenSubKey(key, writable: false);
            return k?.GetSubKeyNames() ?? [];
        }
        catch { return []; }
    }

    public static IReadOnlyList<(string Name, object? Value)> Values(RegistryHive hive, string key, RegistryView view = RegistryView.Registry64)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var k = root.OpenSubKey(key, writable: false);
            if (k is null) return [];
            return k.GetValueNames().Select(n => (n, k.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames))).ToList();
        }
        catch { return []; }
    }
}
