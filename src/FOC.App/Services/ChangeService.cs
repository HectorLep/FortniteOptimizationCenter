using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using FOC.Core.Catalog;
using FOC.Core.Evaluation;
using FOC.Core.Execution;
using FOC.Core.Infrastructure;
using FOC.Windows.Execution;

namespace FOC.App.Services;

/// <summary>Petición al proceso auxiliar elevado: solo identificadores del catálogo, nunca claves ni valores.</summary>
public sealed class ElevationRequest
{
    public string Mode { get; set; } = "aplicar";
    public List<string> Ids { get; set; } = [];
    public bool Force { get; set; }
}

/// <summary>
/// Aplica y revierte ajustes. Los de usuario se ejecutan en el proceso de la interfaz; los que requieren
/// administrador se agrupan en UNA petición a un proceso auxiliar elevado (un solo aviso de UAC), que valida cada
/// identificador contra el catálogo incluido en la aplicación. La interfaz sigue como usuario estándar.
/// </summary>
public sealed class ChangeService
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    private readonly AppServices _s;
    public ISystemAccess System { get; } = new WindowsSystemAccess();
    public ChangeEngine Engine { get; }
    public string RevertDir => Path.Combine(_s.Paths.Root, "Revert");
    public string ElevationDir => Path.Combine(_s.Paths.Root, "Elevacion");

    public ChangeService(AppServices s)
    {
        _s = s;
        Engine = new ChangeEngine(System, RevertDir, s.Audit);
    }

    public ChangePreview Preview(OptimizationManifest m) => Engine.Preview(m, _s.Find(m.Id));

    public async Task<IReadOnlyList<ChangeResult>> ApplyAsync(IReadOnlyList<OptimizationManifest> items)
    {
        var results = new List<ChangeResult>();
        // Primero lo de usuario, en orden; después lo de administrador, en una sola elevación.
        foreach (var m in items.Where(m => !m.RequiresAdmin))
            results.Add(await Task.Run(() => Engine.Apply(m, _s.Find(m.Id))));
        var admin = items.Where(m => m.RequiresAdmin).ToList();
        if (admin.Count > 0) results.AddRange(await RunElevatedAsync(new ElevationRequest { Mode = "aplicar", Ids = admin.Select(m => m.Id).ToList() }));
        return results;
    }

    public async Task<ChangeResult> RevertAsync(string id, bool force)
    {
        var rec = Engine.LoadRecord(id);
        if (rec?.Elevated == true || (_s.Catalog?.ValidManifests.FirstOrDefault(m => m.Id == id)?.RequiresAdmin ?? false))
            return (await RunElevatedAsync(new ElevationRequest { Mode = "revertir", Ids = [id], Force = force })).FirstOrDefault()
                   ?? new ChangeResult(id, ChangeOutcome.Fallido, "Sin respuesta del proceso elevado.", []);
        return await Task.Run(() => Engine.Revert(id, force));
    }

    public Task<IReadOnlyList<ChangeResult>> RevertAllAsync() => RevertManyAsync(null);

    /// <summary>Revierte varios ajustes (null = todos): los de usuario aquí y los de administrador en una sola elevación.</summary>
    public async Task<IReadOnlyList<ChangeResult>> RevertManyAsync(IReadOnlyCollection<string>? ids)
    {
        var records = Engine.ActiveRecords().Where(r => ids is null || ids.Contains(r.ManifestId)).ToList();
        var results = new List<ChangeResult>();
        foreach (var r in records.Where(r => !r.Elevated)) results.Add(await Task.Run(() => Engine.Revert(r.ManifestId, force: true)));
        var admin = records.Where(r => r.Elevated).Select(r => r.ManifestId).ToList();
        if (admin.Count > 0) results.AddRange(await RunElevatedAsync(new ElevationRequest { Mode = "revertir", Ids = admin, Force = true }));
        return results;
    }

    /// <summary>Limpieza rápida: las carpetas de usuario aquí y las de Windows en una sola elevación.</summary>
    public async Task<IReadOnlyList<ChangeResult>> CleanAsync(IReadOnlyList<CleanTarget> targets)
    {
        var results = new List<ChangeResult>();
        foreach (var t in targets.Where(t => !QuickCleaner.NeedsAdmin(t)))
        {
            var r = await Task.Run(() => QuickCleaner.Clean(t));
            results.Add(new ChangeResult(t.ToString(), r.Error is null ? ChangeOutcome.Aplicado : ChangeOutcome.Fallido, r.Summary, []));
        }
        var admin = targets.Where(QuickCleaner.NeedsAdmin).Select(t => t.ToString()).ToList();
        if (admin.Count > 0) results.AddRange(await RunElevatedAsync(new ElevationRequest { Mode = "limpiar", Ids = admin }));
        _s.SafeAudit("limpieza", "Limpieza rápida: " + string.Join(" | ", results.Select(r => r.Message)));
        return results;
    }

    private async Task<IReadOnlyList<ChangeResult>> RunElevatedAsync(ElevationRequest req)
    {
        Directory.CreateDirectory(ElevationDir);
        var file = Path.Combine(ElevationDir, Guid.NewGuid().ToString("N") + ".json");
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(req, Json));
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("No se pudo localizar el ejecutable");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" };
        psi.ArgumentList.Add("--elevado");
        psi.ArgumentList.Add(file);
        try
        {
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar el proceso elevado");
            await p.WaitForExitAsync();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return req.Ids.Select(id => new ChangeResult(id, ChangeOutcome.Bloqueado, "Cancelado en el aviso de Windows (UAC): no se cambió nada.", [])).ToList();
        }
        finally { TryDelete(file); }
        var resultFile = file + ".resultado.json";
        try
        {
            if (!File.Exists(resultFile)) return req.Ids.Select(id => new ChangeResult(id, ChangeOutcome.Fallido, "El proceso elevado no devolvió resultado.", [])).ToList();
            return JsonSerializer.Deserialize<List<ChangeResult>>(await File.ReadAllTextAsync(resultFile), Json) ?? [];
        }
        finally { TryDelete(resultFile); }
    }

    private static void TryDelete(string f) { try { File.Delete(f); } catch (IOException) { } }

    /// <summary>
    /// Modo elevado (proceso auxiliar): sin interfaz. Solo acepta peticiones de la carpeta de la aplicación y
    /// solo ejecuta manifiestos del catálogo incluido que declaran RequiresAdmin y son automatizables.
    /// </summary>
    public static int RunElevated(string requestFile)
    {
        var paths = new AppPaths();
        FileLog.Initialize(paths.Logs);
        var full = Path.GetFullPath(requestFile);
        var allowedDir = Path.GetFullPath(Path.Combine(paths.Root, "Elevacion")) + Path.DirectorySeparatorChar;
        var results = new List<ChangeResult>();
        try
        {
            if (!full.StartsWith(allowedDir, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) throw new UnauthorizedAccessException("Petición fuera de la carpeta permitida");
            var req = JsonSerializer.Deserialize<ElevationRequest>(File.ReadAllText(full), Json) ?? throw new InvalidDataException("Petición vacía");
            if (req.Mode == "limpiar")
            {
                // Solo las carpetas fijas que requieren administrador; los identificadores son nombres del enum.
                foreach (var id in req.Ids.Take(5))
                {
                    if (!Enum.TryParse<CleanTarget>(id, out var target) || !QuickCleaner.NeedsAdmin(target))
                    { results.Add(new ChangeResult(id, ChangeOutcome.Bloqueado, "Carpeta no permitida en modo elevado.", [])); continue; }
                    var r = QuickCleaner.Clean(target);
                    results.Add(new ChangeResult(id, r.Error is null ? ChangeOutcome.Aplicado : ChangeOutcome.Fallido, r.Summary, []));
                }
                File.WriteAllText(full + ".resultado.json", JsonSerializer.Serialize(results, Json));
                return 0;
            }
            var catalog = CatalogLoader.LoadFile(Path.Combine(AppContext.BaseDirectory, "catalog", "catalogo.json"));
            var engine = new ChangeEngine(new WindowsSystemAccess(), Path.Combine(paths.Root, "Revert"), new FOC.Core.Audit.AuditLog(paths.AuditFile));
            foreach (var id in req.Ids.Take(32))
            {
                var m = catalog.ValidManifests.FirstOrDefault(x => x.Id == id);
                if (m is null || !m.RequiresAdmin || m.Application.Mode != ApplicationMode.Automatizable || m.Recommendation == Recommendation.NoRecomendado)
                { results.Add(new ChangeResult(id, ChangeOutcome.Bloqueado, "Identificador no permitido en modo elevado.", [])); continue; }
                if (req.Mode == "aplicar") results.Add(engine.Apply(m, null, elevated: true));
                else
                {
                    var targets = ChangeEngine.Plan(m, new WindowsSystemAccess()).Select(o => (o.Kind, o.Hive, o.Key, o.Name)).ToHashSet();
                    results.Add(engine.Revert(id, req.Force, op => targets.Contains((op.Kind, op.Hive, op.Key, op.Name))));
                }
            }
        }
        catch (Exception ex)
        {
            FileLog.Error("Proceso elevado", ex);
            results.Add(new ChangeResult("—", ChangeOutcome.Fallido, ex.Message, []));
        }
        try { File.WriteAllText(full + ".resultado.json", JsonSerializer.Serialize(results, Json)); } catch (Exception ex) { FileLog.Error("Resultado elevado", ex); return 2; }
        return results.All(r => r.Ok) ? 0 : 1;
    }
}
