using FOC.Windows.Native;
using Microsoft.Win32;
using static Microsoft.Win32.RegistryHive;

namespace FOC.Windows.Probes;

public sealed class SecurityProbe : IProbe
{
    public string Name => "Seguridad";

    public void Collect(ProbeContext ctx)
    {
        var f = ctx.Facts;
        var s = ctx.Inventory.Section("Seguridad", "");

        // Firewall: registro de la directiva local (con prioridad para las directivas de grupo).
        const string fw = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy";
        foreach (var (key, profile, polName) in new[] { ("domain", "DomainProfile", "DomainProfile"), ("private", "StandardProfile", "PrivateProfile"), ("public", "PublicProfile", "PublicProfile") })
        {
            var gp = Reg.GetNumber(LocalMachine, $@"SOFTWARE\Policies\Microsoft\WindowsFirewall\{polName}", "EnableFirewall");
            var local = Reg.GetNumber(LocalMachine, $@"{fw}\{profile}", "EnableFirewall");
            var v = gp ?? local;
            if (v is { } on) f.Set($"sec.firewall.{key}", on != 0, gp is not null ? "directiva de grupo del firewall" : @"registro ...\FirewallPolicy\" + profile);
        }
        if (f.Get("sec.firewall.private") is null)
        {
            try
            {
                foreach (var p in Wmi.Query(@"root\StandardCimv2", "SELECT Name, Enabled FROM MSFT_NetFirewallProfile", "Name", "Enabled"))
                {
                    var n = (Wmi.AsString(p["Name"]) ?? "").ToLowerInvariant();
                    if (Wmi.AsLong(p["Enabled"]) is { } e && n is "domain" or "private" or "public") f.Set($"sec.firewall.{n}", e == 1, "WMI MSFT_NetFirewallProfile");
                }
            }
            catch (Exception ex) { ctx.Issue(Name, "Firewall: " + ex.Message); }
        }
        s.Add("Firewall", $"Dominio {Fmt.YesNo(f.GetBool("sec.firewall.domain"))} · Privado {Fmt.YesNo(f.GetBool("sec.firewall.private"))} · Público {Fmt.YesNo(f.GetBool("sec.firewall.public"))}", "registro / WMI");

        // Microsoft Defender (lectura de estado; sin administrador las exclusiones no son visibles).
        try
        {
            var st = Wmi.Query(@"root\Microsoft\Windows\Defender", "SELECT AMServiceEnabled, RealTimeProtectionEnabled, IsTamperProtected, AMProductVersion, AntivirusSignatureLastUpdated FROM MSFT_MpComputerStatus",
                "AMServiceEnabled", "RealTimeProtectionEnabled", "IsTamperProtected", "AMProductVersion", "AntivirusSignatureLastUpdated").FirstOrDefault();
            if (st is not null)
            {
                const string src = "WMI MSFT_MpComputerStatus";
                if (Wmi.AsBool(st["RealTimeProtectionEnabled"]) is { } rt) f.Set("sec.defender.realtime", rt, src);
                if (Wmi.AsBool(st["IsTamperProtected"]) is { } tp) f.Set("sec.defender.tamper", tp, src);
                if (Wmi.AsBool(st["AMServiceEnabled"]) is { } am) f.Set("sec.defender.service", am, src);
                s.Add("Defender", $"Tiempo real {Fmt.YesNo(f.GetBool("sec.defender.realtime"))} · Protección contra alteraciones {Fmt.YesNo(f.GetBool("sec.defender.tamper"))} · motor {Wmi.AsString(st["AMProductVersion"])}", src);
            }
            var pref = Wmi.Query(@"root\Microsoft\Windows\Defender", "SELECT MAPSReporting, SubmitSamplesConsent, PUAProtection FROM MSFT_MpPreference",
                "MAPSReporting", "SubmitSamplesConsent", "PUAProtection").FirstOrDefault();
            if (pref is not null)
            {
                const string src = "WMI MSFT_MpPreference";
                if (Wmi.AsLong(pref["MAPSReporting"]) is { } maps) f.Set("sec.defender.maps", maps, src);
                if (Wmi.AsLong(pref["SubmitSamplesConsent"]) is { } ssc) f.Set("sec.defender.samples", ssc, src);
                if (Wmi.AsLong(pref["PUAProtection"]) is { } pua) f.Set("sec.defender.pua", pua, src);
                s.Add("Defender: nube / muestras / PUA", $"{f.Get("sec.defender.maps")} / {f.Get("sec.defender.samples")} / {f.Get("sec.defender.pua")}", src);
            }
        }
        catch (Exception ex) { ctx.Issue(Name, "Defender: " + ex.Message); }
        f.MarkUnavailable("sec.defender.exclusions", "requiere administrador");

        // Arranque seguro y seguridad basada en virtualización.
        if (Reg.GetNumber(LocalMachine, @"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled") is { } sb)
            f.Set("sec.secureBoot", sb != 0, @"registro ...\SecureBoot\State");
        s.Add("Arranque seguro", Fmt.YesNo(f.GetBool("sec.secureBoot")), "registro");
        try
        {
            var dg = Wmi.Query(@"root\Microsoft\Windows\DeviceGuard", "SELECT VirtualizationBasedSecurityStatus, SecurityServicesRunning FROM Win32_DeviceGuard",
                "VirtualizationBasedSecurityStatus", "SecurityServicesRunning").FirstOrDefault();
            if (dg is not null)
            {
                const string src = "WMI Win32_DeviceGuard";
                var vbs = Wmi.AsLong(dg["VirtualizationBasedSecurityStatus"]);
                if (vbs is { } v) f.Set("sec.vbs.running", v == 2, src + " (2 = en ejecución)");
                bool hvci = dg["SecurityServicesRunning"] is Array arr && arr.Cast<object>().Any(x => Wmi.AsLong(x) == 2);
                f.Set("sec.hvci.running", hvci, src);
                s.Add("VBS / Integridad de memoria (HVCI)", $"{(vbs == 2 ? "VBS en ejecución" : vbs == 1 ? "VBS activada, no en ejecución" : "VBS desactivada")} · HVCI {Fmt.YesNo(hvci)}", src);
            }
        }
        catch (Exception ex) { ctx.Issue(Name, "DeviceGuard: " + ex.Message, true); }

        // Java 8 antiguo (S7): programas instalados (solo nombre y versión).
        const string un64 = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", un32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
        var java = new[] { un64, un32 }.SelectMany(u => Reg.SubKeys(LocalMachine, u).Select(k => Reg.GetString(LocalMachine, $@"{u}\{k}", "DisplayName")))
            .Where(n => n is not null && n.StartsWith("Java 8 Update", StringComparison.OrdinalIgnoreCase)).ToList();
        f.Set("sec.java8.installed", java.Count > 0, "programas instalados (Uninstall)");
        f.Set("sec.java8u51", java.Any(n => n!.Contains("Update 51", StringComparison.OrdinalIgnoreCase)), "programas instalados (Uninstall)");
        if (java.Count > 0) s.Add("Java 8", string.Join(", ", java), "programas instalados");
    }
}
