using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using FOC.Core.Catalog;
using FOC.Core.Execution;
using FOC.Windows.Native;
using FOC.Windows.Probes;
using Microsoft.Win32;

namespace FOC.Windows.Execution;

/// <summary>
/// Implementación real de <see cref="ISystemAccess"/>. Es la ÚNICA clase de la solución que escribe en el sistema,
/// y solo mediante API nativas: Microsoft.Win32.Registry, ChangeDisplaySettingsEx, PowerWriteACValueIndex y la
/// edición estructurada de GameUserSettings.ini. Cada escritura de registro se vuelve a comprobar contra la lista
/// permitida del validador (defensa en profundidad).
///
/// Modo aislado (sandboxRoot != null): el registro se redirige a HKCU\&lt;sandboxRoot&gt;\&lt;hive&gt;\&lt;clave&gt;, el ini a
/// un archivo temporal y la pantalla y la energía a valores en memoria. Sirve para probar el motor sin tocar nada real.
/// </summary>
public sealed class WindowsSystemAccess(string? sandboxRoot = null, string? sandboxIni = null) : ISystemAccess
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private int _fakeHz = 60;
    private readonly Dictionary<(Guid, Guid), uint> _fakePower = [];
    public bool IsSandbox => sandboxRoot is not null;

    // ---------- Registro ----------

    private (RegistryKey Root, string Key) Resolve(string hive, string key)
    {
        if (sandboxRoot is not null) return (RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64), $@"{sandboxRoot}\{hive}\{key}");
        var h = hive switch { "HKCU" => RegistryHive.CurrentUser, "HKLM" => RegistryHive.LocalMachine, _ => throw new ArgumentException("Colmena no permitida: " + hive) };
        return (RegistryKey.OpenBaseKey(h, RegistryView.Registry64), key);
    }

    public ReadValue ReadRegistry(string hive, string key, string name)
    {
        var (root, k) = Resolve(hive, key);
        using (root)
        using (var sub = root.OpenSubKey(k, writable: false))
        {
            if (sub is null || !sub.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase)) return new ReadValue(false, null, null);
            var kind = sub.GetValueKind(name);
            var v = sub.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return kind switch
            {
                RegistryValueKind.DWord => new ReadValue(true, "DWord", unchecked((uint)(int)v!).ToString(CultureInfo.InvariantCulture)),
                RegistryValueKind.String or RegistryValueKind.ExpandString => new ReadValue(true, "String", (string?)v),
                RegistryValueKind.Binary => new ReadValue(true, "Binary", Convert.ToHexString((byte[])v!)),
                _ => new ReadValue(true, kind.ToString(), Convert.ToString(v, CultureInfo.InvariantCulture))
            };
        }
    }

    public void WriteRegistry(string hive, string key, string name, string kind, string value)
    {
        Guard(hive, key, name);
        var (root, k) = Resolve(hive, key);
        using (root)
        using (var sub = root.CreateSubKey(k, writable: true) ?? throw new IOException("No se pudo abrir la clave"))
        {
            switch (kind)
            {
                case "DWord": sub.SetValue(name, unchecked((int)uint.Parse(value, CultureInfo.InvariantCulture)), RegistryValueKind.DWord); break;
                case "String": sub.SetValue(name, value, RegistryValueKind.String); break;
                case "Binary": sub.SetValue(name, Convert.FromHexString(value), RegistryValueKind.Binary); break;
                default: throw new NotSupportedException("Tipo de valor no admitido: " + kind);
            }
        }
    }

    public void DeleteRegistryValue(string hive, string key, string name)
    {
        Guard(hive, key, name);
        var (root, k) = Resolve(hive, key);
        using (root)
        using (var sub = root.OpenSubKey(k, writable: true))
            sub?.DeleteValue(name, throwOnMissingValue: false);
    }

    private void Guard(string hive, string key, string name)
    {
        // Las entradas de inicio se validan por clave (el nombre es el de la aplicación).
        bool startup = hive == "HKCU" && key.Equals(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", StringComparison.OrdinalIgnoreCase);
        if (!startup && !ManifestValidator.IsRegistryTargetAllowed(hive, key, name, out _))
            throw new UnauthorizedAccessException($@"Destino fuera de la lista permitida: {hive}\{key}\{name}");
    }

    public IReadOnlyList<string> UserRunEntries()
    {
        var (root, k) = Resolve("HKCU", RunKey);
        using (root)
        using (var sub = root.OpenSubKey(k, false))
            return sub?.GetValueNames().Where(n => n.Length > 0).ToList() ?? [];
    }

    // ---------- GameUserSettings.ini ----------

    private string IniPath(string fileId) => fileId == "FortniteGameUserSettings"
        ? sandboxIni ?? FortniteProbe.SettingsFile
        : throw new ArgumentException("Archivo no permitido: " + fileId);

    public ReadValue ReadIni(string fileId, string section, string key)
    {
        var path = IniPath(fileId);
        if (!File.Exists(path)) return new ReadValue(false, null, null);
        var (lines, _) = ReadLines(path);
        int s = FindSection(lines, section);
        if (s < 0) return new ReadValue(false, null, null);
        for (int i = s + 1; i < lines.Count && !IsHeader(lines[i]); i++)
            if (KeyOf(lines[i]) is { } k && k.Equals(key, StringComparison.OrdinalIgnoreCase)) return new ReadValue(true, "String", lines[i][(lines[i].IndexOf('=') + 1)..].Trim());
        return new ReadValue(false, null, null);
    }

    public void WriteIni(string fileId, string section, string key, string? value)
    {
        var path = IniPath(fileId);
        if (!File.Exists(path)) throw new FileNotFoundException("No existe GameUserSettings.ini", path);
        var (lines, enc) = ReadLines(path);
        int s = FindSection(lines, section);
        if (s < 0)
        {
            if (value is null) return;
            lines.Add($"[{section}]"); lines.Add($"{key}={value}");
        }
        else
        {
            int found = -1, end = s + 1;
            for (; end < lines.Count && !IsHeader(lines[end]); end++)
                if (KeyOf(lines[end]) is { } k && k.Equals(key, StringComparison.OrdinalIgnoreCase)) found = end;
            if (found >= 0) { if (value is null) lines.RemoveAt(found); else lines[found] = $"{KeyOf(lines[found])}={value}"; }
            else if (value is not null) lines.Insert(s + 1, $"{key}={value}");
        }
        var tmp = path + ".foc.tmp";
        File.WriteAllText(tmp, string.Join("\r\n", lines) + "\r\n", enc);
        File.Move(tmp, path, overwrite: true);
    }

    public string? BackupFile(string fileId, string destDir)
    {
        var path = fileId == "FortniteGameUserSettings" ? IniPath(fileId) : JsonPath(fileId);
        if (!File.Exists(path)) return null;
        Directory.CreateDirectory(destDir);
        var dest = Path.Combine(destDir, $"{Path.GetFileNameWithoutExtension(path)}_{fileId}_{DateTime.Now:yyyyMMdd_HHmmss}{Path.GetExtension(path)}");
        File.Copy(path, dest, overwrite: false);
        return dest;
    }

    // ---------- Preferencias JSON de apps (lista cerrada) ----------

    private readonly Dictionary<string, string> _sandboxJson = [];

    private string JsonPath(string fileId)
    {
        if (!ManifestValidator.AllowedJsonSettings.Keys.Any(k => k.File == fileId)) throw new ArgumentException("Archivo no permitido: " + fileId);
        if (sandboxRoot is not null) return _sandboxJson.TryGetValue(fileId, out var p) ? p : Path.Combine(Path.GetTempPath(), $"foc-sandbox-{fileId}.json");
        return fileId switch
        {
            "DiscordSettings" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "discord", "settings.json"),
            _ => throw new ArgumentException("Archivo no permitido: " + fileId)
        };
    }

    /// <summary>Solo pruebas en modo aislado: fija la ruta del JSON de un archivo permitido.</summary>
    public void SetSandboxJson(string fileId, string path) { if (sandboxRoot is null) throw new InvalidOperationException(); _sandboxJson[fileId] = path; }

    public ReadValue ReadJson(string fileId, string key)
    {
        var path = JsonPath(fileId);
        if (!File.Exists(path)) return new ReadValue(false, ChangeEngine.JsonNoFile, null);
        var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path)) as System.Text.Json.Nodes.JsonObject
                   ?? throw new InvalidDataException("El archivo de preferencias no es un objeto JSON");
        if (!root.TryGetPropertyValue(key, out var node) || node is null) return new ReadValue(false, null, null);
        var v = node.GetValueKind() switch
        {
            System.Text.Json.JsonValueKind.True => "true",
            System.Text.Json.JsonValueKind.False => "false",
            _ => node.ToJsonString()
        };
        return new ReadValue(true, "String", v);
    }

    public void WriteJson(string fileId, string key, string? value)
    {
        if (!ManifestValidator.AllowedJsonSettings.ContainsKey((fileId, key))) throw new UnauthorizedAccessException($"Preferencia fuera de la lista permitida: {fileId} {key}");
        var path = JsonPath(fileId);
        if (!File.Exists(path)) throw new FileNotFoundException("No existe el archivo de preferencias", path);
        var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path)) as System.Text.Json.Nodes.JsonObject
                   ?? throw new InvalidDataException("El archivo de preferencias no es un objeto JSON");
        if (value is null) root.Remove(key);
        else root[key] = value switch { "true" => true, "false" => false, _ => value };
        var tmp = path + ".foc.tmp";
        File.WriteAllText(tmp, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    // ---------- Tareas programadas (API COM del Programador de tareas, sin schtasks) ----------

    private readonly Dictionary<string, bool> _fakeTasks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Solo pruebas en modo aislado: crea una tarea ficticia.</summary>
    public void SetSandboxTask(string path, bool enabled) { if (sandboxRoot is null) throw new InvalidOperationException(); _fakeTasks[path] = enabled; }

    private static object? OpenTask(string taskPath)
    {
        int i = taskPath.LastIndexOf('\\');
        if (i < 0) return null;
        var folderPath = i == 0 ? "\\" : taskPath[..i];
        var name = taskPath[(i + 1)..];
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new IOException("El Programador de tareas no está disponible");
        dynamic svc = Activator.CreateInstance(type)!;
        svc.Connect();
        try
        {
            dynamic folder = svc.GetFolder(folderPath);
            return folder.GetTask(name);
        }
        // El enlazador COM traduce «no existe» a FileNotFound/DirectoryNotFound o a COMException según el caso.
        catch (Exception ex) when ((uint)ex.HResult is 0x80070002 or 0x80070003) { return null; }
    }

    public bool? ReadTaskEnabled(string taskPath)
    {
        if (sandboxRoot is not null) return _fakeTasks.TryGetValue(taskPath, out var e) ? e : null;
        dynamic? t = OpenTask(taskPath);
        return t is null ? null : (bool)t.Enabled;
    }

    public void SetTaskEnabled(string taskPath, bool enabled)
    {
        if (!ManifestValidator.AllowedTasks.Contains(taskPath)) throw new UnauthorizedAccessException("Tarea fuera de la lista permitida: " + taskPath);
        if (sandboxRoot is not null) { if (!_fakeTasks.ContainsKey(taskPath)) throw new IOException("La tarea no existe"); _fakeTasks[taskPath] = enabled; return; }
        dynamic t = OpenTask(taskPath) ?? throw new IOException("La tarea no existe: " + taskPath);
        t.Enabled = enabled;
    }

    private static (List<string>, Encoding) ReadLines(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sr = new StreamReader(fs, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        var text = sr.ReadToEnd();
        return (text.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd('\r')).Reverse().SkipWhile(l => l.Length == 0).Reverse().ToList(), sr.CurrentEncoding);
    }

    private static bool IsHeader(string l) => l.TrimStart().StartsWith('[') && l.TrimEnd().EndsWith(']');
    private static int FindSection(List<string> lines, string section) => lines.FindIndex(l => IsHeader(l) && l.Trim()[1..^1].Equals(section, StringComparison.OrdinalIgnoreCase));
    private static string? KeyOf(string l) { int i = l.IndexOf('='); return i > 0 ? l[..i].Trim() : null; }

    // ---------- Pantalla ----------

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(string? deviceName, ref NativeMethods.DEVMODEW mode, IntPtr hwnd, uint flags, IntPtr lParam);
    private const uint CDS_UPDATEREGISTRY = 0x1, CDS_TEST = 0x2, DM_DISPLAYFREQUENCY = 0x400000;

    private static string? PrimaryDevice()
    {
        var a = new NativeMethods.DISPLAY_DEVICEW { cb = Marshal.SizeOf<NativeMethods.DISPLAY_DEVICEW>() };
        for (uint i = 0; NativeMethods.EnumDisplayDevicesW(null, i, ref a, 0); i++)
        {
            if ((a.StateFlags & NativeMethods.DISPLAY_DEVICE_PRIMARY) != 0) return a.DeviceName;
            a.cb = Marshal.SizeOf<NativeMethods.DISPLAY_DEVICEW>();
        }
        return null;
    }

    private static NativeMethods.DEVMODEW NewMode() => new() { dmSize = (ushort)Marshal.SizeOf<NativeMethods.DEVMODEW>(), dmDeviceName = "", dmFormName = "" };

    public int? CurrentRefreshHz()
    {
        if (sandboxRoot is not null) return _fakeHz;
        var dm = NewMode();
        return NativeMethods.EnumDisplaySettingsW(PrimaryDevice(), NativeMethods.ENUM_CURRENT_SETTINGS, ref dm) ? (int)dm.dmDisplayFrequency : null;
    }

    public int? MaxRefreshHz()
    {
        if (sandboxRoot is not null) return 100;
        var dev = PrimaryDevice();
        var cur = NewMode();
        if (!NativeMethods.EnumDisplaySettingsW(dev, NativeMethods.ENUM_CURRENT_SETTINGS, ref cur)) return null;
        uint max = 0;
        var m = NewMode();
        for (int i = 0; NativeMethods.EnumDisplaySettingsW(dev, i, ref m) && i < 2000; i++)
        {
            if (m.dmPelsWidth == cur.dmPelsWidth && m.dmPelsHeight == cur.dmPelsHeight && m.dmBitsPerPel == cur.dmBitsPerPel) max = Math.Max(max, m.dmDisplayFrequency);
            m = NewMode();
        }
        return max > 0 ? (int)max : null;
    }

    public void SetRefreshHz(int hz)
    {
        if (hz is < 24 or > 500) throw new ArgumentOutOfRangeException(nameof(hz));
        if (sandboxRoot is not null) { _fakeHz = hz; return; }
        var dev = PrimaryDevice();
        var dm = NewMode();
        if (!NativeMethods.EnumDisplaySettingsW(dev, NativeMethods.ENUM_CURRENT_SETTINGS, ref dm)) throw new IOException("No se pudo leer el modo actual de la pantalla");
        dm.dmDisplayFrequency = (uint)hz;
        dm.dmFields = DM_DISPLAYFREQUENCY;
        int test = ChangeDisplaySettingsExW(dev, ref dm, IntPtr.Zero, CDS_TEST, IntPtr.Zero);
        if (test != 0) throw new IOException($"Windows rechazó {hz} Hz en la prueba previa (código {test})");
        int r = ChangeDisplaySettingsExW(dev, ref dm, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero);
        if (r != 0) throw new IOException($"Windows no aplicó {hz} Hz (código {r})");
    }

    // ---------- Energía ----------

    [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);

    private static Guid ActiveScheme()
    {
        if (NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out var p) != 0 || p == IntPtr.Zero) throw new IOException("No se pudo leer el plan de energía activo");
        var g = Marshal.PtrToStructure<Guid>(p);
        NativeMethods.LocalFree(p);
        return g;
    }

    public uint? ReadPowerAc(Guid subgroup, Guid setting)
    {
        if (sandboxRoot is not null) return _fakePower.TryGetValue((subgroup, setting), out var v) ? v : 1;
        var s = ActiveScheme();
        return NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref s, ref subgroup, ref setting, out var val) == 0 ? val : null;
    }

    public void WritePowerAc(Guid subgroup, Guid setting, uint value)
    {
        if (sandboxRoot is not null) { _fakePower[(subgroup, setting)] = value; return; }
        var s = ActiveScheme();
        var r = PowerWriteACValueIndex(IntPtr.Zero, ref s, ref subgroup, ref setting, value);
        if (r != 0) throw new IOException($"PowerWriteACValueIndex devolvió {r}");
        PowerSetActiveScheme(IntPtr.Zero, ref s);
    }

    public bool IsProcessRunning(string processName)
    {
        var ps = Process.GetProcessesByName(processName);
        try { return ps.Length > 0; } finally { foreach (var p in ps) p.Dispose(); }
    }
}
