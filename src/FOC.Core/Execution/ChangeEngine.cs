using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FOC.Core.Audit;
using FOC.Core.Catalog;
using FOC.Core.Evaluation;
using FOC.Core.Facts;

namespace FOC.Core.Execution;

public enum OpKind { Registry, Ini, DisplayRefresh, PowerSetting, ScheduledTask, Json }

/// <summary>Una operación concreta: qué se toca, valor actual y valor objetivo.</summary>
public sealed class PlannedOp
{
    public OpKind Kind { get; init; }
    public string Hive { get; init; } = "";
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string ValueKind { get; init; } = "";
    public string Target { get; init; } = "";
    public ReadValue Current { get; init; } = new(false, null, null);
    public string Description => Kind switch
    {
        OpKind.Registry => $@"{Hive}\{Key}\{Name}",
        OpKind.Ini => $"GameUserSettings.ini [{Key}] {Name}",
        OpKind.DisplayRefresh => "Frecuencia de actualización de la pantalla principal (Hz)",
        OpKind.ScheduledTask => $"Tarea programada {Key}",
        OpKind.Json => $"{Hive} · {Name}",
        _ => $"Plan de energía activo: {Name}"
    };
    public string BeforeText => Current.Existed ? Current.Value ?? "" : "(no existe)";
    public bool AlreadyAtTarget => Current.Existed && ChangeEngine.SameValue(ValueKind, Current.Value, Target);
}

/// <summary>Valor original guardado antes de cambiar (la reversión restaura exactamente esto).</summary>
public sealed class OpRecord
{
    public OpKind Kind { get; set; }
    public string Hive { get; set; } = "";
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string ValueKind { get; set; } = "";
    public bool Existed { get; set; }
    public string? OriginalKind { get; set; }
    public string? Original { get; set; }
    public string Applied { get; set; } = "";
}

public sealed class RevertRecord
{
    public int SchemaVersion { get; set; } = 1;
    public string ManifestId { get; set; } = "";
    public string ManifestName { get; set; } = "";
    public DateTimeOffset AppliedAt { get; set; }
    public bool RequiresReboot { get; set; }
    public bool Elevated { get; set; }
    public string Status { get; set; } = "preparado";
    public string? FileBackup { get; set; }
    public List<OpRecord> Ops { get; set; } = [];
}

public sealed record ChangePreview(OptimizationManifest Manifest, IReadOnlyList<PlannedOp> Ops, IReadOnlyList<string> Blockers, IReadOnlyList<string> Warnings)
{
    public bool CanApply => Blockers.Count == 0;
}

public enum ChangeOutcome { Aplicado, Revertido, Bloqueado, Conflicto, Fallido }

public sealed record ChangeResult(string ManifestId, ChangeOutcome Outcome, string Message, IReadOnlyList<string> Details)
{
    public bool Ok => Outcome is ChangeOutcome.Aplicado or ChangeOutcome.Revertido;
}

/// <summary>Claves de hechos que describen el estado real de las acciones de un manifiesto.</summary>
public static class ActionFacts
{
    public static string Key(string manifestId) => "act." + new string(manifestId.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    /// <summary>Lee el estado real de cada ajuste automatizable y lo añade como hechos (act.&lt;id&gt;.applied / .state).</summary>
    public static void Annotate(FactStore facts, IEnumerable<OptimizationManifest> manifests, ISystemAccess sys)
    {
        foreach (var m in manifests.Where(m => m.Application.Mode == ApplicationMode.Automatizable))
        {
            var k = Key(m.Id);
            try
            {
                var ops = ChangeEngine.Plan(m, sys);
                if (ops.Count == 0) { facts.MarkUnavailable(k + ".applied", "no hay ninguna entrada a la que aplicarlo"); continue; }
                facts.Set(k + ".applied", ops.All(o => o.AlreadyAtTarget), "lectura directa de los valores que el ajuste modifica");
                facts.Set(k + ".state", string.Join(" · ", ops.Select(o => $"{o.Name} = {o.BeforeText}")), "lectura directa");
            }
            catch (Exception ex) { facts.MarkUnavailable(k + ".applied", ex.Message); }
        }
    }
}

/// <summary>
/// Motor transaccional. Para cada cambio: (1) lee el estado real, (2) comprueba compatibilidad y bloqueos,
/// (3) guarda el valor original en Revert\&lt;id&gt;.json y verifica que se puede leer, (4-5) la vista previa y la
/// aprobación las hace la interfaz, (6) aplica, (7) vuelve a leer para verificar, (8) registra en la auditoría y
/// (9) permite revertir exactamente al valor anterior. Si algo falla a medias, deshace lo aplicado.
/// </summary>
public sealed class ChangeEngine(ISystemAccess sys, string revertDir, AuditLog? audit)
{
    public const string FortniteProcess = "FortniteClient-Win64-Shipping";
    /// <summary>Kind que devuelve ReadJson cuando el archivo de preferencias no existe (app no instalada).</summary>
    public const string JsonNoFile = "NoFile";
    /// <summary>Proceso que debe estar cerrado para tocar cada archivo JSON (la app lo reescribe al salir).</summary>
    public static readonly IReadOnlyDictionary<string, (string Process, string App)> JsonFileOwners = new Dictionary<string, (string, string)>
    {
        ["DiscordSettings"] = ("Discord", "Discord"),
    };
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private string RecordPath(string id) => Path.Combine(revertDir, id + ".json");

    // ---------- Plan ----------

    public static IReadOnlyList<PlannedOp> Plan(OptimizationManifest m, ISystemAccess sys)
    {
        var ops = new List<PlannedOp>();
        foreach (var a in m.Application.AllActions())
        {
            string P(string n) => a.Parameters.TryGetValue(n, out var v) ? v : "";
            switch (a.Type)
            {
                case "RegistryValue":
                    ops.Add(new PlannedOp { Kind = OpKind.Registry, Hive = P("hive"), Key = P("key"), Name = P("name"), ValueKind = P("kind"), Target = P("value"), Current = sys.ReadRegistry(P("hive"), P("key"), P("name")) });
                    break;
                case "StartupToggle":
                {
                    const string approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
                    bool enable = P("enabled").Equals("true", StringComparison.OrdinalIgnoreCase);
                    bool exact = P("exact") == "true";
                    foreach (var name in sys.UserRunEntries().Where(n => exact ? n.Equals(P("match"), StringComparison.OrdinalIgnoreCase) : n.Contains(P("match"), StringComparison.OrdinalIgnoreCase)))
                    {
                        var cur = sys.ReadRegistry("HKCU", approved, name);
                        // Habilitada = valor ausente o primer byte par. Deshabilitada = 03 + marca de tiempo.
                        bool curEnabled = !cur.Existed || cur.Value is null || cur.Value.Length < 2 || int.Parse(cur.Value[..2], NumberStyles.HexNumber) % 2 == 0;
                        string target = enable ? "020000000000000000000000" : "03000000" + DateTime.UtcNow.ToFileTimeUtc().ToString("X16");
                        ops.Add(new PlannedOp
                        {
                            Kind = OpKind.Registry, Hive = "HKCU", Key = approved, Name = name, ValueKind = "StartupBinary", Target = target,
                            Current = cur.Existed ? cur : new ReadValue(false, null, null)
                        });
                        _ = curEnabled;
                    }
                    break;
                }
                case "ServiceStartMode":
                {
                    // Tipo de inicio del servicio (2 automático, 3 manual, 4 deshabilitado). Si el servicio no existe
                    // en este equipo no se planifica nada: nunca se crea una clave de servicio.
                    var key = $@"SYSTEM\CurrentControlSet\Services\{P("service")}";
                    var cur = sys.ReadRegistry("HKLM", key, "Start");
                    if (!cur.Existed) break;
                    var target = P("mode") switch { "Automatic" => "2", "Manual" => "3", _ => "4" };
                    ops.Add(new PlannedOp { Kind = OpKind.Registry, Hive = "HKLM", Key = key, Name = "Start", ValueKind = "DWord", Target = target, Current = cur });
                    break;
                }
                case "ScheduledTask":
                {
                    // Habilitar o deshabilitar una tarea existente. Si no existe en este equipo no se planifica.
                    var cur = sys.ReadTaskEnabled(P("path"));
                    if (cur is null) break;
                    ops.Add(new PlannedOp { Kind = OpKind.ScheduledTask, Key = P("path"), Name = "Enabled", ValueKind = "DWord", Target = P("enabled") == "true" ? "1" : "0", Current = new ReadValue(true, "DWord", cur.Value ? "1" : "0") });
                    break;
                }
                case "JsonSetting":
                {
                    // Preferencia de primer nivel del JSON de una app (p. ej. Discord). Si la app no está instalada
                    // (no hay archivo) no se planifica nada.
                    var cur = sys.ReadJson(P("file"), P("key"));
                    if (cur.Kind == JsonNoFile) break;
                    ops.Add(new PlannedOp { Kind = OpKind.Json, Hive = P("file"), Name = P("key"), ValueKind = "String", Target = P("value"), Current = cur });
                    break;
                }
                case "IniValue":
                    ops.Add(new PlannedOp { Kind = OpKind.Ini, Hive = P("file"), Key = P("section"), Name = P("key"), ValueKind = "String", Target = P("value"), Current = sys.ReadIni(P("file"), P("section"), P("key")) });
                    break;
                case "DisplayRefresh":
                {
                    var max = sys.MaxRefreshHz();
                    var target = P("hz") == "max" ? max?.ToString(CultureInfo.InvariantCulture) ?? "" : P("hz");
                    var cur = sys.CurrentRefreshHz();
                    ops.Add(new PlannedOp { Kind = OpKind.DisplayRefresh, Name = "Hz", ValueKind = "DWord", Target = target, Current = new ReadValue(cur is not null, "DWord", cur?.ToString(CultureInfo.InvariantCulture)) });
                    break;
                }
                case "PowerSetting":
                {
                    var cur = sys.ReadPowerAc(Guid.Parse(P("subgroup")), Guid.Parse(P("setting")));
                    ops.Add(new PlannedOp { Kind = OpKind.PowerSetting, Key = P("subgroup"), Name = P("setting"), ValueKind = "DWord", Target = P("acValue"), Current = new ReadValue(cur is not null, "DWord", cur?.ToString(CultureInfo.InvariantCulture)) });
                    break;
                }
                default:
                    throw new NotSupportedException($"El tipo de acción '{a.Type}' no está implementado en el motor.");
            }
        }
        return ops;
    }

    /// <summary>Pasos 1-2 (y datos para 4): estado real, compatibilidad y bloqueos.</summary>
    public ChangePreview Preview(OptimizationManifest m, EvaluationResult? eval)
    {
        var blockers = new List<string>();
        var warnings = new List<string>();
        IReadOnlyList<PlannedOp> ops = [];
        if (m.Application.Mode != ApplicationMode.Automatizable) blockers.Add("Este ajuste no es automatizable: se hace a mano con los pasos guiados.");
        if (m.Recommendation == Recommendation.NoRecomendado) blockers.Add("Ajuste no recomendado: no se aplica desde la aplicación.");
        if (eval is not null && eval.Compatibility != CompatibilityStatus.Compatible)
            blockers.Add("La compatibilidad con este equipo no está verificada o no se cumple: " + eval.StateReason);
        if (HasActiveRecord(m.Id)) blockers.Add("Ya hay un cambio de esta aplicación activo para este ajuste: reviértalo antes de volver a aplicarlo.");
        try { ops = Plan(m, sys); }
        catch (Exception ex) { blockers.Add("No se pudo leer el estado actual: " + ex.Message); }
        if (ops.Count == 0 && blockers.Count == 0) blockers.Add("No hay nada a lo que aplicarlo en este equipo (p. ej. la aplicación de inicio no existe).");
        if (ops.Count > 0 && ops.All(o => o.AlreadyAtTarget)) blockers.Add("El sistema ya tiene el valor propuesto: no hay nada que cambiar.");
        if (ops.Any(o => o.Kind == OpKind.Ini) && sys.IsProcessRunning(FortniteProcess))
            blockers.Add("Fortnite está abierto: ciérrelo antes (el juego reescribe GameUserSettings.ini al salir).");
        foreach (var f in ops.Where(o => o.Kind == OpKind.Json).Select(o => o.Hive).Distinct())
            if (JsonFileOwners.TryGetValue(f, out var own) && sys.IsProcessRunning(own.Process))
                blockers.Add($"{own.App} está abierto: ciérrelo antes (reescribe sus preferencias al salir).");
        if (ops.Any(o => o.Kind == OpKind.DisplayRefresh && string.IsNullOrEmpty(o.Target))) blockers.Add("No se pudo determinar la frecuencia máxima de la pantalla.");
        if (m.RequiresAdmin) warnings.Add("Requiere administrador: Windows pedirá permiso (UAC) solo para este cambio.");
        if (m.RequiresReboot) warnings.Add("Requiere reiniciar para que tenga efecto completo. El valor se verifica al momento; el efecto, tras reiniciar.");
        if (m.RequiresAbTest) warnings.Add("Es experimental: mida antes y después (Benchmarks) y reviértalo si no mejora.");
        if (m.Risk >= RiskLevel.Medio) warnings.Add($"Riesgo {Labels.Of(m.Risk).ToLowerInvariant()}: {m.RiskNotes}");
        return new ChangePreview(m, ops, blockers, warnings);
    }

    // ---------- Aplicar ----------

    public ChangeResult Apply(OptimizationManifest m, EvaluationResult? eval, bool elevated = false)
    {
        var pv = Preview(m, eval);
        if (!pv.CanApply) return Done(m.Id, ChangeOutcome.Bloqueado, "No se aplicó: " + pv.Blockers[0], pv.Blockers);

        Directory.CreateDirectory(revertDir);
        var record = new RevertRecord
        {
            ManifestId = m.Id, ManifestName = m.Name, AppliedAt = DateTimeOffset.Now, RequiresReboot = m.RequiresReboot, Elevated = elevated,
            Ops = pv.Ops.Where(o => !o.AlreadyAtTarget).Select(o => new OpRecord
            {
                Kind = o.Kind, Hive = o.Hive, Key = o.Key, Name = o.Name, ValueKind = o.ValueKind, Existed = o.Current.Existed,
                OriginalKind = o.Current.Kind, Original = o.Current.Value, Applied = o.Target
            }).ToList()
        };
        if (record.Ops.FirstOrDefault(o => o.Kind is OpKind.Ini or OpKind.Json) is { } fileOp)
            record.FileBackup = sys.BackupFile(fileOp.Hive, Path.Combine(revertDir, "archivos"));

        // Paso 3: guardar el original y comprobar que la copia es legible ANTES de tocar nada.
        try { SaveRecordVerified(record); }
        catch (Exception ex) { return Done(m.Id, ChangeOutcome.Fallido, "No se pudo guardar una copia legible del valor original; no se cambió nada.", [ex.Message]); }

        // Paso 6: aplicar; si falla, deshacer lo ya aplicado.
        var applied = new List<OpRecord>();
        try
        {
            foreach (var op in record.Ops) { Write(op, op.Applied); applied.Add(op); }
        }
        catch (Exception ex)
        {
            var rb = Rollback(applied);
            File.Delete(RecordPath(m.Id));
            Log("error", $"Fallo al aplicar {m.Id}; deshechos {applied.Count} cambios parciales", m, record, ex.Message);
            return Done(m.Id, ChangeOutcome.Fallido, "Falló al aplicar y se deshicieron los cambios parciales.", [ex.Message, .. rb]);
        }

        // Paso 7: verificar leyendo de nuevo.
        var wrong = record.Ops.Where(op => !Matches(op, op.Applied)).ToList();
        if (wrong.Count > 0)
        {
            var rb = Rollback(record.Ops);
            File.Delete(RecordPath(m.Id));
            var det = wrong.Select(w => $"{Describe(w)}: se esperaba {w.Applied} y se lee {ReadNow(w).Value ?? "(no existe)"}").ToList();
            Log("error", $"Verificación fallida en {m.Id}; cambios deshechos", m, record, string.Join("; ", det));
            return Done(m.Id, ChangeOutcome.Fallido, "El cambio no se pudo verificar y se deshizo.", [.. det, .. rb]);
        }

        record.Status = "aplicado";
        SaveRecordVerified(record);
        Log("cambio", $"Aplicado {m.Id} · {m.Name}", m, record, null);
        return Done(m.Id, ChangeOutcome.Aplicado, m.RequiresReboot ? "Aplicado y verificado. Reinicie para que tenga efecto completo." : "Aplicado y verificado.",
            record.Ops.Select(o => $"{Describe(o)}: {(o.Existed ? o.Original : "(no existía)")} → {o.Applied}").ToList());
    }

    // ---------- Revertir ----------

    public bool HasActiveRecord(string id) => File.Exists(RecordPath(id));

    public IReadOnlyList<RevertRecord> ActiveRecords()
    {
        if (!Directory.Exists(revertDir)) return [];
        var list = new List<RevertRecord>();
        foreach (var f in Directory.GetFiles(revertDir, "*.json"))
        {
            try { if (JsonSerializer.Deserialize<RevertRecord>(File.ReadAllText(f), Json) is { } r) list.Add(r); } catch (JsonException) { }
        }
        return list.OrderByDescending(r => r.AppliedAt).ToList();
    }

    public RevertRecord? LoadRecord(string id)
    {
        var p = RecordPath(id);
        return File.Exists(p) ? JsonSerializer.Deserialize<RevertRecord>(File.ReadAllText(p), Json) : null;
    }

    /// <summary>
    /// Restaura exactamente los valores originales. Si otro programa cambió el valor después de aplicarlo,
    /// devuelve Conflicto salvo que force = true. allowedTargets limita qué se puede tocar (modo elevado).
    /// </summary>
    public ChangeResult Revert(string id, bool force = false, Func<OpRecord, bool>? allowedTarget = null)
    {
        var record = LoadRecord(id);
        if (record is null) return Done(id, ChangeOutcome.Bloqueado, "No hay ningún cambio de esta aplicación que revertir para este ajuste.", []);
        if (allowedTarget is not null && record.Ops.Any(o => !allowedTarget(o)))
            return Done(id, ChangeOutcome.Bloqueado, "El registro de reversión contiene destinos que no corresponden al ajuste: no se usa.", []);
        if (record.Ops.Any(o => o.Kind == OpKind.Ini) && sys.IsProcessRunning(FortniteProcess))
            return Done(id, ChangeOutcome.Bloqueado, "Fortnite está abierto: ciérrelo antes de revertir.", []);
        foreach (var f in record.Ops.Where(o => o.Kind == OpKind.Json).Select(o => o.Hive).Distinct())
            if (JsonFileOwners.TryGetValue(f, out var own) && sys.IsProcessRunning(own.Process))
                return Done(id, ChangeOutcome.Bloqueado, $"{own.App} está abierto: ciérrelo antes de revertir.", []);

        var conflicts = record.Ops.Where(o => !Matches(o, o.Applied)).Select(o => $"{Describe(o)}: la app escribió {o.Applied} y ahora vale {ReadNow(o).Value ?? "(no existe)"}").ToList();
        if (conflicts.Count > 0 && !force)
            return Done(id, ChangeOutcome.Conflicto, "Otro programa o usted cambió el valor después de aplicarlo. Confirme para restaurar igualmente el original.", conflicts);

        var errors = Rollback(record.Ops.AsEnumerable().Reverse().ToList());
        var still = record.Ops.Where(o => o.Existed ? !Matches(o, o.Original ?? "") : ReadNow(o).Existed && o.Kind is OpKind.Registry or OpKind.Ini or OpKind.Json).ToList();
        if (errors.Count > 0 || still.Count > 0)
        {
            Log("error", $"Reversión incompleta de {id}", null, record, string.Join("; ", errors));
            return Done(id, ChangeOutcome.Fallido, "La reversión no se completó: el registro de reversión se conserva para reintentarlo.", [.. errors, .. still.Select(Describe)]);
        }

        record.Status = "revertido";
        var hist = Path.Combine(revertDir, "historial");
        Directory.CreateDirectory(hist);
        File.WriteAllText(Path.Combine(hist, $"{id}_{DateTime.Now:yyyyMMdd_HHmmss}.json"), JsonSerializer.Serialize(record, Json));
        File.Delete(RecordPath(id));
        Log("reversion", $"Revertido {id} · {record.ManifestName} al estado original", null, record, conflicts.Count > 0 ? "forzado tras conflicto" : null);
        return Done(id, ChangeOutcome.Revertido, record.RequiresReboot ? "Restaurado el valor original. Reinicie para que tenga efecto completo." : "Restaurado el valor original y verificado.",
            record.Ops.Select(o => $"{Describe(o)} → {(o.Existed ? o.Original : "(eliminado: no existía)")}").ToList());
    }

    // ---------- Internos ----------

    private void SaveRecordVerified(RevertRecord record)
    {
        var path = RecordPath(record.ManifestId);
        var tmp = path + ".tmp";
        var json = JsonSerializer.Serialize(record, Json);
        File.WriteAllText(tmp, json);
        var back = JsonSerializer.Deserialize<RevertRecord>(File.ReadAllText(tmp), Json)
                   ?? throw new InvalidDataException("La copia del valor original no se pudo leer.");
        if (back.ManifestId != record.ManifestId || back.Ops.Count != record.Ops.Count || back.Ops.Zip(record.Ops).Any(p => p.First.Original != p.Second.Original || p.First.Existed != p.Second.Existed))
            throw new InvalidDataException("La copia del valor original no coincide al releerla.");
        File.Move(tmp, path, overwrite: true);
    }

    private void Write(OpRecord op, string value)
    {
        switch (op.Kind)
        {
            case OpKind.Registry: sys.WriteRegistry(op.Hive, op.Key, op.Name, op.ValueKind == "StartupBinary" ? "Binary" : op.ValueKind, value); break;
            case OpKind.Ini: sys.WriteIni(op.Hive, op.Key, op.Name, value); break;
            case OpKind.DisplayRefresh: sys.SetRefreshHz(int.Parse(value, CultureInfo.InvariantCulture)); break;
            case OpKind.PowerSetting: sys.WritePowerAc(Guid.Parse(op.Key), Guid.Parse(op.Name), uint.Parse(value, CultureInfo.InvariantCulture)); break;
            case OpKind.ScheduledTask: sys.SetTaskEnabled(op.Key, value == "1"); break;
            case OpKind.Json: sys.WriteJson(op.Hive, op.Name, value); break;
        }
    }

    private void Restore(OpRecord op)
    {
        if (op.Existed)
        {
            if (op.Kind == OpKind.Registry && op.OriginalKind is { } k && k != "DWord" && k != "String" && k != "Binary")
                throw new NotSupportedException($"Tipo de valor original no admitido: {k}");
            if (op.Kind == OpKind.Registry) sys.WriteRegistry(op.Hive, op.Key, op.Name, op.OriginalKind ?? op.ValueKind, op.Original ?? "");
            else Write(op, op.Original ?? "");
        }
        else if (op.Kind == OpKind.Registry) sys.DeleteRegistryValue(op.Hive, op.Key, op.Name);
        else if (op.Kind == OpKind.Ini) sys.WriteIni(op.Hive, op.Key, op.Name, null);
        else if (op.Kind == OpKind.Json) sys.WriteJson(op.Hive, op.Name, null);
    }

    private List<string> Rollback(IEnumerable<OpRecord> ops)
    {
        var errors = new List<string>();
        foreach (var op in ops.Reverse())
        {
            try { Restore(op); }
            catch (Exception ex) { errors.Add($"No se pudo restaurar {Describe(op)}: {ex.Message}"); }
        }
        return errors;
    }

    private ReadValue ReadNow(OpRecord op) => op.Kind switch
    {
        OpKind.Registry => sys.ReadRegistry(op.Hive, op.Key, op.Name),
        OpKind.Ini => sys.ReadIni(op.Hive, op.Key, op.Name),
        OpKind.DisplayRefresh => sys.CurrentRefreshHz() is { } hz ? new ReadValue(true, "DWord", hz.ToString(CultureInfo.InvariantCulture)) : new ReadValue(false, null, null),
        OpKind.ScheduledTask => sys.ReadTaskEnabled(op.Key) is { } en ? new ReadValue(true, "DWord", en ? "1" : "0") : new ReadValue(false, null, null),
        OpKind.Json => sys.ReadJson(op.Hive, op.Name) is { Kind: not JsonNoFile } j ? j : new ReadValue(false, null, null),
        _ => sys.ReadPowerAc(Guid.Parse(op.Key), Guid.Parse(op.Name)) is { } v ? new ReadValue(true, "DWord", v.ToString(CultureInfo.InvariantCulture)) : new ReadValue(false, null, null)
    };

    private bool Matches(OpRecord op, string expected)
    {
        var now = ReadNow(op);
        return now.Existed && SameValue(op.ValueKind, now.Value, expected);
    }

    public static bool SameValue(string kind, string? a, string? b)
    {
        if (a is null || b is null) return a == b;
        if (kind is "DWord" && long.TryParse(a, out var x) && long.TryParse(b, out var y)) return x == y;
        if (kind is "Binary" or "StartupBinary")
        {
            if (kind == "StartupBinary" && a.Length >= 2 && b.Length >= 2)
                return int.Parse(a[..2], NumberStyles.HexNumber) % 2 == int.Parse(b[..2], NumberStyles.HexNumber) % 2;
            return a.Equals(b, StringComparison.OrdinalIgnoreCase);
        }
        return string.Equals(a, b, StringComparison.Ordinal);
    }

    private static string Describe(OpRecord o) => o.Kind switch
    {
        OpKind.Registry => $@"{o.Hive}\{o.Key}\{o.Name}",
        OpKind.Ini => $"GameUserSettings.ini {o.Name}",
        OpKind.DisplayRefresh => "Frecuencia de la pantalla",
        OpKind.ScheduledTask => "Tarea " + o.Key,
        OpKind.Json => $"{o.Hive} {o.Name}",
        _ => "Plan de energía"
    };

    private void Log(string kind, string summary, OptimizationManifest? m, RevertRecord r, string? error)
    {
        if (audit is null) return;
        var data = new Dictionary<string, string>
        {
            ["id"] = r.ManifestId,
            ["huella"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(r, Json))))[..16],
            ["operaciones"] = string.Join(" | ", r.Ops.Select(o => $"{Describe(o)}: {(o.Existed ? o.Original : "∅")} → {o.Applied}")),
            ["elevado"] = r.Elevated ? "sí" : "no",
        };
        if (error is not null) data["detalle"] = error;
        try { audit.Append(kind, summary, data); } catch (IOException) { }
    }

    private static ChangeResult Done(string id, ChangeOutcome o, string msg, IReadOnlyList<string> det) => new(id, o, msg, det);
}
