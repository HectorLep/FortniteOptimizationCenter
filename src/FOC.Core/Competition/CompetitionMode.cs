using System.Text.Json;

namespace FOC.Core.Competition;

/// <summary>Qué hace la aplicación con un proceso abierto en el Modo Competición.</summary>
public enum ProcessClass
{
    /// <summary>Nunca se muestra como cerrable: sistema, seguridad, NVIDIA, Epic/Easy Anti-Cheat, terminales y esta app.</summary>
    Protegido,
    /// <summary>De la lista de aplicaciones pesadas conocidas: marcada por defecto.</summary>
    Conocido,
    /// <summary>Otra aplicación con ventana y mucha memoria: se muestra desmarcada.</summary>
    Otro,
    /// <summary>
    /// No reconocida pero con consumo alto ahora mismo (más de <see cref="CompetitionPolicy.HeavyCpuPercent"/> % de CPU o
    /// <see cref="CompetitionPolicy.HeavyRamMB"/> MB de RAM): se muestra marcada.
    /// </summary>
    Pesado,
    /// <summary>Se informa pero no se cierra desde aquí (p. ej. la máquina virtual de WSL/Docker).</summary>
    SoloInformativo,
}

/// <summary><paramref name="Reopen"/> = false para procesos auxiliares que arranca la aplicación principal (no se reabren solos).</summary>
public sealed record KnownApp(string Display, bool DefaultChecked, string? Note = null, bool Reopen = true);

/// <summary>
/// Política (pura, sin acceso al sistema) de qué procesos puede cerrar el Modo Competición. La lista de protegidos
/// gana siempre a cualquier otra regla.
/// </summary>
public static class CompetitionPolicy
{
    public const string ProfileId = "competicion";

    /// <summary>Ajustes que al salir se proponen conservar (no tiene sentido volver a 60 Hz ni reactivar el bucle de GameDVR).</summary>
    public static readonly IReadOnlySet<string> PermanentByDefault = new HashSet<string>(StringComparer.Ordinal) { "WIN-DISP-01", "WIN-CAP-01" };

    /// <summary>Aplicaciones pesadas conocidas (nombre del proceso sin .exe, en minúsculas).</summary>
    public static readonly IReadOnlyDictionary<string, KnownApp> Known = new Dictionary<string, KnownApp>(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = new("Google Chrome", true, "Al reabrirlo puede restaurar las pestañas."),
        ["msedge"] = new("Microsoft Edge", true),
        ["brave"] = new("Brave", true),
        ["firefox"] = new("Firefox", true),
        ["opera"] = new("Opera", true),
        ["Docker Desktop"] = new("Docker Desktop", true, "Detiene los contenedores."),
        ["com.docker.backend"] = new("Docker (servicio de la aplicación)", true, null, false),
        ["dnplayer"] = new("LDPlayer", true),
        ["LdVBoxHeadless"] = new("LDPlayer (máquina virtual)", true, null, false),
        ["MuMuPlayer"] = new("MuMu Player", true),
        ["MuMuVMMHeadless"] = new("MuMu Player (máquina virtual)", true, null, false),
        ["HD-Player"] = new("BlueStacks", true),
        ["RobloxPlayerBeta"] = new("Roblox", true),
        ["RobloxStudioBeta"] = new("Roblox Studio", true, "Guarde antes: los cambios sin guardar se pierden si hay que forzar el cierre."),
        ["ChatGPT"] = new("ChatGPT", true),
        ["Code"] = new("Visual Studio Code", true, "VS Code conserva los archivos sin guardar, pero las tareas en curso se detienen."),
        ["ms-teams"] = new("Microsoft Teams", true),
        ["Teams"] = new("Microsoft Teams (clásico)", true),
        ["Spotify"] = new("Spotify", true),
        ["LogiOptionsPlus"] = new("Logi Options+", true, "Los botones personalizados del ratón dejan de funcionar hasta reabrirlo."),
        ["logioptionsplus_agent"] = new("Logi Options+ (agente)", true, null, false),
        ["lghub"] = new("Logitech G HUB", true, "Los perfiles del ratón guardados en la memoria del ratón siguen funcionando."),
        ["lghub_agent"] = new("Logitech G HUB (agente)", true, null, false),
        ["Discord"] = new("Discord", true, "Desmárquelo si está en una llamada."),
        ["steamwebhelper"] = new("Steam (navegador interno)", true, null, false),
        ["steam"] = new("Steam", true),
        ["Battle.net"] = new("Battle.net", true),
        ["OneDrive"] = new("OneDrive", true, "Pausa la sincronización hasta reabrirlo."),
        ["Lively"] = new("Lively Wallpaper", true),
    };

    /// <summary>Procesos informativos: se muestran con su memoria, pero no se cierran desde aquí.</summary>
    public static readonly IReadOnlyDictionary<string, string> InfoOnly = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["vmmem"] = "Máquina virtual de WSL/Docker: se libera al cerrar Docker Desktop o al apagar WSL. No se cierra desde aquí.",
        ["vmmemWSL"] = "Máquina virtual de WSL/Docker: se libera al cerrar Docker Desktop o al apagar WSL. No se cierra desde aquí.",
    };

    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Núcleo de Windows y escritorio.
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost", "dwm", "explorer",
        "fontdrvhost", "sihost", "ctfmon", "taskhostw", "RuntimeBroker", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost",
        "SearchIndexer", "TextInputHost", "audiodg", "conhost", "dllhost", "spoolsv", "WmiPrvSE", "Memory Compression", "SecurityHealthService",
        "SecurityHealthSystray", "MsMpEng", "NisSrv", "MpDefenderCoreService", "smartscreen", "SgrmBroker", "WUDFHost", "dasHost", "LockApp",
        "ApplicationFrameHost", "SystemSettings", "UserOOBEBroker", "CompPkgSrv", "backgroundTaskHost", "msedgewebview2", "Widgets",
        "WidgetService", "PhoneExperienceHost", "GameBar", "GameBarFTServer", "gamingservices", "gamingservicesnet", "XboxPcAppFT",
        // NVIDIA (controlador y servicios).
        "nvcontainer", "NVDisplay.Container", "nvsphelper64", "NVIDIA Overlay", "NVIDIA app", "NVIDIA Share", "NVIDIA Web Helper", "nvtelemetry",
        // Epic, Fortnite y antitrampas.
        "EpicGamesLauncher", "EpicWebHelper", "EpicOnlineServices", "EOSOverlayRenderer-Win64-Shipping", "FortniteLauncher", "FortniteClient-Win64-Shipping",
        "FortniteClient-Win64-Shipping_EAC", "FortniteClient-Win64-Shipping_EAC_EOS", "FortniteClient-Win64-Shipping_BE", "FortniteBootstrapper",
        "EasyAntiCheat", "EasyAntiCheat_EOS", "EasyAntiCheat_Setup", "BEService", "BEService_x64", "UnrealCEFSubProcess", "CrashReportClient",
        // Terminales, shells y asistentes que pueden estar ejecutando esta misma sesión de trabajo.
        "WindowsTerminal", "OpenConsole", "powershell", "pwsh", "cmd", "wsl", "wslhost", "wslservice", "bash", "node", "claude",
        // Esta aplicación.
        "FortniteOptimizationCenter", "FOC.App", "foc-sondas",
    };

    private static readonly string[] ProtectedPrefixes = ["EasyAntiCheat", "FortniteClient", "nv", "NVIDIA", "Epic", "MsMp", "SecurityHealth"];

    /// <summary>Carpetas del sistema: lo que se ejecuta desde ahí no se cierra nunca.</summary>
    private static readonly string[] ProtectedDirs = [@"\Windows\", @"\Program Files\Windows Defender", @"\ProgramData\Microsoft\Windows Defender", @"\NVIDIA Corporation\", @"\Epic Games\", @"\EasyAntiCheat"];

    /// <summary>Umbrales de consumo real a partir de los cuales una app no reconocida se propone cerrar (premarcada).</summary>
    public const double HeavyCpuPercent = 10, HeavyRamMB = 500;

    /// <summary>
    /// Editores e IDE: pueden tener trabajo sin guardar o estar ejecutando esta misma sesión de trabajo, así que el
    /// umbral de consumo nunca los premarca (las terminales ya están en la lista de protegidos).
    /// </summary>
    private static readonly HashSet<string> DevTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "devenv", "rider64", "idea64", "pycharm64", "webstorm64", "clion64", "goland64", "phpstorm64", "studio64", "Cursor", "Windsurf",
        "sublime_text", "notepad++", "zed", "VSCodium", "Code - Insiders", "blender", "UnrealEditor", "Unity",
        // Entornos de ejecución y compiladores que suelen sostener esa sesión (servidores de compilación, pruebas, scripts).
        "dotnet", "MSBuild", "VBCSCompiler", "python", "pythonw", "py", "java", "git", "deno", "bun",
    };

    public static bool IsDevTool(string name) => DevTools.Contains(name);

    /// <summary>Apps pesadas que el usuario guardó en su lista (games.json). Se sustituye entera, nunca se edita en sitio.</summary>
    private static volatile IReadOnlyDictionary<string, KnownApp> _userKnown = new Dictionary<string, KnownApp>(StringComparer.OrdinalIgnoreCase);

    public static void SetUserHeavyApps(IEnumerable<(string Process, string Display)> apps) =>
        _userKnown = apps.Where(a => !IsProtected(a.Process, null))
            .GroupBy(a => a.Process, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => new KnownApp(g.First().Display, true, "Guardada en su lista de apps pesadas."), StringComparer.OrdinalIgnoreCase);

    /// <summary>App conocida: de la lista integrada o de la lista del usuario.</summary>
    public static bool TryGetKnown(string name, out KnownApp app)
    {
        if (Known.TryGetValue(name, out var k) || _userKnown.TryGetValue(name, out k)) { app = k; return true; }
        app = null!;
        return false;
    }

    public static bool IsKnown(string name) => TryGetKnown(name, out _);
    public static bool IsUserHeavy(string name) => _userKnown.ContainsKey(name) && !Known.ContainsKey(name);

    public static bool IsProtected(string name, string? path)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        if (ProtectedNames.Contains(name)) return true;
        if (ProtectedPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) && !Known.ContainsKey(name)) return true;
        if (path is not null && ProtectedDirs.Any(d => path.Contains(d, StringComparison.OrdinalIgnoreCase))) return true;
        return false;
    }

    /// <summary>
    /// Clasifica un grupo de procesos con el mismo nombre. <paramref name="otherSession"/> = el proceso pertenece a
    /// otra sesión (servicios): nunca se cierra. Para una app no reconocida, su consumo real decide: por encima de
    /// los umbrales es <see cref="ProcessClass.Pesado"/> (premarcada, salvo editores e IDE); con ventana y 250 MB o
    /// más es <see cref="ProcessClass.Otro"/> (desmarcada); si no, no se muestra.
    /// </summary>
    public static ProcessClass Classify(string name, string? path, bool otherSession, double memMB, bool hasWindow, double cpuPercent = 0)
    {
        if (InfoOnly.ContainsKey(name)) return ProcessClass.SoloInformativo;
        if (otherSession || IsProtected(name, path)) return ProcessClass.Protegido;
        if (IsKnown(name)) return ProcessClass.Conocido;
        bool heavy = cpuPercent > HeavyCpuPercent || memMB > HeavyRamMB;
        if (heavy && !IsDevTool(name)) return ProcessClass.Pesado;
        return (hasWindow && memMB >= 250) || heavy ? ProcessClass.Otro : ProcessClass.Protegido;
    }

    /// <summary>Por qué una app no reconocida se propone cerrar (texto para la interfaz).</summary>
    public static string HeavyReason(double cpuPercent, double memMB) =>
        string.Join(" y ", new[] { cpuPercent > HeavyCpuPercent ? $"{cpuPercent:0.#} % de CPU (más de {HeavyCpuPercent:0} %)" : null, memMB > HeavyRamMB ? $"{memMB:N0} MB de RAM (más de {HeavyRamMB:0} MB)" : null }.OfType<string>());

    /// <summary>
    /// Se fuerza tras la espera: las conocidas y las pesadas sin ventana (no hay ventana a la que pedir cerrar ni
    /// documento que guardar en pantalla). Una app no reconocida con ventana podría estar pidiendo guardar: no se fuerza.
    /// </summary>
    public static bool MayForceKill(ProcessClass c, bool hasWindow = true) => c == ProcessClass.Conocido || (c == ProcessClass.Pesado && !hasWindow);

    /// <summary>
    /// «Forzar cierre» manual del selector en vivo: cualquier proceso de esta sesión que no sea protegido (sistema,
    /// seguridad, NVIDIA, Epic, Easy Anti-Cheat, terminales, esta app) ni informativo (máquina virtual de WSL).
    /// </summary>
    public static bool MayForceKillManually(string name, string? path, bool otherSession) =>
        !otherSession && !InfoOnly.ContainsKey(name) && !IsProtected(name, path);

    /// <summary>Si se guarda en session_closed_apps.json para ofrecer reabrirla al salir del modo.</summary>
    public static bool ShouldOfferReopen(string name, bool hadWindow) =>
        TryGetKnown(name, out var k) ? k.Reopen : hadWindow;

    /// <summary>Comprobación antes de reabrir: un .exe existente fuera de las carpetas protegidas.</summary>
    public static bool IsReopenable(string? path) =>
        path is not null && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Path.IsPathFullyQualified(path)
        && !IsProtected(Path.GetFileNameWithoutExtension(path), path);
}

public sealed class ClosedApp
{
    public string Name { get; set; } = "";
    public string Display { get; set; } = "";
    public string? Path { get; set; }
    public bool Forced { get; set; }
}

public sealed class CompetitionState
{
    public int SchemaVersion { get; set; } = 1;
    public bool Active { get; set; }
    public DateTimeOffset? ActivatedAt { get; set; }
    /// <summary>Ajustes que el modo aplicó en esta activación (los que tienen registro de reversión).</summary>
    public List<string> AppliedIds { get; set; } = [];
}

/// <summary>Estado del Modo Competición en disco: competicion.json y session_closed_apps.json.</summary>
public sealed class CompetitionStore(string dir)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    public string Dir { get; } = dir;
    public string StateFile => System.IO.Path.Combine(Dir, "competicion.json");
    public string ClosedAppsFile => System.IO.Path.Combine(Dir, "session_closed_apps.json");

    public CompetitionState LoadState() => Load<CompetitionState>(StateFile) ?? new CompetitionState();
    public void SaveState(CompetitionState s) => Save(StateFile, s);
    public List<ClosedApp> LoadClosedApps() => Load<List<ClosedApp>>(ClosedAppsFile) ?? [];
    public void SaveClosedApps(List<ClosedApp> apps) => Save(ClosedAppsFile, apps);
    public void ClearClosedApps() { try { File.Delete(ClosedAppsFile); } catch (IOException) { } }

    private static T? Load<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json) : null; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    private void Save<T>(string file, T value)
    {
        Directory.CreateDirectory(Dir);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json));
        File.Move(tmp, file, overwrite: true);
    }
}
