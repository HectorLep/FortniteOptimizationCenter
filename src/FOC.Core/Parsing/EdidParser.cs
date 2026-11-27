using System.Text;

namespace FOC.Core.Parsing;

public sealed record EdidInfo(
    string ManufacturerId,
    int ProductCode,
    int ManufactureYear,
    string? MonitorName,
    int? RangeMinVHz,
    int? RangeMaxVHz,
    int? MaxPixelClockMHz,
    int? PreferredWidth,
    int? PreferredHeight,
    double? PreferredRefreshHz,
    int ExtensionCount,
    bool HasHdmiVsdb,
    bool HasAmdVsdb,
    int? FreeSyncMinHz,
    int? FreeSyncMaxHz);

/// <summary>
/// Lee el EDID del monitor (bloque base + extensión CTA-861). No extrae el número de serie.
/// FreeSync: bloque específico de AMD (OUI 00-00-1A) en la extensión CTA; bytes 6 y 7 del bloque = rango mín./máx.
/// (comprobado con el EDID real de este equipo: 68 1A 00 00 01 01 30 64 → 48-100 Hz).
/// </summary>
public static class EdidParser
{
    private static readonly byte[] Header = [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00];

    public static EdidInfo? Parse(byte[]? e)
    {
        if (e is null || e.Length < 128 || !e.AsSpan(0, 8).SequenceEqual(Header)) return null;

        int mfg = (e[8] << 8) | e[9];
        string mfgId = new([(char)('A' - 1 + ((mfg >> 10) & 0x1F)), (char)('A' - 1 + ((mfg >> 5) & 0x1F)), (char)('A' - 1 + (mfg & 0x1F))]);
        int product = e[10] | (e[11] << 8);
        int year = e[17] + 1990;

        string? name = null;
        int? minV = null, maxV = null, maxClk = null;
        int? pw = null, ph = null; double? prr = null;

        for (int d = 54; d <= 108; d += 18)
        {
            if (e[d] == 0 && e[d + 1] == 0)
            {
                byte tag = e[d + 3];
                if (tag == 0xFC) name = DescriptorText(e, d + 5);
                else if (tag == 0xFD)
                {
                    // Desplazamientos de +255 Hz (EDID 1.4) indicados en el byte 4.
                    int flags = e[d + 4];
                    minV = e[d + 5] + ((flags & 0x01) != 0 ? 255 : 0);
                    maxV = e[d + 6] + ((flags & 0x02) != 0 ? 255 : 0);
                    maxClk = e[d + 9] * 10;
                }
            }
            else if (pw is null)
            {
                int clk10k = e[d] | (e[d + 1] << 8);
                int hActive = e[d + 2] | ((e[d + 4] & 0xF0) << 4);
                int hBlank = e[d + 3] | ((e[d + 4] & 0x0F) << 8);
                int vActive = e[d + 5] | ((e[d + 7] & 0xF0) << 4);
                int vBlank = e[d + 6] | ((e[d + 7] & 0x0F) << 8);
                if (clk10k > 0 && hActive > 0 && vActive > 0)
                {
                    pw = hActive; ph = vActive;
                    prr = Math.Round(clk10k * 10000.0 / ((hActive + hBlank) * (double)(vActive + vBlank)), 2);
                }
            }
        }

        int ext = e[126];
        bool hdmi = false, amd = false; int? fsMin = null, fsMax = null;
        for (int b = 1; b <= ext && (b + 1) * 128 <= e.Length; b++)
        {
            int o = b * 128;
            if (e[o] != 0x02) continue; // solo extensiones CTA-861
            int dtd = e[o + 2];
            int i = o + 4;
            while (i < o + dtd && i < o + 127)
            {
                int tag = e[i] >> 5, len = e[i] & 0x1F;
                if (i + len >= o + 128) break;
                if (tag == 3 && len >= 3)
                {
                    int oui = e[i + 1] | (e[i + 2] << 8) | (e[i + 3] << 16);
                    if (oui == 0x000C03) hdmi = true;
                    if (oui == 0x00001A)
                    {
                        amd = true;
                        if (len >= 7 && e[i + 6] > 0 && e[i + 7] > e[i + 6]) { fsMin = e[i + 6]; fsMax = e[i + 7]; }
                    }
                }
                i += len + 1;
            }
        }

        return new EdidInfo(mfgId, product, year, name, minV, maxV, maxClk, pw, ph, prr, ext, hdmi, amd, fsMin, fsMax);
    }

    private static string? DescriptorText(byte[] e, int start)
    {
        var sb = new StringBuilder();
        for (int i = start; i < start + 13 && i < e.Length; i++)
        {
            if (e[i] == 0x0A) break;
            if (e[i] >= 0x20 && e[i] < 0x7F) sb.Append((char)e[i]);
        }
        var s = sb.ToString().Trim();
        return s.Length == 0 ? null : s;
    }
}
