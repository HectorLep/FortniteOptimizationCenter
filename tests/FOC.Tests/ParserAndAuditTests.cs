using System.Text;
using FOC.Core.Audit;
using FOC.Core.Parsing;

namespace FOC.Tests;

[TestClass]
public sealed class ParserTests
{
    [TestMethod]
    public void Csv_HandlesQuotesEscapesAndBlankLines()
    {
        var rows = Csv.ReadRows(new StringReader("a,\"b,c\",\"d\"\"e\"\r\n\r\n1,,3")).ToList();
        Assert.AreEqual(2, rows.Count);
        CollectionAssert.AreEqual(new[] { "a", "b,c", "d\"e" }, rows[0]);
        CollectionAssert.AreEqual(new[] { "1", "", "3" }, rows[1]);
        Assert.AreEqual(1519.5, Csv.ParseNumber("1519,5"));
        Assert.AreEqual(3.25, Csv.ParseNumber("3.25"));
        Assert.IsNull(Csv.ParseNumber("NA"));
        Assert.IsNull(Csv.ParseNumber(""));
    }

    [TestMethod]
    public void Ini_ReadsSectionsAndUnrealPrefixes()
    {
        const string text = "[/Script/FortniteGame.FortGameUserSettings]\nFrameRateLimit=200.000000\nbUseVSync=False\n\n[ScalabilityGroups]\nsg.ShadowQuality=0\n+sg.ShadowQuality=1\n; comentario\n[D3DRHIPreferences]\nPreferredRHI=dx12\n";
        var ini = IniFile.Parse(text);
        Assert.AreEqual("200.000000", ini.Get("/Script/FortniteGame.FortGameUserSettings", "FrameRateLimit"));
        Assert.AreEqual("1", ini.Get("ScalabilityGroups", "sg.ShadowQuality"), "Gana la última aparición");
        Assert.AreEqual("dx12", ini.Find("PreferredRHI"));
        Assert.IsNull(ini.Get("ScalabilityGroups", "PreferredRHI"));
    }

    /// <summary>EDID sintético con los mismos bloques que el monitor real (rango 48-100 Hz y bloque AMD 68 1A 00 00 01 01 30 64).</summary>
    internal static byte[] SampleEdid()
    {
        var e = new byte[256];
        new byte[] { 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00 }.CopyTo(e, 0);
        int mfg = ((('S' - 'A' + 1) & 0x1F) << 10) | ((('A' - 'A' + 1) & 0x1F) << 5) | (('C' - 'A' + 1) & 0x1F);
        e[8] = (byte)(mfg >> 8); e[9] = (byte)mfg; e[10] = 0x53; e[11] = 0x22; e[17] = 35;
        new byte[] { 0x02, 0x3A, 0x80, 0x18, 0x71, 0x38, 0x2D, 0x40, 0x58, 0x2C, 0x25, 0x00, 0xE0, 0x04, 0x11, 0x00, 0x00, 0x1E }.CopyTo(e, 54);
        var name = new byte[] { 0, 0, 0, 0xFC, 0 }.Concat(Encoding.ASCII.GetBytes("LED MONITOR\n ")).ToArray();
        name.CopyTo(e, 72);
        new byte[] { 0, 0, 0, 0xFD, 0x00, 0x30, 0x64, 0x1E, 0x87, 0x1A, 0x00, 0x0A, 0x20, 0x20, 0x20, 0x20, 0x20, 0x20 }.CopyTo(e, 108);
        e[126] = 1;
        int o = 128;
        e[o] = 0x02; e[o + 1] = 3;
        var blocks = new byte[] { 0x67, 0x03, 0x0C, 0x00, 0x10, 0x00, 0x18, 0x34, 0x68, 0x1A, 0x00, 0x00, 0x01, 0x01, 0x30, 0x64, 0xE6 };
        blocks.CopyTo(e, o + 4);
        e[o + 2] = (byte)(4 + blocks.Length);
        return e;
    }

    [TestMethod]
    public void Edid_ReadsRangeNameAndFreeSync()
    {
        var info = EdidParser.Parse(SampleEdid());
        Assert.IsNotNull(info);
        Assert.AreEqual("SAC", info.ManufacturerId);
        Assert.AreEqual("LED MONITOR", info.MonitorName);
        Assert.AreEqual(48, info.RangeMinVHz);
        Assert.AreEqual(100, info.RangeMaxVHz);
        Assert.AreEqual(1920, info.PreferredWidth);
        Assert.AreEqual(1080, info.PreferredHeight);
        Assert.IsTrue(info.HasHdmiVsdb);
        Assert.IsTrue(info.HasAmdVsdb);
        Assert.AreEqual(48, info.FreeSyncMinHz);
        Assert.AreEqual(100, info.FreeSyncMaxHz);
    }

    [TestMethod]
    public void Edid_RejectsGarbage()
    {
        Assert.IsNull(EdidParser.Parse(new byte[128]));
        Assert.IsNull(EdidParser.Parse(null));
    }

    [TestMethod]
    public void Smbios_ReadsBoardAndMemory_WithoutSerials()
    {
        static byte[] Struct(byte type, byte[] formatted, params string[] strings)
        {
            var body = new List<byte> { type, (byte)(formatted.Length + 4), 0x00, 0x00 };
            body.AddRange(formatted);
            if (strings.Length == 0) body.AddRange(new byte[] { 0, 0 });
            else { foreach (var s in strings) { body.AddRange(Encoding.ASCII.GetBytes(s)); body.Add(0); } body.Add(0); }
            return body.ToArray();
        }
        var bios = new byte[14]; bios[0] = 1; bios[1] = 2; bios[4] = 3;                 // vendor, version, date
        var board = new byte[11]; board[0] = 1; board[1] = 2; board[2] = 3; board[3] = 4; // mfg, product, version, serial
        byte[] Mem(byte locator)
        {
            var m = new byte[0x24];
            m[0x0C - 4] = 0x00; m[0x0D - 4] = 0x20;               // 8192 MB
            m[0x10 - 4] = locator; m[0x12 - 4] = 0x1A;             // DDR4
            m[0x15 - 4] = 0x6B; m[0x16 - 4] = 0x0A;               // 2667 MT/s
            m[0x17 - 4] = 2; m[0x18 - 4] = 3; m[0x1A - 4] = 4;    // fabricante, serie, referencia
            m[0x20 - 4] = 0x6B; m[0x21 - 4] = 0x0A;
            return m;
        }
        var table = new List<byte>();
        table.AddRange(Struct(0, bios, "American Megatrends", "1.30", "06/04/2020"));
        table.AddRange(Struct(2, board, "MSI", "B365M PRO-VDH(MS-7C39)", "1.0", "SERIE-SECRETA"));
        table.AddRange(Struct(17, Mem(1), "ChannelA-DIMM1", "Kingston", "SERIE1", "KHX2666C16/8G"));
        table.AddRange(Struct(17, Mem(1), "ChannelB-DIMM1", "Kingston", "SERIE2", "KHX2666C16/8G"));
        table.AddRange(Struct(127, []));
        var raw = new byte[8 + table.Count];
        raw[1] = 2; raw[2] = 8;
        BitConverter.GetBytes(table.Count).CopyTo(raw, 4);
        table.CopyTo(raw, 8);

        var info = SmbiosParser.Parse(raw);
        Assert.IsNotNull(info);
        Assert.AreEqual("1.30", info.BiosVersion);
        Assert.AreEqual("B365M PRO-VDH(MS-7C39)", info.BoardProduct);
        Assert.AreEqual(2, info.Memory.Count);
        Assert.AreEqual(8192, info.Memory[0].SizeMB);
        Assert.AreEqual("DDR4", info.Memory[0].Type);
        Assert.AreEqual(2667, info.Memory[0].SpeedMTs);
        Assert.AreEqual(2667, info.Memory[0].ConfiguredSpeedMTs);
        Assert.AreEqual("KHX2666C16/8G", info.Memory[1].PartNumber);
        Assert.IsFalse(info.ToString().Contains("SERIE"), "No se deben extraer números de serie");
    }
}

[TestClass]
public sealed class AuditLogTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), "foc-pruebas", Guid.NewGuid().ToString("N"), "auditoria.jsonl");

    [TestMethod]
    public void Chain_VerifiesAndContinuesAcrossInstances()
    {
        var path = TempFile();
        var log = new AuditLog(path);
        log.Append("inicio", "uno", new Dictionary<string, string> { ["b"] = "2", ["a"] = "1" });
        log.Append("simulacion", "dos");
        var again = new AuditLog(path);
        var e3 = again.Append("evaluacion", "tres");
        Assert.AreEqual(3, e3.Seq);
        var v = again.Verify();
        Assert.IsTrue(v.Ok, v.Message);
        Assert.AreEqual(3, v.Count);
    }

    [TestMethod]
    public void Chain_DetectsEditedEntry()
    {
        var path = TempFile();
        var log = new AuditLog(path);
        log.Append("inicio", "original");
        log.Append("simulacion", "segunda");
        var lines = File.ReadAllLines(path);
        lines[0] = lines[0].Replace("original", "alterado");
        File.WriteAllLines(path, lines);
        var v = log.Verify();
        Assert.IsFalse(v.Ok);
        Assert.AreEqual(1L, v.BrokenAtSeq);
    }

    [TestMethod]
    public void Chain_DetectsDeletedEntry()
    {
        var path = TempFile();
        var log = new AuditLog(path);
        for (int i = 0; i < 3; i++) log.Append("x", "e" + i);
        var lines = File.ReadAllLines(path).ToList();
        lines.RemoveAt(1);
        File.WriteAllLines(path, lines);
        Assert.IsFalse(log.Verify().Ok);
    }

    [TestMethod]
    public void LongValues_AreClipped()
    {
        var log = new AuditLog(TempFile());
        var e = log.Append("x", new string('a', 5000), new Dictionary<string, string> { ["k"] = new string('b', 5000) });
        Assert.IsTrue(e.Summary.Length <= 500);
        Assert.IsTrue(e.Data["k"].Length <= 2000);
        Assert.IsTrue(log.Verify().Ok);
    }
}
