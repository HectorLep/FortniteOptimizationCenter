using FOC.Core.Facts;

namespace FOC.Core.Inventory;

public sealed record InventoryItem(string Label, string Value, string? Source = null);

public sealed class InventorySection
{
    public string Title { get; init; } = "";
    public string Glyph { get; init; } = "";
    public List<InventoryItem> Items { get; } = [];
    public void Add(string label, string? value, string? source = null)
    {
        if (!string.IsNullOrWhiteSpace(value)) Items.Add(new InventoryItem(label, value.Trim(), source));
    }
}

public sealed class HardwareInventory
{
    private readonly Lock _lock = new();
    public List<InventorySection> Sections { get; } = [];

    public InventorySection Section(string title, string glyph = "")
    {
        lock (_lock)
        {
            var s = Sections.FirstOrDefault(x => x.Title == title);
            if (s is null) { s = new InventorySection { Title = title, Glyph = glyph }; Sections.Add(s); }
            return s;
        }
    }
}

public sealed record SystemEvent(DateTime Time, string Log, string Provider, int Id, string Level, string Kind, string Summary);

/// <summary>Bloqueo de GPU seguido de un apagado sin cierre limpio (patrón de la auditoría).</summary>
public sealed record FreezeIncident(DateTime GpuHang, DateTime? UnexpectedShutdown, TimeSpan? Gap);

public sealed class StabilityReport
{
    public List<SystemEvent> Events { get; init; } = [];
    public int Days { get; init; } = 30;
    public bool EventLogReadable { get; init; } = true;
    public string? Error { get; init; }

    public int GpuHangs => Events.Count(e => e.Kind == "BloqueoGPU");
    public int GpuRecovered => Events.Count(e => e.Kind == "GPURecuperada");
    public int UnexpectedShutdowns => Events.Count(e => e.Kind == "ApagadoInesperado");
    public int SnapshotLosses => Events.Count(e => e.Kind == "InstantaneaPerdida");
    public int DiskErrors => Events.Count(e => e.Kind == "Disco");
    public int HardwareErrors => Events.Count(e => e.Kind == "WHEA");
    public DateTime? LastGpuHang => Events.Where(e => e.Kind == "BloqueoGPU").Select(e => (DateTime?)e.Time).Max();

    /// <summary>Empareja cada bloqueo de GPU con el primer apagado inesperado de los 15 minutos siguientes.</summary>
    public IReadOnlyList<FreezeIncident> Incidents()
    {
        var shutdowns = Events.Where(e => e.Kind == "ApagadoInesperado").Select(e => e.Time).OrderBy(t => t).ToList();
        return Events.Where(e => e.Kind == "BloqueoGPU").OrderBy(e => e.Time).Select(h =>
        {
            var s = shutdowns.FirstOrDefault(t => t >= h.Time && t - h.Time <= TimeSpan.FromMinutes(15));
            return s == default ? new FreezeIncident(h.Time, null, null) : new FreezeIncident(h.Time, s, s - h.Time);
        }).ToList();
    }
}

public sealed record StartupEntry(string Name, string Executable, string Location, bool? Enabled, string Scope);

public sealed record ProcessInfo(string Name, int Count, double WorkingSetMB);

public sealed record ProbeIssue(string Probe, string Message, bool Expected);

/// <summary>Todo lo que se leyó del sistema en una pasada de las sondas (solo lectura).</summary>
public sealed class SystemSnapshot
{
    public DateTimeOffset At { get; init; } = DateTimeOffset.Now;
    public TimeSpan Elapsed { get; set; }
    public FactStore Facts { get; init; } = new();
    public HardwareInventory Inventory { get; init; } = new();
    public StabilityReport Stability { get; set; } = new();
    public List<StartupEntry> Startup { get; init; } = [];
    public List<ProcessInfo> TopProcesses { get; init; } = [];
    public List<ProbeIssue> Issues { get; init; } = [];
    public Dictionary<string, TimeSpan> ProbeTimes { get; init; } = [];
}
