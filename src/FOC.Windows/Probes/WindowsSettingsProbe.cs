using System.Runtime.InteropServices;
using System.Text;
using FOC.Core.Inventory;
using FOC.Windows.Native;
using Microsoft.Win32;
using static Microsoft.Win32.RegistryHive;

namespace FOC.Windows.Probes;

public sealed class WindowsSettingsProbe : IProbe
{
    public string Name => "Configuración de Windows";

    private static readonly Guid SubUsb = new("2a737441-1930-4402-8d77-b2bebba308a3"), UsbSuspend = new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");
    private static readonly Guid SubProc = new("54533251-82be-4824-96c1-47b60b740d00"), ProcMin = new("893dee8e-2bef-41e0-89c6-b55d0929964c");
    public static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"), Ultimate = new("e9a42b02-d5df-448d-aa00-03f14749eb61"), Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");

    public void Collect(ProbeContext ctx)
    {
        var f = ctx.Facts;
        var s = ctx.Inventory.Section("Configuración de Windows para juegos", "");

        // Modo de juego: si el valor no existe, Windows 11 lo tiene activado (valor predeterminado).
        var gm = Reg.GetNumber(CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled");
        f.Set("win.gameMode", gm is null || gm != 0, gm is null ? "registro: valor ausente = predeterminado (activado)" : @"registro HKCU\Software\Microsoft\GameBar\AutoGameModeEnabled");
        s.Add("Modo de juego", gm is null || gm != 0 ? "Activado" : "Desactivado", "registro");

        var dvr = Reg.GetNumber(CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled");
        var cap = Reg.GetNumber(CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled");
        var pol = Reg.GetNumber(LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR");
        if (dvr is { } d) f.Set("win.gameDvr", d != 0, @"registro HKCU\System\GameConfigStore\GameDVR_Enabled");
        if (cap is { } c) f.Set("win.appCapture", c != 0, @"registro HKCU\...\GameDVR\AppCaptureEnabled");
        bool? recording = pol == 0 ? false : (dvr is null && cap is null ? null : (dvr ?? 1) != 0 && (cap ?? 1) != 0);
        if (recording is { } r) f.Set("win.captureActive", r, pol == 0 ? "directiva AllowGameDVR = 0" : "registro GameDVR_Enabled y AppCaptureEnabled");
        s.Add("Capturas de Xbox Game Bar", recording switch { true => "Activadas", false => "Desactivadas", _ => null }, "registro");

        // Plan de energía activo y dos ajustes (API de consulta de powrprof; no se ejecuta powercfg).
        if (NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out var ptr) == 0 && ptr != IntPtr.Zero)
        {
            var scheme = Marshal.PtrToStructure<Guid>(ptr);
            NativeMethods.LocalFree(ptr);
            const string src = "PowerGetActiveScheme";
            f.Set("win.power.scheme", scheme.ToString(), src);
            var name = FriendlyName(scheme);
            f.Set("win.power.schemeName", name, src);
            f.Set("win.power.highPerformance", scheme == HighPerformance || scheme == Ultimate, src);
            f.Set("win.power.ultimate", scheme == Ultimate, src);
            s.Add("Plan de energía", $"{name ?? "?"} ({scheme})", src);
            var sub = SubUsb; var set = UsbSuspend;
            if (NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, out var usb) == 0)
            {
                f.Set("win.power.usbSelectiveSuspend", usb, "PowerReadACValueIndex (1 = activada)");
                s.Add("Suspensión selectiva de USB (con corriente)", usb == 1 ? "Activada" : "Desactivada", "PowerReadACValueIndex");
            }
            sub = SubProc; set = ProcMin;
            if (NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, out var pmin) == 0)
            {
                f.Set("win.power.procMinPct", pmin, "PowerReadACValueIndex");
                s.Add("Estado mínimo del procesador", $"{pmin} %", "PowerReadACValueIndex");
            }
        }
        else ctx.Issue(Name, "No se pudo leer el plan de energía activo");

        // Optimizaciones para juegos en ventana (Configuración → Pantalla → Gráficos).
        var dx = Reg.GetString(CurrentUser, @"Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings");
        var swap = ParseDxSetting(dx, "SwapEffectUpgradeEnable");
        f.Set("win.windowedOptimizations", swap switch { "1" => "Activadas", "0" => "Desactivadas", _ => "Predeterminado" }, @"registro HKCU\...\DirectX\UserGpuPreferences");
        s.Add("Optimizaciones para juegos en ventana", swap switch { "1" => "Activadas", "0" => "Desactivadas", _ => "Predeterminado de Windows" }, "registro");

        // Horas activas de Windows Update (para que no reinicie mientras se juega).
        var ahs = Reg.GetNumber(LocalMachine, @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings", "ActiveHoursStart");
        var ahe = Reg.GetNumber(LocalMachine, @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings", "ActiveHoursEnd");
        var smart = Reg.GetNumber(LocalMachine, @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings", "SmartActiveHoursState");
        if (ahs is { } a && ahe is { } b)
        {
            f.Set("win.wu.activeHours", $"{a:00}:00-{b:00}:00", @"registro ...\WindowsUpdate\UX\Settings");
            f.Set("win.wu.activeHoursSpan", (b - a + 24) % 24, @"registro ...\WindowsUpdate\UX\Settings");
            s.Add("Horas activas de Windows Update", $"{a:00}:00 - {b:00}:00" + (smart == 1 ? " (automáticas)" : ""), "registro");
        }

        // WSL (para el ajuste M5 de memoria de la VM).
        var distros = Reg.SubKeys(CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Lxss");
        f.Set("wsl.installed", distros.Length > 0, @"registro HKCU\...\Lxss");
        var wslcfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".wslconfig");
        f.Set("wsl.configExists", File.Exists(wslcfg), "existencia de %USERPROFILE%\\.wslconfig");
        if (distros.Length > 0) s.Add("WSL", $"{distros.Length} distribución(es) registradas" + (File.Exists(wslcfg) ? " · .wslconfig presente" : " · sin .wslconfig (límite de memoria predeterminado)"), "registro");
    }

    private static string? FriendlyName(Guid scheme)
    {
        uint size = 0;
        NativeMethods.PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, null, ref size);
        if (size == 0 || size > 4096) return null;
        var buf = new byte[size];
        if (NativeMethods.PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, buf, ref size) != 0) return null;
        return Encoding.Unicode.GetString(buf).TrimEnd('\0');
    }

    internal static string? ParseDxSetting(string? all, string name)
    {
        if (string.IsNullOrEmpty(all)) return null;
        foreach (var part in all.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0].Equals(name, StringComparison.OrdinalIgnoreCase)) return kv[1];
        }
        return null;
    }
}

/// <summary>Aplicaciones de inicio: claves Run, carpetas de Inicio y tareas de inicio de aplicaciones empaquetadas.</summary>
public sealed class StartupProbe : IProbe
{
    public string Name => "Aplicaciones de inicio";
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    /// <summary>Aplicaciones que la auditoría señaló (A1, B4, S8...) → clave de hecho.</summary>
    private static readonly (string Key, string[] Patterns)[] Watched =
    [
        ("roblox", ["Roblox"]), ("securityHealth", ["SecurityHealth"]), ("teams", ["Teams"]), ("lively", ["Lively"]),
        ("battlenet", ["Battle.net"]), ("discord", ["Discord"]), ("steam", ["Steam"]), ("ghub", ["LGHUB", "G HUB"]),
        ("epic", ["EpicGamesLauncher", "Epic Games"]), ("javaUpdate", ["SunJavaUpdateSched", "jusched"]), ("codex", ["Codex"]),
        ("msStart", ["MicrosoftStart", "Microsoft Start", "MSN"]), ("onedrive", ["OneDrive"]),
    ];

    public void Collect(ProbeContext ctx)
    {
        var list = ctx.Snapshot.Startup;
        void FromRun(RegistryHive hive, RegistryView view, string approvedSub, string scope)
        {
            var approved = Reg.Values(hive, $@"{Approved}\{approvedSub}").ToDictionary(v => v.Name, v => v.Value, StringComparer.OrdinalIgnoreCase);
            foreach (var (name, value) in Reg.Values(hive, Run, view))
            {
                if (string.IsNullOrEmpty(name)) continue;
                bool? enabled = approved.TryGetValue(name, out var st) && st is byte[] b && b.Length > 0 ? (b[0] & 1) == 0 : true;
                list.Add(new StartupEntry(name, ExeName(value as string), $@"{(hive == CurrentUser ? "HKCU" : "HKLM")}\...\Run{(view == RegistryView.Registry32 ? " (32 bits)" : "")}", enabled, scope));
            }
        }
        FromRun(CurrentUser, RegistryView.Registry64, "Run", "Usuario");
        FromRun(LocalMachine, RegistryView.Registry64, "Run", "Equipo");
        FromRun(LocalMachine, RegistryView.Registry32, "Run32", "Equipo");

        var folderApproved = Reg.Values(CurrentUser, $@"{Approved}\StartupFolder").ToDictionary(v => v.Name, v => v.Value, StringComparer.OrdinalIgnoreCase);
        foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup) })
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.EnumerateFiles(dir).Where(p => !p.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)))
                {
                    var fn = Path.GetFileName(file);
                    bool? enabled = folderApproved.TryGetValue(fn, out var st) && st is byte[] b && b.Length > 0 ? (b[0] & 1) == 0 : true;
                    list.Add(new StartupEntry(Path.GetFileNameWithoutExtension(file), fn, "Carpeta Inicio", enabled, "Usuario"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ctx.Issue(Name, ex.Message, true); }
        }

        // Aplicaciones empaquetadas (Microsoft Store): estado documentado de StartupTaskState (2 o 4 = activada).
        const string appModel = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";
        foreach (var pkg in Reg.SubKeys(CurrentUser, appModel))
            foreach (var task in Reg.SubKeys(CurrentUser, $@"{appModel}\{pkg}"))
                if (Reg.GetNumber(CurrentUser, $@"{appModel}\{pkg}\{task}", "State") is { } state)
                    list.Add(new StartupEntry(PackageName(pkg), task, "Tarea de inicio (aplicación de la Store)", state is 2 or 4, "Usuario"));

        var f = ctx.Facts;
        const string src = "claves Run, StartupApproved, carpetas de Inicio y tareas de inicio";
        f.Set("startup.enabledCount", list.Count(e => e.Enabled == true), src);
        foreach (var (key, patterns) in Watched)
        {
            var hits = list.Where(e => patterns.Any(p => e.Name.Contains(p, StringComparison.OrdinalIgnoreCase) || e.Executable.Contains(p, StringComparison.OrdinalIgnoreCase))).ToList();
            f.Set($"startup.{key}.enabled", hits.Any(h => h.Enabled == true), src + (hits.Count == 0 ? " (sin entrada)" : ""));
        }

        var s = ctx.Inventory.Section("Aplicaciones de inicio", "");
        s.Add("Habilitadas", $"{list.Count(e => e.Enabled == true)} de {list.Count}", src);
    }

    internal static string ExeName(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return "";
        var c = command.Trim();
        string path = c.StartsWith('"') ? c[1..Math.Max(1, c.IndexOf('"', 1))] : c.Split(' ')[0];
        try { return Path.GetFileName(path); } catch { return path; }
    }

    private static string PackageName(string familyName)
    {
        var n = familyName.Split('_')[0];
        int dot = n.LastIndexOf('.');
        return dot > 0 && dot < n.Length - 1 ? n[(dot + 1)..] + " (" + n + ")" : n;
    }
}
