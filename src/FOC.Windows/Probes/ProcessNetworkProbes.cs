using System.Diagnostics;
using System.Net.NetworkInformation;
using FOC.Core.Inventory;

namespace FOC.Windows.Probes;

/// <summary>
/// Procesos en ejecución: solo nombres y memoria de la instantánea del sistema. No abre identificadores de
/// ningún proceso (en particular, nunca del juego ni de Easy Anti-Cheat).
/// </summary>
public sealed class ProcessProbe : IProbe
{
    public string Name => "Procesos";

    private static readonly (string Fact, string[] Names)[] Watched =
    [
        ("fortnite", [FortniteProbe.ProcessName]), ("discord", ["Discord"]), ("ghub", ["lghub", "lghub_agent", "lghub_system_tray"]),
        ("lively", ["Lively"]), ("roblox", ["RobloxPlayerBeta"]), ("chrome", ["chrome"]), ("chatgpt", ["ChatGPT"]),
        ("ldplayer", ["dnplayer", "Ld9BoxHeadless"]), ("docker", ["Docker Desktop", "com.docker.backend"]), ("steam", ["steam", "steamwebhelper"]),
        ("battlenet", ["Battle.net"]), ("teams", ["ms-teams", "Teams"]), ("epic", ["EpicGamesLauncher"]),
        ("afterburner", ["MSIAfterburner"]), ("rtss", ["RTSS"]), ("radeon", ["RadeonSoftware"]), ("presentmon", ["PresentMon", "PresentMon-x64"]),
        ("vmmem", ["vmmem", "vmmemWSL"]),
    ];

    public void Collect(ProbeContext ctx)
    {
        var procs = Process.GetProcesses();
        try
        {
            var groups = procs.GroupBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase)
                .Select(g => new ProcessInfo(g.Key, g.Count(), g.Sum(p => SafeWs(p)) / 1048576.0)).ToList();
            var f = ctx.Facts;
            const string src = "lista de procesos (solo nombres)";
            foreach (var (fact, names) in Watched)
                f.Set($"proc.{fact}.running", groups.Any(g => names.Any(n => g.Name.Equals(n, StringComparison.OrdinalIgnoreCase))), src);
            f.Set("fortnite.running", f.GetBool("proc.fortnite.running") == true, src);
            f.Set("proc.count", procs.Length, src);
            ctx.Snapshot.TopProcesses.AddRange(groups.Where(g => g.Name is not ("Idle" or "System" or "Memory Compression" or "Registry"))
                .OrderByDescending(g => g.WorkingSetMB).Take(15));
        }
        finally { foreach (var p in procs) p.Dispose(); }
    }

    private static long SafeWs(Process p) { try { return p.WorkingSet64; } catch { return 0; } }
}

public sealed class NetworkProbe : IProbe
{
    public string Name => "Red";
    private static readonly string[] VirtualMarkers = ["Virtual", "Hyper-V", "VMware", "VirtualBox", "Loopback", "TAP-", "WireGuard", "Wintun", "WSL", "Bluetooth", "Npcap", "ZeroTier", "Tailscale",
        "Filter", "Miniport", "Scheduler", "Kernel Debug", "Wi-Fi Direct"];

    public void Collect(ProbeContext ctx)
    {
        var f = ctx.Facts;
        var s = ctx.Inventory.Section("Red", "");
        NetworkInterface[] all;
        try { all = NetworkInterface.GetAllNetworkInterfaces(); }
        catch (NetworkInformationException ex) { ctx.Issue(Name, ex.Message); return; }

        bool IsPhysical(NetworkInterface n) => !VirtualMarkers.Any(m => n.Description.Contains(m, StringComparison.OrdinalIgnoreCase) || n.Name.Contains(m, StringComparison.OrdinalIgnoreCase));
        var physical = all.Where(n => n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet && IsPhysical(n)).ToList();

        NetworkInterface? active = null;
        foreach (var n in physical.Where(n => n.OperationalStatus == OperationalStatus.Up))
        {
            try { if (n.GetIPProperties().GatewayAddresses.Count > 0) { active = n; break; } } catch (NetworkInformationException) { }
        }
        const string src = "NetworkInterface (sin direcciones ni MAC)";
        string Kind(NetworkInterface n) => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Ethernet";
        if (active is not null)
        {
            f.Set("net.active.type", Kind(active), src);
            f.Set("net.active.speedMbps", active.Speed / 1_000_000, src);
            f.Set("net.active.usb", active.Description.Contains("USB", StringComparison.OrdinalIgnoreCase), src + ": descripción del adaptador");
        }
        else f.MarkUnavailable("net.active.type", "sin conexión con puerta de enlace");
        var eth = physical.Where(n => Kind(n) == "Ethernet").ToList();
        f.Set("net.ethernet.present", eth.Count > 0, src);
        f.Set("net.ethernet.connected", eth.Any(n => n.OperationalStatus == OperationalStatus.Up), src);

        foreach (var n in physical)
            s.Add(n.Name, $"{Kind(n)} · {n.Description} · {(n.OperationalStatus == OperationalStatus.Up ? $"conectado a {n.Speed / 1_000_000} Mb/s" : "desconectado")}" + (ReferenceEquals(n, active) ? " · conexión activa" : ""), src);
    }
}
