using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FOC.Core.Parsing;

namespace FOC.Windows.Probes;

/// <summary>
/// Fortnite, solo lectura: metadatos del Epic Games Launcher, claves permitidas de GameUserSettings.ini y las
/// líneas técnicas del último log (RHI). No toca los archivos del juego ni Easy Anti-Cheat, no abre el proceso del
/// juego y no lee la configuración del launcher (contiene datos de sesión).
/// </summary>
public sealed partial class FortniteProbe : IProbe
{
    public string Name => "Fortnite";
    public const string ProcessName = "FortniteClient-Win64-Shipping";

    public static string SavedDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FortniteGame", "Saved");
    public static string LogsDir => Path.Combine(SavedDir, "Logs");
    public static string SettingsFile => Path.Combine(SavedDir, "Config", "WindowsClient", "GameUserSettings.ini");

    /// <summary>Claves del ini que la app puede leer (lista cerrada) → clave de hecho.</summary>
    private static readonly (string Section, string Key, string Fact)[] AllowedKeys =
    [
        ("/Script/FortniteGame.FortGameUserSettings", "FrameRateLimit", "fortnite.frameRateLimit"),
        ("/Script/FortniteGame.FortGameUserSettings", "bUseVSync", "fortnite.vsync"),
        ("/Script/FortniteGame.FortGameUserSettings", "FullscreenMode", "fortnite.fullscreenMode"),
        ("/Script/FortniteGame.FortGameUserSettings", "ResolutionSizeX", "fortnite.resX"),
        ("/Script/FortniteGame.FortGameUserSettings", "ResolutionSizeY", "fortnite.resY"),
        ("/Script/FortniteGame.FortGameUserSettings", "bUseDynamicResolution", "fortnite.dynamicResolution"),
        ("/Script/FortniteGame.FortGameUserSettings", "bShowFPS", "fortnite.showFps"),
        ("ScalabilityGroups", "sg.ResolutionQuality", "fortnite.resolutionQuality"),
        ("ScalabilityGroups", "sg.ViewDistanceQuality", "fortnite.sg.view"),
        ("ScalabilityGroups", "sg.ShadowQuality", "fortnite.sg.shadow"),
        ("ScalabilityGroups", "sg.TextureQuality", "fortnite.sg.texture"),
        ("ScalabilityGroups", "sg.EffectsQuality", "fortnite.sg.effects"),
        ("ScalabilityGroups", "sg.PostProcessQuality", "fortnite.sg.post"),
        ("ScalabilityGroups", "sg.FoliageQuality", "fortnite.sg.foliage"),
        ("ScalabilityGroups", "sg.GlobalIlluminationQuality", "fortnite.sg.gi"),
        ("ScalabilityGroups", "sg.ReflectionQuality", "fortnite.sg.reflection"),
        ("D3DRHIPreferences", "PreferredRHI", "fortnite.rhi"),
        ("D3DRHIPreferences", "PreferredFeatureLevel", "fortnite.featureLevel"),
        ("D3DRHIPreference", "PreferredRHI", "fortnite.rhi"),
        ("D3DRHIPreference", "PreferredFeatureLevel", "fortnite.featureLevel"),
        // Latencia: LatencyTweak2 es el modo NVIDIA Reflex (0 desactivado, 1 activado, 2 activado + boost; deducido del ini).
        ("/Script/FortniteGame.FortGameUserSettings", "LatencyTweak2", "fortnite.reflexMode"),
        ("/Script/FortniteGame.FortGameUserSettings", "bLatencyFlash", "fortnite.reflexFlash"),
        ("/Script/FortniteGame.FortGameUserSettings", "LowInputLatencyModeIsEnabled", "fortnite.lowLatencyMode"),
        ("/Script/FortniteGame.FortGameUserSettings", "FrontendFrameRateLimit", "fortnite.menuFrameRateLimit"),
        ("PerformanceMode", "MeshQuality", "fortnite.meshQuality"),
    ];

    [GeneratedRegex(@"LogRHI: (?:Using Default RHI|Selected RHI|Loaded RHI): ?(\w+)")] private static partial Regex RhiRx();
    [GeneratedRegex(@"RHI \w+ with Feature Level (\w+) is supported")] private static partial Regex FeatureRx();

    public void Collect(ProbeContext ctx)
    {
        var f = ctx.Facts;
        var s = ctx.Inventory.Section("Fortnite", "");

        // Instalación: se busca en todas las fuentes del launcher y se exige que el ejecutable exista en disco, para
        // no depender de una letra de unidad antigua (un disco puede volver con otra letra).
        var found = LocateInstall(out var tried);
        foreach (var t in tried) s.Add("Búsqueda", t, "Epic Games Launcher");
        f.Set("fortnite.installed", found is not null, found?.Source ?? "ni LauncherInstalled.dat ni los manifiestos del launcher apuntan a un ejecutable existente");
        string? install = found?.Path;
        if (found is not null)
        {
            f.Set("fortnite.version", found.Version, found.Source);
            s.Add("Versión", found.Version, found.Source);
        }

        if (install is not null)
        {
            var src0 = found!.Source;
            f.Set("fortnite.installPath", install, src0);
            var drive = char.ToUpperInvariant(install[0]);
            f.Set("fortnite.installDrive", drive.ToString(), src0);
            if (f.Get($"disk.{drive}.media") is { } media) f.Set("fortnite.installMedia", media, $"disco de la unidad {drive}:");
            if (f.GetNumber($"disk.{drive}.freeGB") is { } free) f.Set("fortnite.diskFreeGB", free, $"espacio libre en la unidad {drive}:");
            s.Add("Ubicación", $"{install}" + (f.Get($"disk.{drive}.media") is { } m ? $" ({m}" + (f.Get($"disk.{drive}.model") is { } mo ? $", {mo})" : ")") : ""), src0);
            var eac = Directory.Exists(Path.Combine(install, "FortniteGame", "Binaries", "Win64", "EasyAntiCheat")) || Directory.Exists(Path.Combine(install, "EasyAntiCheat"));
            s.Add("Easy Anti-Cheat", eac ? "Presente (la aplicación no lo toca)" : "No localizado en la carpeta del juego", "carpeta de instalación");
        }

        // Ajustes gráficos: solo las claves permitidas.
        if (File.Exists(SettingsFile))
        {
            try
            {
                var ini = IniFile.Parse(ReadShared(SettingsFile, 2 << 20));
                const string src = "GameUserSettings.ini (lectura)";
                foreach (var (sec, key, fact) in AllowedKeys)
                {
                    var v = ini.Get(sec, key);
                    if (v is null) continue;
                    if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) f.Set(fact, d, src);
                    else f.Set(fact, v.Equals("True", StringComparison.OrdinalIgnoreCase) ? "true" : v.Equals("False", StringComparison.OrdinalIgnoreCase) ? "false" : v, src);
                }
                // Streaming de cosméticos: el nombre de la sección ha cambiado entre versiones; se busca solo esta clave.
                f.Set("fortnite.cosmeticStreaming", ini.Find("CosmeticStreamingEnabled"), src);
                f.Set("fortnite.settingsReadable", true, src);

                s.Add("Modo de renderizado (preferencia)", $"{f.Get("fortnite.rhi") ?? "?"} / {f.Get("fortnite.featureLevel") ?? "?"}", src);
                s.Add("Resolución", $"{f.Get("fortnite.resX")} × {f.Get("fortnite.resY")} · 3D {f.Get("fortnite.resolutionQuality")} %", src);
                s.Add("Límite de FPS / V-Sync", $"{f.Get("fortnite.frameRateLimit")} / {(f.GetBool("fortnite.vsync") == true ? "activado" : "desactivado")}", src);
                s.Add("NVIDIA Reflex (LatencyTweak2)", f.GetNumber("fortnite.reflexMode") switch { 0 => "Desactivado (0)", 1 => "Activado (1)", 2 => "Activado + Boost (2)", _ => null }, src);
                s.Add("Modo de ventana", f.GetNumber("fortnite.fullscreenMode") switch { 0 => "Pantalla completa", 1 => "Ventana sin bordes", 2 => "Ventana", _ => null }, src);
            }
            catch (IOException ex) { ctx.Issue(Name, "GameUserSettings.ini: " + ex.Message); }
        }
        else f.MarkUnavailable("fortnite.frameRateLimit", "no existe GameUserSettings.ini");

        // RHI realmente usado (no solo el preferido): primeras líneas del último log.
        var log = Path.Combine(LogsDir, "FortniteGame.log");
        if (File.Exists(log))
        {
            try
            {
                using var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs);
                string? line; int n = 0;
                while ((line = sr.ReadLine()) is not null && n++ < 6000)
                {
                    if (!line.Contains("LogRHI", StringComparison.Ordinal)) continue;
                    var m = RhiRx().Match(line); if (m.Success) f.Set("fortnite.log.rhi", m.Groups[1].Value, "log de Fortnite (última sesión)");
                    var m2 = FeatureRx().Match(line); if (m2.Success) f.Set("fortnite.log.featureLevel", m2.Groups[1].Value, "log de Fortnite (última sesión)");
                }
                s.Add("API usada en la última sesión", f.Get("fortnite.log.rhi") is { } r ? $"{r} · nivel {f.Get("fortnite.log.featureLevel")} ({File.GetLastWriteTime(log):dd-MM HH:mm})" : null, "log de Fortnite");
            }
            catch (IOException ex) { ctx.Issue(Name, "log: " + ex.Message, true); }
        }

        // Caché de descarga bajo demanda en C: (punto A5): tamaño acotado.
        var pdd = Path.Combine(SavedDir, "PersistentDownloadDir");
        if (Directory.Exists(pdd) && DirSizeGb(pdd, 200_000) is { } gb)
        {
            f.Set("fortnite.downloadCacheGB", Math.Round(gb, 2), "tamaño de PersistentDownloadDir");
            s.Add("Caché de descarga bajo demanda (C:)", $"{gb:0.0} GB", "PersistentDownloadDir");
        }
        s.Add("Configuración del launcher", "No se lee (contiene datos de sesión). Los argumentos de inicio se revisan a mano.", "—");
    }

    public sealed record InstallInfo(string Path, string? Version, string Source);

    public static string ExeIn(string install) => System.IO.Path.Combine(install, "FortniteGame", "Binaries", "Win64", ProcessName + ".exe");

    /// <summary>
    /// Localiza Fortnite: (1) LauncherInstalled.dat y (2) los manifiestos .item del launcher
    /// (%ProgramData%\Epic\EpicGamesLauncher\Data\Manifests). Solo se leen los campos de instalación. Una entrada
    /// cuenta únicamente si su ejecutable existe; así un disco que cambió de letra no deja una ruta muerta.
    /// </summary>
    public static InstallInfo? LocateInstall(out List<string> tried)
    {
        tried = [];
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var dat = System.IO.Path.Combine(common, @"Epic\UnrealEngineLauncher\LauncherInstalled.dat");
        if (File.Exists(dat))
        {
            try
            {
                using var doc = JsonDocument.Parse(ReadShared(dat, 1 << 20));
                bool any = false;
                foreach (var item in doc.RootElement.GetProperty("InstallationList").EnumerateArray())
                {
                    if (!item.TryGetProperty("AppName", out var app) || app.GetString() != "Fortnite") continue;
                    any = true;
                    var loc = item.TryGetProperty("InstallLocation", out var l) ? l.GetString() : null;
                    var ver = item.TryGetProperty("AppVersion", out var v) ? v.GetString() : null;
                    if (loc is not null && File.Exists(ExeIn(loc))) return new InstallInfo(loc, ver, "LauncherInstalled.dat");
                    tried.Add($"LauncherInstalled.dat apunta a {loc}, pero ahí no está el ejecutable");
                }
                if (!any) tried.Add("LauncherInstalled.dat no lista Fortnite");
            }
            catch (Exception ex) when (ex is JsonException or IOException or KeyNotFoundException or InvalidOperationException) { tried.Add("LauncherInstalled.dat ilegible: " + ex.Message); }
        }
        else tried.Add("No existe LauncherInstalled.dat");

        var manifests = System.IO.Path.Combine(common, @"Epic\EpicGamesLauncher\Data\Manifests");
        if (Directory.Exists(manifests))
        {
            foreach (var file in Directory.EnumerateFiles(manifests, "*.item").Take(200))
            {
                try
                {
                    using var doc = JsonDocument.Parse(ReadShared(file, 1 << 20));
                    var r = doc.RootElement;
                    string? Str(string n) => r.TryGetProperty(n, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                    if (Str("AppName") != "Fortnite" && Str("DisplayName") != "Fortnite") continue;
                    if (r.TryGetProperty("bIsIncompleteInstall", out var inc) && inc.ValueKind == JsonValueKind.True) { tried.Add("Manifiesto del launcher: instalación incompleta"); continue; }
                    var loc = Str("InstallLocation");
                    if (loc is not null && File.Exists(ExeIn(loc))) return new InstallInfo(loc, Str("AppVersionString"), "manifiesto del Epic Games Launcher (.item)");
                    tried.Add($"Manifiesto del launcher apunta a {loc}, pero ahí no está el ejecutable");
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
            }
        }
        return null;
    }

    internal static string ReadShared(string path, long max)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length > max) throw new IOException($"Archivo demasiado grande ({fs.Length / 1024} KB)");
        using var sr = new StreamReader(fs);
        return sr.ReadToEnd();
    }

    internal static double? DirSizeGb(string dir, int maxFiles)
    {
        try
        {
            long total = 0; int n = 0;
            foreach (var fi in new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                total += fi.Length;
                if (++n > maxFiles) break;
            }
            return total / 1073741824.0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
