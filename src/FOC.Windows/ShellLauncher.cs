using System.Diagnostics;
using System.Text.RegularExpressions;
using FOC.Core.Infrastructure;

namespace FOC.Windows;

/// <summary>
/// Único punto de la aplicación que inicia otro programa, y solo para tres cosas validadas:
/// 1) abrir una página oficial de Configuración de Windows (ms-settings: / windowsdefender:),
/// 2) mostrar en el Explorador una carpeta de una lista permitida (datos de la app, auditoría, respaldos),
/// 3) abrir en el navegador una página oficial de una lista cerrada de dominios.
/// Nunca ejecuta comandos, scripts ni texto del catálogo como programa.
/// </summary>
public static partial class ShellLauncher
{
    [GeneratedRegex(@"^(ms-settings:[a-z0-9\-]+|windowsdefender://[a-z]+/?)$")] private static partial Regex SettingsRx();

    private static readonly string[] OfficialHosts = ["www.amd.com", "learn.microsoft.com", "support.microsoft.com", "www.epicgames.com", "github.com"];

    public static bool OpenSettings(string? uri)
    {
        if (uri is null || !SettingsRx().IsMatch(uri)) { FileLog.Warn($"URI de configuración rechazada: {uri}"); return false; }
        return Start(new ProcessStartInfo(uri) { UseShellExecute = true });
    }

    public static bool ShowInExplorer(string path, AppPaths paths)
    {
        if (!paths.IsAllowedToOpen(path)) { FileLog.Warn($"Ruta fuera de la lista permitida: {path}"); return false; }
        var full = Path.GetFullPath(path);
        if (File.Exists(full))
        {
            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            psi.ArgumentList.Add("/select," + full);
            return Start(psi);
        }
        if (Directory.Exists(full))
        {
            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            psi.ArgumentList.Add(full);
            return Start(psi);
        }
        return false;
    }

    public static bool OpenOfficialPage(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !OfficialHosts.Contains(u.Host, StringComparer.OrdinalIgnoreCase)
            || (u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && !u.AbsolutePath.StartsWith("/GameTechDev/PresentMon", StringComparison.Ordinal)))
        {
            FileLog.Warn($"URL rechazada: {url}");
            return false;
        }
        return Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.\-]{1,100}_[a-z0-9]{13}$")] private static partial Regex FamilyRx();

    /// <summary>4) Abre la página de un paquete en Microsoft Store (para reinstalar una app quitada). Solo nombres de familia válidos.</summary>
    public static bool OpenStoreProduct(string familyName)
    {
        if (!FamilyRx().IsMatch(familyName)) { FileLog.Warn($"Nombre de paquete rechazado: {familyName}"); return false; }
        return Start(new ProcessStartInfo("ms-windows-store://pdp/?PackageFamilyName=" + familyName) { UseShellExecute = true });
    }

    /// <summary>5) Abre Epic Games Launcher desde su ruta de instalación (nunca inicia Fortnite).</summary>
    public static bool OpenEpicLauncher()
    {
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var candidates = new[]
        {
            Path.Combine(pf86, @"Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe"),
            Path.Combine(pf, @"Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe"),
            Path.Combine(pf86, @"Epic Games\Launcher\Portal\Binaries\Win32\EpicGamesLauncher.exe"),
        };
        var exe = candidates.FirstOrDefault(File.Exists);
        return exe is not null && Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! });
    }

    private static bool Start(ProcessStartInfo psi)
    {
        try { using var _ = Process.Start(psi); FileLog.Info($"Abierto: {psi.FileName} {string.Join(' ', psi.ArgumentList)}"); return true; }
        catch (Exception ex) { FileLog.Warn("No se pudo abrir", ex); return false; }
    }
}
