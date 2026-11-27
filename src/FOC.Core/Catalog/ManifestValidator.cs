using System.Text.RegularExpressions;

namespace FOC.Core.Catalog;

public enum IssueSeverity { Advertencia, Error }

public sealed record ValidationIssue(string ManifestId, IssueSeverity Severity, string Message)
{
    public override string ToString() => $"[{Severity}] {ManifestId}: {Message}";
}

/// <summary>
/// Valida el catálogo antes de usarlo. Un manifiesto con errores se excluye (no se muestra ni se simula).
/// Protección contra ejecución arbitraria: las acciones solo pueden ser de una lista cerrada de tipos,
/// con parámetros validados y sin metacaracteres de shell. No existe ningún tipo "comando" o "script".
/// </summary>
public static partial class ManifestValidator
{
    [GeneratedRegex(@"^[A-Z][A-Z0-9]{0,5}(-[A-Z0-9]{2,12})+-\d{2}$")] private static partial Regex IdRx();
    [GeneratedRegex(@"^[a-z][a-zA-Z0-9]*(\.[a-zA-Z0-9]+)+$")] private static partial Regex FactKeyRx();
    [GeneratedRegex(@"^(ms-settings:[a-z0-9\-]+|windowsdefender://[a-z]+/?)$")] private static partial Regex SettingsUriRx();
    [GeneratedRegex(@"^\{?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}?$")] private static partial Regex GuidRx();
    [GeneratedRegex(@"^[A-Za-z0-9 _\.\-]{1,128}$")] private static partial Regex RegNameRx();
    [GeneratedRegex(@"^[A-Za-z0-9 _\.\-\\{}]{1,260}$")] private static partial Regex RegKeyRx();

    /// <summary>Tipos de acción admitidos (cerrado). Cualquier otro se rechaza.</summary>
    public static readonly IReadOnlySet<string> AllowedActionTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "RegistryValue", "StartupToggle", "IniValue", "DisplayRefresh", "PowerSetting", "ServiceStartMode", "ScheduledTask", "JsonSetting", "WslConfig", "PageFile", "OptionalFeature"
    };

    /// <summary>Tipos que el motor ejecuta hoy (los demás se pueden declarar, pero el motor los bloquea).</summary>
    public static readonly IReadOnlySet<string> ExecutableActionTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "RegistryValue", "StartupToggle", "IniValue", "DisplayRefresh", "PowerSetting", "ServiceStartMode", "ScheduledTask", "JsonSetting"
    };

    /// <summary>
    /// Tareas programadas que se pueden deshabilitar (lista cerrada, rutas exactas): telemetría, CEIP y
    /// comentarios. Ninguna es de actualización, seguridad, copias ni mantenimiento de disco.
    /// </summary>
    public static readonly IReadOnlySet<string> AllowedTasks = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        @"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser",
        @"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser Exp",
        @"\Microsoft\Windows\Application Experience\ProgramDataUpdater",
        @"\Microsoft\Windows\Application Experience\MareBackup",
        @"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator",
        @"\Microsoft\Windows\Customer Experience Improvement Program\UsbCeip",
        @"\Microsoft\Windows\Autochk\Proxy",
        @"\Microsoft\Windows\Feedback\Siuf\DmClient",
        @"\Microsoft\Windows\Feedback\Siuf\DmClientOnScenarioDownload",
    };

    /// <summary>Preferencias JSON de apps que se pueden cambiar: (archivo, clave de primer nivel, valores admitidos).</summary>
    public static readonly IReadOnlyDictionary<(string File, string Key), string[]> AllowedJsonSettings = new Dictionary<(string, string), string[]>
    {
        [("DiscordSettings", "enableHardwareAcceleration")] = ["true", "false"],
    };

    /// <summary>Prefijos HKCU con nombres de valor restringidos (directivas de navegadores: solo rendimiento).</summary>
    public static readonly IReadOnlyDictionary<string, string[]> RestrictedHkcuNames = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        [@"Software\Policies\Google\Chrome"] = ["HardwareAccelerationModeEnabled", "BackgroundModeEnabled"],
        [@"Software\Policies\Microsoft\Edge"] = ["HardwareAccelerationModeEnabled", "BackgroundModeEnabled", "StartupBoostEnabled"],
        [@"Software\Policies\Microsoft\Windows\Explorer"] = ["DisableSearchBoxSuggestions"],
        [@"Control Panel\Desktop"] = ["MenuShowDelay", "MinAnimate"],
    };

    /// <summary>
    /// Servicios cuyo tipo de inicio se puede cambiar (lista cerrada). Ninguno es de seguridad, actualización,
    /// red, audio, GPU ni antitrampas.
    /// </summary>
    public static readonly IReadOnlySet<string> AllowedServices = new HashSet<string>(StringComparer.Ordinal)
    {
        "DiagTrack", "dmwappushservice", "MapsBroker", "RetailDemo", "Fax", "SysMain", "WerSvc"
    };

    /// <summary>
    /// Compromisos de seguridad que el usuario puede elegir de forma explícita en su propio equipo. Son la única
    /// excepción a los fragmentos prohibidos; el manifiesto debe ser experimental, de riesgo Medio o superior, con
    /// administrador y reinicio (lo comprueba ValidateAction).
    /// </summary>
    public static readonly IReadOnlySet<(string Key, string Name)> SecurityTradeoffValues = new HashSet<(string, string)>
    {
        (@"SYSTEM\CurrentControlSet\Control\DeviceGuard", "EnableVirtualizationBasedSecurity"),
        (@"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled"),
    };

    /// <summary>Prefijos HKCU permitidos. Los de directivas (Software\Policies) exigen administrador.</summary>
    public static readonly IReadOnlyList<string> AllowedRegistryPrefixes =
    [
        @"Software\Microsoft\GameBar",
        @"System\GameConfigStore",
        @"Software\Microsoft\Windows\CurrentVersion\GameDVR",
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
        @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
        @"Control Panel\Desktop\WindowMetrics",
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced",
        @"Software\Policies\Microsoft\Windows\WindowsCopilot",
        @"Software\Policies\Microsoft\Windows\WindowsAI",
        @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications",
        @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
        @"Software\Microsoft\Windows\CurrentVersion\Search",
        @"Software\Microsoft\Siuf\Rules",
        @"Software\Microsoft\InputPersonalization",
        @"Software\Microsoft\Input\TIPC",
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\Bags\AllFolders\Shell",
        @"Software\Policies\Microsoft\Windows\Explorer",
        @"Software\Policies\Google\Chrome",
        @"Software\Policies\Microsoft\Edge",
        @"Control Panel\Desktop",
        @"Software\FortniteOptimizationCenter\Pruebas",
    ];

    /// <summary>HKLM: solo pares exactos (clave, nombre). Todos exigen administrador.</summary>
    public static readonly IReadOnlySet<(string Key, string Name)> AllowedHklmValues = new HashSet<(string, string)>
    {
        (@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode"),
        (@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness"),
        (@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex"),
        (@"SYSTEM\CurrentControlSet\Services\DiagTrack", "Start"),
        (@"SYSTEM\CurrentControlSet\Services\dmwappushservice", "Start"),
        (@"SYSTEM\CurrentControlSet\Services\MapsBroker", "Start"),
        (@"SYSTEM\CurrentControlSet\Services\RetailDemo", "Start"),
        (@"SYSTEM\CurrentControlSet\Services\Fax", "Start"),
        (@"SYSTEM\CurrentControlSet\Services\SysMain", "Start"),
        (@"SYSTEM\CurrentControlSet\Services\WerSvc", "Start"),
        (@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "GPU Priority"),
        (@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Priority"),
        (@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Scheduling Category"),
        (@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "SFIO Priority"),
        (@"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff"),
        (@"SYSTEM\CurrentControlSet\Control", "SvcHostSplitThresholdInKB"),
        (@"SYSTEM\CurrentControlSet\Services\kbdclass\Parameters", "KeyboardDataQueueSize"),
        (@"SYSTEM\CurrentControlSet\Services\mouclass\Parameters", "MouseDataQueueSize"),
        (@"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests"),
        (@"SOFTWARE\Policies\Microsoft\Windows\Windows Feeds", "EnableFeeds"),
        (@"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities"),
        (@"SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities"),
        (@"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode"),
        (@"SOFTWARE\FortniteOptimizationCenter\Pruebas", "Valor"),
    };

    /// <summary>Defensa adicional: estas rutas nunca se aceptan aunque alguien amplíe la lista permitida.</summary>
    private static readonly string[] ForbiddenKeyFragments = ["Defender", "Firewall", "WindowsUpdate", "SecureBoot", "SmartScreen", "Control\\Lsa", "BCD", "DeviceGuard", "EasyAntiCheat", "Image File Execution Options"];

    public static bool IsRegistryTargetAllowed(string hive, string key, string name, out bool needsAdmin)
    {
        needsAdmin = true;
        bool tradeoff = hive == "HKLM" && SecurityTradeoffValues.Any(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (tradeoff) return true;
        if (ForbiddenKeyFragments.Any(f => key.Contains(f, StringComparison.OrdinalIgnoreCase))) return false;
        if (key.Contains("..", StringComparison.Ordinal) || key.StartsWith('\\')) return false;
        if (hive == "HKLM") return AllowedHklmValues.Contains((key, name)) || AllowedHklmValues.Any(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (hive != "HKCU") return false;
        // Gana el prefijo más largo que coincida.
        var prefix = AllowedRegistryPrefixes
            .Where(p => key.Equals(p, StringComparison.OrdinalIgnoreCase) || key.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p.Length).FirstOrDefault();
        if (prefix is null) return false;
        // En los prefijos restringidos solo la clave exacta y los nombres listados (p. ej. en Edge nunca SmartScreen ni actualizaciones).
        if (RestrictedHkcuNames.TryGetValue(prefix, out var names)
            && (!key.Equals(prefix, StringComparison.OrdinalIgnoreCase) || !names.Contains(name, StringComparer.OrdinalIgnoreCase)))
            return false;
        needsAdmin = prefix.StartsWith(@"Software\Policies", StringComparison.OrdinalIgnoreCase);
        return true;
    }

    public static readonly IReadOnlySet<string> AllowedOptionalFeatures = new HashSet<string>(StringComparer.Ordinal) { "VirtualMachinePlatform" };

    private static readonly char[] ForbiddenChars = ['&', '|', ';', '<', '>', '^', '`', '$', '%', '"', '\'', '\r', '\n', '\0'];

    public static IReadOnlyList<ValidationIssue> Validate(CatalogDocument doc)
    {
        var issues = new List<ValidationIssue>();
        if (doc.SchemaVersion != 1) issues.Add(new("catálogo", IssueSeverity.Error, $"Versión de esquema no admitida: {doc.SchemaVersion}"));

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in doc.Manifests)
        {
            if (!ids.Add(m.Id)) issues.Add(new(m.Id, IssueSeverity.Error, "Id duplicado"));
            issues.AddRange(ValidateManifest(m));
        }

        foreach (var m in doc.Manifests)
            foreach (var c in m.ConflictsWith.Where(c => !ids.Contains(c)))
                issues.Add(new(m.Id, IssueSeverity.Error, $"conflictsWith hace referencia a un id inexistente: {c}"));

        var byId = doc.Manifests.GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.First());
        var profileIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in doc.Profiles)
        {
            var pid = "perfil " + p.Id;
            if (!profileIds.Add(p.Id)) issues.Add(new(pid, IssueSeverity.Error, "Id de perfil duplicado"));
            if (string.IsNullOrWhiteSpace(p.Name) || string.IsNullOrWhiteSpace(p.Metric))
                issues.Add(new(pid, IssueSeverity.Error, "El perfil necesita nombre y métrica de evaluación"));
            foreach (var item in p.Items)
            {
                if (!byId.TryGetValue(item, out var m)) { issues.Add(new(pid, IssueSeverity.Error, $"Referencia a un manifiesto inexistente: {item}")); continue; }
                if (m.Recommendation == Recommendation.NoRecomendado)
                    issues.Add(new(pid, IssueSeverity.Error, $"Un perfil no puede incluir un ajuste no recomendado: {item}"));
            }
        }
        return issues;
    }

    public static IReadOnlyList<ValidationIssue> ValidateManifest(OptimizationManifest m)
    {
        var issues = new List<ValidationIssue>();
        void Err(string msg) => issues.Add(new(m.Id, IssueSeverity.Error, msg));
        void Warn(string msg) => issues.Add(new(m.Id, IssueSeverity.Advertencia, msg));

        if (string.IsNullOrWhiteSpace(m.Id) || !IdRx().IsMatch(m.Id)) Err($"Id con formato no válido: '{m.Id}'");
        if (string.IsNullOrWhiteSpace(m.Name)) Err("Falta el nombre");
        if (string.IsNullOrWhiteSpace(m.Description)) Err("Falta la descripción");
        if (string.IsNullOrWhiteSpace(m.Section)) Err("Falta la sección");
        if (string.IsNullOrWhiteSpace(m.Evidence.Summary)) Err("Falta el resumen de la evidencia");
        if (string.IsNullOrWhiteSpace(m.ExpectedImpact)) Err("Falta el impacto esperado");

        bool discarded = m.Recommendation == Recommendation.NoRecomendado;
        if (discarded && string.IsNullOrWhiteSpace(m.RecommendationReason)) Err("Un ajuste no recomendado debe explicar el motivo");
        if (!discarded)
        {
            if (string.IsNullOrWhiteSpace(m.RecommendedTest)) Err("Falta la prueba de rendimiento recomendada");
            if (string.IsNullOrWhiteSpace(m.ProposedState)) Err("Falta el estado propuesto");
            if (m.Application.Mode != ApplicationMode.NoAplica && m.Application.Steps.Count == 0) Err("Faltan los pasos de aplicación");
            if (m.Application.Mode != ApplicationMode.NoAplica && m.Reversion.Steps.Count == 0) Err("Falta el procedimiento de reversión");
        }
        if (m.RequiresAbTest && string.IsNullOrWhiteSpace(m.RecommendedTest)) Err("Requiere prueba A/B pero no define cuál");

        if (m.Application.Mode == ApplicationMode.Automatizable)
        {
            // La reversión la hace el motor restaurando el valor original guardado; aquí basta con exigir acciones.
            if (m.Application.AllActions().Count == 0) Err("Un ajuste automatizable necesita al menos una acción tipada");
            if (m.Reversion.Steps.Count == 0) Err("Falta el procedimiento de reversión manual de respaldo");
        }

        foreach (var c in m.Compatibility) ValidateCondition(c, "compatibilidad", Err);
        foreach (var c in m.Detection.AppliedWhen) ValidateCondition(c, "detección", Err);
        foreach (var f in m.Detection.Facts)
            if (!FactKeyRx().IsMatch(f)) Err($"Clave de hecho no válida en detección: '{f}'");
        if (!m.Detection.Manual && m.Detection.AppliedWhen.Count == 0 && !discarded)
            Warn("Sin condiciones de detección: el estado se mostrará como no verificable");
        if (m.Compatibility.Count == 0 && !discarded)
            Warn("Sin condiciones de compatibilidad: se mostrará como 'Sin verificar'");

        ValidateSpec(m, m.Application, "aplicación", Err);
        ValidateSpec(m, m.Reversion, "reversión", Err);
        return issues;
    }

    private static void ValidateCondition(Condition c, string where, Action<string> err)
    {
        if (!FactKeyRx().IsMatch(c.Fact)) err($"Clave de hecho no válida en {where}: '{c.Fact}'");
        if (!ConditionOps.All.Contains(c.Op)) { err($"Operador no permitido en {where}: '{c.Op}'"); return; }
        if (ConditionOps.WithList.Contains(c.Op))
        {
            if (c.Values is not { Count: > 0 }) err($"El operador '{c.Op}' necesita 'values' ({c.Fact})");
        }
        else if (!ConditionOps.WithoutValue.Contains(c.Op) && c.Value is null)
            err($"El operador '{c.Op}' necesita 'value' ({c.Fact})");
    }

    private static void ValidateSpec(OptimizationManifest m, ApplicationSpec spec, string where, Action<string> err)
    {
        if (spec.SettingsUri is { } uri && !SettingsUriRx().IsMatch(uri))
            err($"URI de configuración no permitida en {where}: '{uri}' (solo ms-settings: o windowsdefender:)");
        foreach (var a in spec.AllActions()) ValidateAction(m, a, where, err);
    }

    private static void ValidateAction(OptimizationManifest m, ActionSpec a, string where, Action<string> err)
    {
        if (!AllowedActionTypes.Contains(a.Type)) { err($"Tipo de acción no permitido en {where}: '{a.Type}'"); return; }
        foreach (var (k, v) in a.Parameters)
        {
            if (v is null || v.IndexOfAny(ForbiddenChars) >= 0 || v.Length > 260)
                err($"Parámetro '{k}' con caracteres o longitud no permitidos en {where}");
        }
        string P(string name) => a.Parameters.TryGetValue(name, out var v) ? v : "";

        switch (a.Type)
        {
            case "RegistryValue":
            {
                var key = P("key");
                if (!RegKeyRx().IsMatch(key)) { err($"Ruta de registro no válida en {where}"); break; }
                if (!RegNameRx().IsMatch(P("name"))) err($"Nombre de valor de registro no válido en {where}");
                if (!IsRegistryTargetAllowed(P("hive"), key, P("name"), out var needsAdmin))
                    err($"Destino de registro fuera de la lista permitida en {where}: {P("hive")}\\{key}\\{P("name")}");
                else if (needsAdmin && !m.RequiresAdmin) err($"{P("hive")}\\{key} requiere administrador: el manifiesto debe declararlo");
                if (SecurityTradeoffValues.Any(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && p.Name.Equals(P("name"), StringComparison.OrdinalIgnoreCase))
                    && !(m.RequiresAbTest && m.Risk >= RiskLevel.Medio && m.RequiresAdmin && m.RequiresReboot && !string.IsNullOrWhiteSpace(m.RiskNotes)))
                    err("Un ajuste que rebaja una protección debe ser experimental, de riesgo Medio o superior, con administrador, reinicio y advertencia (riskNotes)");
                var kind = P("kind");
                if (kind == "DWord") { if (!uint.TryParse(P("value"), out _)) err($"Valor DWORD no válido en {where}"); }
                else if (kind == "String") { if (P("value").Length > 128) err($"Valor de texto demasiado largo en {where}"); }
                else err($"Tipo de valor de registro no admitido en {where}: '{kind}'");
                break;
            }
            case "StartupToggle":
                if (!Regex.IsMatch(P("match"), @"^[A-Za-z0-9 ._\-]{2,64}$")) err($"Patrón de aplicación de inicio no válido en {where}");
                if (P("enabled") is not ("true" or "false")) err($"'enabled' debe ser true o false en {where}");
                break;
            case "IniValue":
                if (P("file") != "FortniteGameUserSettings") err($"Archivo ini no permitido en {where}: solo FortniteGameUserSettings");
                if (!Regex.IsMatch(P("section"), @"^[A-Za-z0-9/._\[\]]{1,80}$") || !Regex.IsMatch(P("key"), @"^[A-Za-z0-9_.]{1,64}$")) err($"Sección o clave ini no válida en {where}");
                if (!Regex.IsMatch(P("value"), @"^[A-Za-z0-9_.\-]{1,32}$")) err($"Valor ini no válido en {where}");
                break;
            case "ServiceStartMode":
                if (!AllowedServices.Contains(P("service"))) err($"Servicio no permitido en {where}: '{P("service")}'");
                if (P("mode") is not ("Automatic" or "Manual" or "Disabled")) err($"Tipo de inicio no válido en {where}");
                if (!m.RequiresAdmin) err("Cambiar servicios requiere administrador: debe declararse");
                break;
            case "ScheduledTask":
                if (!AllowedTasks.Contains(P("path"))) err($"Tarea programada no permitida en {where}: '{P("path")}'");
                if (P("enabled") is not ("true" or "false")) err($"'enabled' debe ser true o false en {where}");
                if (!m.RequiresAdmin) err("Cambiar tareas programadas del sistema requiere administrador: debe declararse");
                break;
            case "JsonSetting":
                if (!AllowedJsonSettings.TryGetValue((P("file"), P("key")), out var vals)) err($"Preferencia JSON no permitida en {where}: {P("file")} {P("key")}");
                else if (!vals.Contains(P("value"), StringComparer.Ordinal)) err($"Valor no permitido para {P("key")} en {where}");
                if (m.RequiresAdmin) err("Las preferencias de una app son del usuario: no deben pedir administrador");
                break;
            case "DisplayRefresh":
                if (P("hz") != "max" && !Regex.IsMatch(P("hz"), @"^\d{2,3}$")) err($"Frecuencia no válida en {where}");
                break;
            case "PowerSetting":
                if (!GuidRx().IsMatch(P("subgroup")) || !GuidRx().IsMatch(P("setting"))) err($"GUID de energía no válido en {where}");
                if (!uint.TryParse(P("acValue"), out _)) err($"Valor de energía no válido en {where}");
                break;
            case "WslConfig":
                if (!Regex.IsMatch(P("memory"), @"^\d{1,2}GB$")) err($"Límite de memoria de WSL no válido en {where}");
                break;
            case "PageFile":
                if (!Regex.IsMatch(P("drive"), @"^[D-Z]$")) err($"Unidad de archivo de paginación no válida en {where} (C: no se toca)");
                if (P("mode") is not ("SystemManaged" or "None")) err($"Modo de archivo de paginación no válido en {where}");
                if (!m.RequiresAdmin || !m.RequiresReboot) err("El archivo de paginación requiere administrador y reinicio: debe declararse");
                break;
            case "OptionalFeature":
                if (!AllowedOptionalFeatures.Contains(P("name"))) err($"Característica opcional no permitida en {where}");
                if (P("state") is not ("Enabled" or "Disabled")) err($"Estado de característica no válido en {where}");
                if (!m.RequiresAdmin) err("Las características opcionales requieren administrador: debe declararse");
                break;
        }
    }
}
