using System.Globalization;
using System.Text;

namespace FOC.Core.Parsing;

/// <summary>Lector CSV mínimo (RFC 4180: comillas dobles, "" como escape). Sin dependencias.</summary>
public static class Csv
{
    public static IEnumerable<string[]> ReadRows(TextReader reader, char delimiter = ',')
    {
        var row = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false, any = false;
        int c;
        while ((c = reader.Read()) != -1)
        {
            any = true;
            char ch = (char)c;
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (reader.Peek() == '"') { field.Append('"'); reader.Read(); }
                    else inQuotes = false;
                }
                else field.Append(ch);
                continue;
            }
            if (ch == '"') { inQuotes = true; continue; }
            if (ch == delimiter) { row.Add(field.ToString()); field.Clear(); continue; }
            if (ch == '\r') continue;
            if (ch == '\n')
            {
                row.Add(field.ToString()); field.Clear();
                if (!(row.Count == 1 && row[0].Length == 0)) yield return row.ToArray();
                row.Clear(); any = false;
                continue;
            }
            field.Append(ch);
        }
        if (any || field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            if (!(row.Count == 1 && row[0].Length == 0)) yield return row.ToArray();
        }
    }

    /// <summary>Número con punto o coma decimal ("1519,5" del CSV en español). Vacío o "NA" → null.</summary>
    public static double? ParseNumber(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        if (s.Equals("NA", StringComparison.OrdinalIgnoreCase) || s.Equals("N/A", StringComparison.OrdinalIgnoreCase)) return null;
        if (s.Contains(',') && !s.Contains('.')) s = s.Replace(',', '.');
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : null;
    }
}
