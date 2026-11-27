using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FOC.Core.Audit;

public sealed record AuditEntry(long Seq, DateTimeOffset Time, string Kind, string Summary,
    IReadOnlyDictionary<string, string> Data, string PrevHash, string Hash);

public sealed record ChainVerification(bool Ok, int Count, long? BrokenAtSeq, string Message);

/// <summary>
/// Registro de auditoría local en JSON Lines con cadena de huellas SHA-256: cada entrada incluye la huella de
/// la anterior, así que borrar o editar una línea se detecta al verificar. Solo se añade, nunca se reescribe.
/// No se envía a ningún sitio.
/// </summary>
public sealed class AuditLog
{
    public const string Genesis = "0000000000000000000000000000000000000000000000000000000000000000";
    private const int MaxSummary = 500, MaxValue = 2000, MaxFields = 40;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly string _path;
    private readonly Lock _lock = new();

    public AuditLog(string path)
    {
        _path = path;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
    }

    public string FilePath => _path;

    public AuditEntry Append(string kind, string summary, IDictionary<string, string>? data = null, DateTimeOffset? time = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        var clean = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (data is not null)
            foreach (var (k, v) in data.Take(MaxFields)) clean[Clip(k, 64)] = Clip(v ?? "", MaxValue);

        lock (_lock)
        {
            var last = ReadAllUnlocked().LastOrDefault();
            long seq = (last?.Seq ?? 0) + 1;
            var prev = last?.Hash ?? Genesis;
            var t = time ?? DateTimeOffset.Now;
            var s = Clip(summary, MaxSummary);
            var hash = ComputeHash(seq, t, kind, s, clean, prev);
            var entry = new AuditEntry(seq, t, kind, s, clean, prev, hash);
            var line = JsonSerializer.Serialize(entry, Json);
            using var fs = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read);
            using var sw = new StreamWriter(fs, new UTF8Encoding(false));
            sw.WriteLine(line);
            sw.Flush();
            fs.Flush(true);
            return entry;
        }
    }

    public IReadOnlyList<AuditEntry> ReadAll()
    {
        lock (_lock) { return ReadAllUnlocked(); }
    }

    private List<AuditEntry> ReadAllUnlocked()
    {
        var list = new List<AuditEntry>();
        if (!File.Exists(_path)) return list;
        using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sr = new StreamReader(fs, Encoding.UTF8);
        string? line;
        while ((line = sr.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var e = JsonSerializer.Deserialize<AuditEntry>(line, Json);
                if (e is not null) list.Add(e with { Data = e.Data ?? new Dictionary<string, string>() });
            }
            catch (JsonException)
            {
                // Línea dañada: se representa como entrada inválida para que la verificación la detecte.
                list.Add(new AuditEntry(-1, DateTimeOffset.MinValue, "dañada", line.Length > 80 ? line[..80] : line,
                    new Dictionary<string, string>(), "", ""));
            }
        }
        return list;
    }

    public ChainVerification Verify()
    {
        var entries = ReadAll();
        var prev = Genesis;
        long expected = 1;
        foreach (var e in entries)
        {
            if (e.Seq != expected) return new(false, entries.Count, e.Seq, $"Secuencia rota: se esperaba la entrada {expected} y aparece {e.Seq}.");
            if (e.PrevHash != prev) return new(false, entries.Count, e.Seq, $"La entrada {e.Seq} no enlaza con la anterior (falta o se modificó una entrada).");
            var h = ComputeHash(e.Seq, e.Time, e.Kind, e.Summary, e.Data, e.PrevHash);
            if (!string.Equals(h, e.Hash, StringComparison.Ordinal)) return new(false, entries.Count, e.Seq, $"La entrada {e.Seq} fue modificada después de escribirse.");
            prev = e.Hash;
            expected++;
        }
        return new(true, entries.Count, null, entries.Count == 0 ? "Registro vacío." : $"Integridad correcta: {entries.Count} entradas encadenadas.");
    }

    internal static string ComputeHash(long seq, DateTimeOffset time, string kind, string summary, IReadOnlyDictionary<string, string> data, string prev)
    {
        var sb = new StringBuilder();
        sb.Append(seq.ToString(CultureInfo.InvariantCulture)).Append('\u001f')
          .Append(time.ToString("O", CultureInfo.InvariantCulture)).Append('\u001f')
          .Append(kind).Append('\u001f').Append(summary).Append('\u001f');
        foreach (var (k, v) in data.OrderBy(p => p.Key, StringComparer.Ordinal))
            sb.Append(k).Append('\u001e').Append(v).Append('\u001d');
        sb.Append('\u001f').Append(prev);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];
}
