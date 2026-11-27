using FOC.Core.Benchmarks;

namespace FOC.Tests;

[TestClass]
public sealed class FrameStatsTests
{
    [TestMethod]
    public void ConstantFrametime_GivesExactFps_AndOmits01LowBelow30000Frames()
    {
        var r = FrameStats.Compute(Enumerable.Repeat(10.0, 15_000).ToList());
        Assert.AreEqual(100.0, r.AvgFps, 1e-9);
        Assert.AreEqual(100.0, r.Low1Fps, 1e-9);
        Assert.IsNull(r.Low01Fps);
        Assert.IsTrue(r.Notes.Any(n => n.Contains("0,1 %")));
        Assert.AreEqual(150, r.DurationSec, 1e-9);
        Assert.IsTrue(r.ValidDuration);
    }

    [TestMethod]
    public void Reports01Low_OnlyWithEnoughFrames()
    {
        var r = FrameStats.Compute(Enumerable.Repeat(10.0, 30_000).ToList());
        Assert.IsNotNull(r.Low01Fps);
    }

    [TestMethod]
    public void OnePercentLow_UsesP99_AndCountsSpikes()
    {
        // 990 fotogramas de 10 ms y 10 de 60 ms: P99 cae en la frontera y los picos > 50 ms son 10.
        var ft = Enumerable.Repeat(10.0, 990).Concat(Enumerable.Repeat(60.0, 10)).ToList();
        var r = FrameStats.Compute(ft);
        Assert.AreEqual(10, r.Over50Ms);
        Assert.AreEqual(0, r.Over100Ms);
        Assert.IsTrue(r.P99Ms > 10 && r.P99Ms <= 60);
        Assert.AreEqual(1000.0 / r.P99Ms, r.Low1Fps, 1e-9);
        Assert.AreEqual(1.0, r.PctOver2xMedian, 1e-9);
        Assert.IsFalse(r.ValidDuration);
    }

    [TestMethod]
    public void Percentile_InterpolatesLinearly()
    {
        double[] s = [1, 2, 3, 4, 5];
        Assert.AreEqual(3, FrameStats.Percentile(s, 50), 1e-9);
        Assert.AreEqual(4.96, FrameStats.Percentile(s, 99), 1e-9);
        Assert.AreEqual(1, FrameStats.Percentile(s, 0), 1e-9);
    }

    [TestMethod]
    public void InvalidValues_AreDropped_WithNote()
    {
        var r = FrameStats.Compute([10, double.NaN, -1, 0, 10, 10]);
        Assert.AreEqual(3, r.Frames);
        Assert.IsTrue(r.Notes.Any(n => n.Contains("descartaron 3")));
    }

    [TestMethod]
    public void Envelope_KeepsSpikes()
    {
        var v = Enumerable.Repeat(10.0, 1000).ToList();
        v[500] = 250;
        var env = FrameStats.Envelope(v, 50);
        Assert.AreEqual(50, env.Length);
        Assert.AreEqual(250, env.Max(e => e.Max));
    }
}

[TestClass]
public sealed class PresentMonTests
{
    [TestMethod]
    public void ParsesV1Columns()
    {
        const string csv = "Application,ProcessID,SwapChainAddress,Runtime,SyncInterval,PresentFlags,Dropped,TimeInSeconds,MsBetweenPresents,MsBetweenDisplayChange,MsInPresentAPI,MsUntilRenderComplete,MsUntilDisplayed\n" +
                           "FortniteClient-Win64-Shipping.exe,1,0x1,DXGI,0,0,0,0.0,10.5,10.5,0.1,5,12\n" +
                           "FortniteClient-Win64-Shipping.exe,1,0x1,DXGI,0,0,0,0.01,9.5,9.5,0.1,5,11\n";
        var c = PresentMonCsv.Parse(new StringReader(csv));
        Assert.AreEqual(2, c.FrameTimesMs.Count);
        Assert.AreEqual("MsBetweenPresents", c.FrameTimeColumn);
        Assert.IsNull(c.GpuBusyMs);
        Assert.IsTrue(c.Notes.Any(n => n.Contains("GPUBusy")));
    }

    [TestMethod]
    public void ParsesV2Columns_GpuBusy_AndPrefersFortnite()
    {
        const string csv = "Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,CPUStartTime,FrameTime,CPUBusy,CPUWait,GPULatency,GPUTime,GPUBusy,GPUWait,DisplayLatency,DisplayedTime\n" +
                           "dwm.exe,2,0x2,DXGI,1,0,0,Composed,0,16.6,1,1,1,1,1,1,20,16.6\n" +
                           "dwm.exe,2,0x2,DXGI,1,0,0,Composed,0,16.6,1,1,1,1,1,1,20,16.6\n" +
                           "dwm.exe,2,0x2,DXGI,1,0,0,Composed,0,16.6,1,1,1,1,1,1,20,16.6\n" +
                           "FortniteClient-Win64-Shipping.exe,1,0x1,DXGI,0,0,1,Hardware: Independent Flip,0,10,4,6,2,9,9,1,15,10\n" +
                           "FortniteClient-Win64-Shipping.exe,1,0x1,DXGI,0,0,1,Hardware: Independent Flip,0.01,10,4,6,2,9,9,1,15,10\n" +
                           "FortniteClient-Win64-Shipping.exe,1,0x1,DXGI,0,0,1,Hardware: Independent Flip,0.02,NA,4,6,2,9,9,1,15,10\n";
        var c = PresentMonCsv.Parse(new StringReader(csv));
        Assert.AreEqual("FortniteClient-Win64-Shipping.exe", c.Application);
        Assert.AreEqual(2, c.FrameTimesMs.Count);
        Assert.AreEqual(1, c.SkippedRows);
        Assert.IsNotNull(c.GpuBusyRatio);
        Assert.AreEqual(0.9, c.GpuBusyRatio!.Value, 1e-9);
        Assert.IsTrue(c.Notes.Any(n => n.Contains("latencia de entrada")));
    }

    [TestMethod]
    public void RejectsFilesWithoutFrametime()
    {
        Assert.ThrowsExactly<InvalidDataException>(() => PresentMonCsv.Parse(new StringReader("a,b,c\n1,2,3\n")));
    }
}

[TestClass]
public sealed class MonitorCsvTests
{
    private const string Header = "HoraLocal,GPU_TempC,GPU_FanRPM,GPU_Potencia,GPU_3D_Pct,GPU_VRAM_MB,CPU_Pct,CPU_NucleoMax_Pct,CPU_MHz,CPU_LimitePct,CPU_FlagsLimite,CPU_DPC_Pct,CPU_Int_Pct,Mem_DisponibleMB,Commit_GB,Commit_Pct,Mem_PagEntrada_s,Disco_Lat_ms,Disco_Inactivo_Pct,ACPI_TempC,Fortnite_CPU_Pct,Fortnite_RAM_MB";

    [TestMethod]
    public void ParsesRealFormat_KeepsZeros_AndBlanksAsMissing()
    {
        var csv = Header + "\n" +
                  "2026-11-09 00:30:05,56,0,32,0,718,33.7,66.9,3950,100,0,1.32,0,9270,9.9,31.1,404,0.28,82,29.9,,\n" +
                  "2026-11-09 00:30:07,64,0,95,90,1800,80,95,3900,100,0,0.5,0.1,6000,12,40,0,0.3,60,30,60,3500\n";
        var s = MonitorCsv.Parse(new StringReader(csv), "prueba");
        Assert.AreEqual(2, s.Times.Count);
        Assert.AreEqual(TimeSpan.FromSeconds(2), s.Duration);
        Assert.AreEqual(0.0, s.Columns["GPU_FanRPM"][0]);
        Assert.IsNull(s.Columns["Fortnite_CPU_Pct"][0]);
        Assert.AreEqual(1, s.FortniteSamples);
        var temp = s.Summarize("GPU_TempC", onlyWhileFortnite: true);
        Assert.AreEqual(64.0, temp.Avg);
        Assert.AreEqual(60.0, s.Summarize("GPU_TempC").Avg);
    }

    [TestMethod]
    public void RejectsOtherCsv() => Assert.ThrowsExactly<InvalidDataException>(() => MonitorCsv.Parse(new StringReader("a,b\n1,2"), "x"));

    [TestMethod]
    public void MonitorComparison_ReadsBothSessions()
    {
        var a = MonitorCsv.Parse(new StringReader(Header + "\n2026-11-08 23:07:06,60,0,90,70,1500,75,90,3900,100,0,1,0,6000,12,50,0,0.3,60,30,50,3500\n"), "25.8.1");
        var b = MonitorCsv.Parse(new StringReader(Header + "\n2026-11-09 00:30:07,62,0,95,82,1800,86,95,3900,100,0,1,0,6000,12,40,0,0.3,60,30,60,3500\n"), "26.5.2");
        var r = SessionComparison.CompareMonitor(a, b);
        var t = r.Metrics.First(m => m.Metric.StartsWith("Temperatura GPU media"));
        Assert.AreEqual(2.0, t.Delta!.Value, 1e-9);
        Assert.AreEqual("Peor", t.Verdict);
        Assert.IsTrue(SessionComparison.ToMarkdown(r, "x").Contains("| Métrica |"));
    }
}

[TestClass]
public sealed class HitchLogTests
{
    [TestMethod]
    public void ParsesFortniteLogLines()
    {
        const string log = "[2026.11.08-23.00.00:000][  0]LogInit: inicio\n" +
                           "[2026.11.08-23.01.00:100][123]LogFortHitches: HITCHHUNTER: Hitch in GameThread of 75.3 ms detected\n" +
                           "[2026.11.08-23.02.00:100][124]LogFortHitches: HITCHHUNTER: Hitch in RHIThread of 310.0 ms detected\n" +
                           "[2026.11.08-23.10.00:000][999]LogExit: fin\n";
        var s = HitchLog.ParseLog(new StringReader(log), "FortniteGame.log");
        Assert.AreEqual(2, s.Count);
        Assert.AreEqual(1, s.Over300);
        Assert.AreEqual(1, s.Over100);
        Assert.AreEqual(10.0, s.Minutes, 1e-9);
        Assert.AreEqual(0.2, s.PerMinute, 1e-9);
        Assert.AreEqual(1, s.ByUnit["GameThread"]);
    }

    [TestMethod]
    public void ParsesAuditCsvExport_WithCommaDecimals()
    {
        const string csv = "\"Log\",\"HoraUTC\",\"Unidad\",\"Ms\"\n" +
                           "\"a.log\",\"2026.11.05-21.03.23\",\"GameThread\",\"60\"\n" +
                           "\"a.log\",\"2026.11.05-21.13.23\",\"UnknownUnit\",\"1519,5\"\n" +
                           "\"b.log\",\"2026.11.06-19.32.00\",\"GameThread\",\"99,9\"\n";
        var s = HitchLog.ParseExportCsv(new StringReader(csv));
        Assert.AreEqual(2, s.Count);
        Assert.AreEqual(2, s[0].Count);
        Assert.AreEqual(1, s[0].Over300);
        Assert.IsTrue(s[0].MinutesApproximate);
        Assert.AreEqual(10.0, s[0].Minutes, 1e-9);
    }
}
