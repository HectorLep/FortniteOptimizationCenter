using System.Text.Json;
using FOC.Core.Competition;

namespace FOC.Core.Games;

public enum UserListKind { Juego, AppPesada }

public sealed class UserListEntry
{
    /// <summary>Nombre del proceso sin «.exe».</summary>
    public string Process { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class UserListDocument
{
    public int SchemaVersion { get; set; } = 1;
    public List<UserListEntry> Games { get; set; } = [];
    public List<UserListEntry> HeavyApps { get; set; } = [];
}

/// <summary>
/// Lista personal del usuario («Guardar en mi lista»), en games.json dentro de la carpeta de datos de la app:
/// juegos que activan la detección del Modo Juego y apps pesadas que siempre entran premarcadas en el cierre del
/// Modo Competición. Solo guarda nombres de proceso: nunca rutas que ejecutar ni comandos. Los procesos protegidos
/// (sistema, seguridad, NVIDIA, Epic, Easy Anti-Cheat, terminales) no se pueden guardar.
/// </summary>
public sealed class UserAppList(string file)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    public string File { get; } = file;
    public UserListDocument Document { get; private set; } = new();

    public static UserAppList Load(string file)
    {
        var l = new UserAppList(file);
        try
        {
            if (System.IO.File.Exists(file)) l.Document = JsonSerializer.Deserialize<UserListDocument>(System.IO.File.ReadAllText(file), Json) ?? new();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { l.Document = new(); }
        // Lo que se lee del disco se vuelve a validar: un archivo editado a mano no puede colar un proceso protegido.
        l.Document.Games = Clean(l.Document.Games);
        l.Document.HeavyApps = Clean(l.Document.HeavyApps);
        return l;
    }

    private static List<UserListEntry> Clean(List<UserListEntry>? list) =>
        (list ?? []).Where(e => e is not null && Validate(e.Process, null) is null)
            .Select(e => { e.Process = Normalize(e.Process); e.Name = string.IsNullOrWhiteSpace(e.Name) ? e.Process : e.Name.Trim(); return e; })
            .DistinctBy(e => e.Process, StringComparer.OrdinalIgnoreCase).ToList();

    public static string Normalize(string process)
    {
        var p = (process ?? "").Trim();
        return p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p[..^4] : p;
    }

    /// <summary>null si se puede guardar; si no, el motivo.</summary>
    public static string? Validate(string process, string? path)
    {
        var p = Normalize(process);
        if (p.Length is 0 or > 100 || p.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0) return "Nombre de proceso no válido.";
        if (CompetitionPolicy.IsProtected(p, path) || CompetitionPolicy.InfoOnly.ContainsKey(p))
            return "Es un proceso protegido (sistema, seguridad, controlador, Epic, Easy Anti-Cheat o terminal): no se puede guardar.";
        return null;
    }

    public UserListKind? KindOf(string process)
    {
        var p = Normalize(process);
        if (Document.Games.Any(e => e.Process.Equals(p, StringComparison.OrdinalIgnoreCase))) return UserListKind.Juego;
        if (Document.HeavyApps.Any(e => e.Process.Equals(p, StringComparison.OrdinalIgnoreCase))) return UserListKind.AppPesada;
        return null;
    }

    /// <summary>Añade (o cambia de lista) un proceso. Devuelve null si se guardó; si no, el motivo.</summary>
    public string? Add(string process, string? display, string? path, UserListKind kind)
    {
        // Un juego nunca se cierra ni se toca (solo activa la detección), así que puede estar en cualquier carpeta,
        // incluida la de Epic Games; una app pesada sí se cierra, así que se comprueba también su ruta.
        if (Validate(process, kind == UserListKind.AppPesada ? path : null) is { } why) return why;
        var p = Normalize(process);
        if (kind == UserListKind.Juego && GameLibrary.IsBuiltInGame(p)) return "Ya está en la biblioteca de juegos integrada.";
        if (kind == UserListKind.AppPesada && CompetitionPolicy.Known.ContainsKey(p)) return "Ya está en la lista integrada de apps pesadas.";
        Remove(p);
        var e = new UserListEntry { Process = p, Name = string.IsNullOrWhiteSpace(display) ? p : display.Trim() };
        (kind == UserListKind.Juego ? Document.Games : Document.HeavyApps).Add(e);
        Save();
        Activate();
        return null;
    }

    public bool Remove(string process)
    {
        var p = Normalize(process);
        int n = Document.Games.RemoveAll(e => e.Process.Equals(p, StringComparison.OrdinalIgnoreCase))
              + Document.HeavyApps.RemoveAll(e => e.Process.Equals(p, StringComparison.OrdinalIgnoreCase));
        if (n > 0) { Save(); Activate(); }
        return n > 0;
    }

    /// <summary>Publica la lista en la biblioteca de juegos y en la política del Modo Competición.</summary>
    public void Activate()
    {
        GameLibrary.SetUserGames(Document.Games.Select(e => (e.Process, e.Name)));
        CompetitionPolicy.SetUserHeavyApps(Document.HeavyApps.Select(e => (e.Process, e.Name)));
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File)!);
        var tmp = File + ".tmp";
        System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(Document, Json));
        System.IO.File.Move(tmp, File, overwrite: true);
    }
}
