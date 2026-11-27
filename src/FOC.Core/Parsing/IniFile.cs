namespace FOC.Core.Parsing;

/// <summary>
/// Analizador de INI estilo Unreal (secciones, claves repetidas, prefijos +/-/./!). Solo lectura.
/// Se usa con GameUserSettings.ini de Fortnite, del que la app solo extrae claves de una lista permitida.
/// </summary>
public sealed class IniFile
{
    private readonly List<(string Section, string Key, string Value)> _entries = [];

    public static IniFile Parse(string text)
    {
        var ini = new IniFile();
        string section = "";
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimEnd('\r');
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line[0] == '[' && line[^1] == ']') { section = line[1..^1].Trim(); continue; }
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim().TrimStart('+', '-', '.', '!');
            var value = line[(eq + 1)..].Trim();
            if (key.Length > 0) ini._entries.Add((section, key, value));
        }
        return ini;
    }

    public string? Get(string section, string key) =>
        _entries.LastOrDefault(e => e.Section.Equals(section, StringComparison.OrdinalIgnoreCase)
                                     && e.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>Primera aparición de la clave en cualquier sección.</summary>
    public string? Find(string key) =>
        _entries.FirstOrDefault(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;

    public IEnumerable<string> Sections => _entries.Select(e => e.Section).Distinct(StringComparer.OrdinalIgnoreCase);
    public int Count => _entries.Count;
}
